namespace Readmd.Tests;

internal static class RepoFiles
{
    // --artifacts-path can put the entire test output on a different volume. Keep
    // the conventional search as a fallback for deterministic/re-mapped source paths.
    public static string Root { get; } = Locate();
    public static string PathFor(params string[] parts) => Path.Combine(Root, Path.Combine(parts));

    private static string Locate([System.Runtime.CompilerServices.CallerFilePath] string source = "")
    {
        foreach (var start in new[] { Path.GetDirectoryName(source), AppContext.BaseDirectory })
            for (var dir = start; !string.IsNullOrEmpty(dir); dir = Path.GetDirectoryName(dir))
                if (File.Exists(Path.Combine(dir, "Readmd.slnx"))) return dir;
        throw new DirectoryNotFoundException("Cannot locate the readmd test fixtures.");
    }
}
