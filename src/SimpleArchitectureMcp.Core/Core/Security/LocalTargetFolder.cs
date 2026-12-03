using SimpleArchitectureMcp.Server.Core.Cli;
using SimpleArchitectureMcp.Server.Core.Settings;

namespace SimpleArchitectureMcp.Server.Core.Security;

/// <summary>
/// Guards for tools that write a whole folder of files (an unpacked export) on the user's machine. On top of the
/// <see cref="PathGuard"/> rules for single files (no hidden or AppData folders, links followed), the target must not
/// be a file-system root, an operating-system or program folder, or simple-architecture-mcp's own install, skill or
/// settings folder. It must be empty or new unless the caller allows an existing folder. Files are created with
/// <see cref="CreateNew"/>, which never replaces one; only <see cref="Create"/> with <c>overwrite</c> replaces files,
/// and never outside the target.
/// </summary>
public static class LocalTargetFolder
{
    private static readonly AsyncLocal<IReadOnlyList<string>?> OwnFoldersOverride = new();

    /// <summary>Tests: treat these as the program's own folders instead of the test runner's (in the current async flow).</summary>
    internal static void UseOwnFolders(IReadOnlyList<string>? folders) => OwnFoldersOverride.Value = folders;

    private static StringComparison Comparison => OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;

    /// <param name="Path">The folder as given (full path).</param>
    /// <param name="RealPath">The folder with every link along the way followed; files are checked against it.</param>
    public sealed record Target(string Path, string RealPath, bool Existed);

    /// <summary>
    /// Validates <paramref name="path"/> as a target folder. Without <paramref name="allowExisting"/>, a folder that
    /// exists must be empty. The folder is not created here.
    /// </summary>
    public static Target Validate(string? path, bool allowExisting, string parameter = "target_dir", string allowParameter = "into_existing or overwrite")
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            throw new ArgumentException($"{parameter} is required.");
        }

        var p = path.Trim();
        if (p.StartsWith('~'))
        {
            p = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) + p[1..];
        }

        var full = System.IO.Path.TrimEndingDirectorySeparator(System.IO.Path.GetFullPath(p));
        if (File.Exists(full))
        {
            throw new ArgumentException($"{parameter} {full} is a file; give a folder.");
        }

        PathGuard.EnsureOrdinary(full, [], () =>
            new ArgumentException($"Refusing to write to {full}: hidden and application-data folders are off limits."));

        var real = System.IO.Path.TrimEndingDirectorySeparator(PathGuard.Resolve(full));
        foreach (var candidate in new[] { full, real })
        {
            if (ProtectedReason(candidate) is { } reason)
            {
                throw new ArgumentException($"Refusing to write to {full}: {reason}.");
            }
        }

        var existed = Directory.Exists(full);
        if (existed && !allowExisting && Directory.EnumerateFileSystemEntries(full).Any())
        {
            throw new ArgumentException($"{full} is not empty. Pass an empty or new folder, or pass {allowParameter}.");
        }

        return new Target(full, real, existed);
    }

    /// <summary>
    /// Why <paramref name="fullPath"/> may not be written to, or null: a file-system root, an operating-system or
    /// program folder, or one of simple-architecture-mcp's own folders.
    /// </summary>
    internal static string? ProtectedReason(string fullPath)
    {
        var path = System.IO.Path.TrimEndingDirectorySeparator(fullPath);
        var root = System.IO.Path.GetPathRoot(path);
        if (root is not null && string.Equals(System.IO.Path.TrimEndingDirectorySeparator(root), path, Comparison))
        {
            return "a file-system root";
        }

        if (string.Equals(path, Home(), Comparison))
        {
            return "the home folder itself; use a folder inside it";
        }

        if (OwnFolders().FirstOrDefault(f => IsInside(path, f)) is not null)
        {
            return "simple-architecture-mcp's own program, skill or settings folder";
        }

        if (SystemFolders().FirstOrDefault(f => IsInside(path, f)) is { } system
            && !TempFolders().Any(t => IsInside(path, t) && t.Length > system.Length))
        {
            return "an operating-system or program folder";
        }

        return null;
    }

    /// <summary>
    /// Creates <paramref name="file"/> (inside <paramref name="target"/>) for writing; fails when it exists, so nothing
    /// is ever replaced, also when another process created it a moment ago. The real path, links followed, must stay
    /// inside the target's real path: a folder in an existing target can't be a link that leads elsewhere.
    /// </summary>
    public static FileStream CreateNew(Target target, string file) => Create(target, file, overwrite: false);

    /// <summary>
    /// As <see cref="CreateNew"/>; with <paramref name="overwrite"/> an existing file at that path is replaced. Only a
    /// file is replaced, never a folder, and only once its real path is known to lie inside the target: a link is
    /// removed (not followed) and a new file is created in its place.
    /// </summary>
    public static FileStream Create(Target target, string file, bool overwrite)
    {
        var full = System.IO.Path.GetFullPath(file);
        var folder = System.IO.Path.GetDirectoryName(full)!;
        if (!IsInside(full, target.Path) || !IsInside(PathGuard.Resolve(full), target.RealPath))
        {
            throw new ArgumentException($"Refusing to write {full}: it lies outside {target.Path} (a link or '..').");
        }

        Directory.CreateDirectory(folder);
        if (!IsInside(PathGuard.Resolve(full), target.RealPath))
        {
            throw new ArgumentException($"Refusing to write {full}: it lies outside {target.Path} (a link).");
        }

        if (Directory.Exists(full))
        {
            throw new ArgumentException($"{full} is a folder; it was left unchanged.");
        }

        if (overwrite && File.Exists(full))
        {
            File.Delete(full); // a link goes, not what it points at; CreateNew below still refuses a file planted meanwhile
        }

        try
        {
            return new FileStream(full, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        }
        // Windows reports a folder in the way as access denied rather than as an existing file.
        catch (Exception e) when (e is IOException or UnauthorizedAccessException && (File.Exists(full) || Directory.Exists(full)))
        {
            throw new ArgumentException($"{full} already exists; it was left unchanged.");
        }
    }

    /// <summary>True when <paramref name="path"/> is <paramref name="folder"/> or inside it.</summary>
    internal static bool IsInside(string path, string folder)
    {
        var f = System.IO.Path.TrimEndingDirectorySeparator(folder);
        return string.Equals(System.IO.Path.TrimEndingDirectorySeparator(path), f, Comparison)
            || path.StartsWith(f + System.IO.Path.DirectorySeparatorChar, Comparison);
    }

    private static string Home() => System.IO.Path.TrimEndingDirectorySeparator(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));

    /// <summary>The program's folder, its skill folder and the settings folder, as given and with links followed.</summary>
    private static IEnumerable<string> OwnFolders()
    {
        var folders = OwnFoldersOverride.Value ?? new[]
        {
            AppContext.BaseDirectory,
            SingleSkill.SkillFolder(),
            System.IO.Path.GetDirectoryName(SettingsStore.DefaultPath()) ?? string.Empty,
        };
        return Expand(folders);
    }

    /// <summary>Operating-system and program folders; the temp folder under them (e.g. macOS /private/var/folders) stays allowed.</summary>
    private static IEnumerable<string> SystemFolders()
    {
        if (OperatingSystem.IsWindows())
        {
            return Expand(
            [
                Environment.GetFolderPath(Environment.SpecialFolder.Windows),
                Environment.GetFolderPath(Environment.SpecialFolder.System),
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
                Environment.GetFolderPath(Environment.SpecialFolder.CommonProgramFiles),
                Environment.GetFolderPath(Environment.SpecialFolder.CommonProgramFilesX86),
                Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), // C:\ProgramData
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            ]);
        }

        return Expand(
        [
            "/bin", "/boot", "/dev", "/etc", "/lib", "/lib32", "/lib64", "/libx32", "/opt", "/proc", "/run", "/sbin",
            "/snap", "/srv", "/sys", "/usr", "/var",
            // macOS
            "/System", "/Library", "/Applications", "/private/etc", "/private/var", "/cores",
            System.IO.Path.Combine(Home(), "Library"),
        ]);
    }

    private static IEnumerable<string> TempFolders() => Expand([System.IO.Path.GetTempPath(), "/var/tmp", "/tmp"]);

    private static List<string> Expand(IEnumerable<string> folders) =>
        folders.Where(f => !string.IsNullOrWhiteSpace(f))
            .Select(f => System.IO.Path.TrimEndingDirectorySeparator(System.IO.Path.GetFullPath(f)))
            .SelectMany(f => new[] { f, System.IO.Path.TrimEndingDirectorySeparator(PathGuard.Resolve(f)) })
            .Distinct()
            .ToList();
}
