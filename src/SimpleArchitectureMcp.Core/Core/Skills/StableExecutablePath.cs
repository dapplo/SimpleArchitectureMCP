namespace SimpleArchitectureMcp.Server.Core.Skills;

/// <summary>
/// The path to write into a skill or an MCP client config for this executable, one that still works after an update.
/// Homebrew runs a program from its versioned keg (<c>&lt;prefix&gt;/Cellar/&lt;formula&gt;/&lt;version&gt;/…</c>), and
/// <c>brew upgrade</c> deletes that folder. Its <c>&lt;prefix&gt;/opt/&lt;formula&gt;</c> link always points at the current version.
/// </summary>
public static class StableExecutablePath
{
    /// <summary>
    /// Maps <c>&lt;prefix&gt;/Cellar/&lt;formula&gt;/&lt;version&gt;/&lt;rest&gt;</c> to <c>&lt;prefix&gt;/opt/&lt;formula&gt;/&lt;rest&gt;</c> when
    /// that file exists; any other path is returned unchanged.
    /// </summary>
    public static string For(string path)
    {
        if (OperatingSystem.IsWindows())
        {
            return path;
        }

        var parts = path.Split('/');
        // The last "Cellar" wins: a prefix folder could itself be called Cellar.
        var cellar = Array.LastIndexOf(parts, "Cellar");
        if (cellar < 1 || parts.Length - cellar < 5)
        {
            // Needs at least <formula>/<version>/<file> after Cellar.
            return path;
        }

        var prefix = string.Join('/', parts[..cellar]);
        var rest = string.Join('/', parts[(cellar + 3)..]);
        var stable = $"{prefix}/opt/{parts[cellar + 1]}/{rest}";
        return File.Exists(stable) ? stable : path;
    }
}
