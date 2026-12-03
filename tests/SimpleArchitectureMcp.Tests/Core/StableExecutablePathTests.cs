using SimpleArchitectureMcp.Server.Core.Skills;

namespace SimpleArchitectureMcp.Tests.Core;

public sealed class StableExecutablePathTests : IDisposable
{
    private readonly string _prefix = Path.Combine(Path.GetTempPath(), "sam-brew-" + Guid.NewGuid().ToString("N")[..8]);

    public void Dispose()
    {
        if (Directory.Exists(_prefix))
        {
            Directory.Delete(_prefix, recursive: true);
        }
    }

    private string CreateFile(string relative)
    {
        var path = Path.Combine(_prefix, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "");
        return path;
    }

    [Fact]
    public void A_homebrew_keg_path_becomes_the_opt_path()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Homebrew runs on macOS and Linux");
        var keg = CreateFile("Cellar/simple-architecture-mcp/0.1.75-preview/libexec/simple-architecture-mcp");
        // brew links opt/<formula> to the current keg; a copy of the file stands in for the symlink.
        var opt = CreateFile("opt/simple-architecture-mcp/libexec/simple-architecture-mcp");

        Assert.Equal(opt, StableExecutablePath.For(keg));
    }

    [Fact]
    public void A_keg_path_without_an_opt_link_stays()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Homebrew runs on macOS and Linux");
        var keg = CreateFile("Cellar/simple-architecture-jira/0.1.75-preview/bin/simple-architecture-jira");

        Assert.Equal(keg, StableExecutablePath.For(keg));
    }

    [Theory]
    [InlineData("/opt/sam/simple-architecture-mcp")]
    [InlineData("/home/me/.claude/skills/simple-architecture-jira/bin/simple-architecture-jira")]
    [InlineData("/Cellar/x")]
    public void Other_paths_stay(string path) => Assert.Equal(path, StableExecutablePath.For(path));
}
