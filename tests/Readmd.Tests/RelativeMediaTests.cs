using Readmd.Core;
using Readmd.Diagrams;
using SkiaSharp;

namespace Readmd.Tests;

public class RelativeMediaTests
{
#if MASRAH_CONTENT
    [Fact]
    public async Task WebpMotionUsesTheOriginalFramesOnlyWhenRequested()
    {
        var root = Directory.CreateTempSubdirectory("readmd-animation-");
        try
        {
            var data = Convert.FromBase64String("UklGRoQAAABXRUJQVlA4WAoAAAACAAAAAwAAAwAAQU5JTQYAAAD/////AABBTk1GKAAAAAAAAAAAAAMAAAMAAGQAAAJWUDhMDwAAAC8DwAAABxD9j/4HIqL/AQBBTk1GKAAAAAAAAAAAAAMAAAMAAGQAAABWUDhMDwAAAC8DwAAABxDR//4HIqL/AQA=");
            await File.WriteAllBytesAsync(Path.Combine(root.FullName, "color.webp"), data);
            string path = Path.Combine(root.FullName, "sample.md");
            await using var classic = new ImageLoader(root.FullName) { AllowRemote = false };
            await using var rich = new ImageLoader(root.FullName) { AllowRemote = false, PreserveAnimation = true };
            Assert.Null((await classic.LoadAsync("color.webp", path)).AnimatedWebP);
            Assert.Equal(data, (await rich.LoadAsync("color.webp", path)).AnimatedWebP);
        }
        finally { root.Delete(true); }
    }
#endif
    [Fact]
    public async Task AnIdenticalRelativeUrlCannotReuseAnotherArticlesImageOrCacheAnEarlierFailure()
    {
        var root = Directory.CreateTempSubdirectory("readmd-media-");
        try
        {
            await using var loader = new ImageLoader(root.FullName) { AllowRemote = false };
            foreach (int width in new[] { 2, 3 })
            {
                string folder = root.CreateSubdirectory(width.ToString()).FullName;
                string doc = Path.Combine(folder, "article.md");
                Assert.Equal(DiagramStatus.Failed, (await loader.LoadAsync("logo.png", doc)).Status);
                using var bitmap = new SKBitmap(width, 2);
                using var encoded = bitmap.Encode(SKEncodedImageFormat.Png, 100);
                await File.WriteAllBytesAsync(Path.Combine(folder, "logo.png"), encoded.ToArray());
                var result = await loader.LoadAsync("logo.png", doc);
                Assert.Equal(width, result.PixelWidth);
                Assert.Same(result, await loader.LoadAsync("logo.png", doc));
            }
        }
        finally { root.Delete(true); }
    }
}
