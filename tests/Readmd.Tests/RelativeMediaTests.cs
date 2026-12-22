using Readmd.Core;
using Readmd.Diagrams;
using SkiaSharp;

namespace Readmd.Tests;

public class RelativeMediaTests
{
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
