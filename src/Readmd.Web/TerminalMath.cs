using Microsoft.Playwright;
using Readmd.Diagrams;

namespace Readmd.Web;

/// <summary>Typesets only the math expression, in a local offline page with the same embedded
/// KaTeX and fonts as HTML export. Never provisions a browser while reading a document.</summary>
public sealed class TerminalMath : IAsyncDisposable
{
    private readonly SemaphoreSlim gate = new(1, 1);
    private IPlaywright? playwright;
    private IBrowser? browser;
    private IPage? page;
    private bool unavailable;
    public string? LastError { get; private set; }
    private static string? Channel => Environment.GetEnvironmentVariable("READMD_MATH_BROWSER") switch
    {
        "msedge" => "msedge", "chrome" => "chrome", _ => null
    };
    public static bool Available => PdfProvisioning.CheckReadiness().Readiness switch
    {
        PdfReadiness.Ready => true, PdfReadiness.BrowserMissing => Channel != null, _ => false
    };

    public async Task<byte[]?> RenderAsync(string expression, string color, CancellationToken ct = default)
    {
        if (expression.Length is 0 or > 4096) return null;
        await gate.WaitAsync(ct);
        try
        {
            if (unavailable) return null;
            if (page == null)
            {
                unavailable = true;
                if (!Available) return null;
                playwright = await Playwright.CreateAsync();
                browser = await playwright.Chromium.LaunchAsync(new() { Headless = true, Channel = Channel, Timeout = 8000 });
                var blank = await browser.NewPageAsync(new() { Offline = true, DeviceScaleFactor = 2, ViewportSize = new() { Width = 1024, Height = 512 } });
                blank.SetDefaultTimeout(5000);
                await blank.SetContentAsync("<!doctype html><meta charset=utf-8><style>body{margin:0}#eq{padding:5px;display:inline-block;font-size:24px}.katex-display{margin:0!important}</style><div id=eq></div>");
                await blank.AddStyleTagAsync(new() { Content = HtmlExporter.InlineFonts(WebAssets.ReadText("vendor/katex.min.css")) });
                await blank.AddScriptTagAsync(new() { Content = WebAssets.ReadText("vendor/katex.min.js") });
                page = blank;
                unavailable = false;
            }
            ct.ThrowIfCancellationRequested();
            // Document data is passed as values, never interpolated into JavaScript or HTML.
            var fits = await page.EvaluateAsync<bool>("""
                async ([tex, color]) => {
                    const el = document.getElementById('eq');
                    el.style.color = color;
                    katex.render(tex, el, {displayMode:true, trust:false, throwOnError:true, maxExpand:500, maxSize:20});
                    await document.fonts.ready;
                    return el.scrollWidth <= 1024 && el.scrollHeight <= 512;
                }
                """, new[] { expression, color });
            if (!fits) return null;
            return await page.Locator("#eq").ScreenshotAsync(new() { OmitBackground = true });
        }
        catch (PlaywrightException error) { LastError = error.Message; return null; }
        finally { gate.Release(); }
    }

    public async ValueTask DisposeAsync()
    {
        await gate.WaitAsync();
        try
        {
            unavailable = true;
            if (browser != null) await browser.CloseAsync();
        }
        finally { playwright?.Dispose(); gate.Release(); }
    }
}
