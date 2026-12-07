using System.Text;
using SimpleArchitectureMcp.Server.Core.Security;
using SimpleArchitectureMcp.Server.Core.Tools;

namespace SimpleArchitectureMcp.Server.Modules.Confluence;

/// <summary>
/// Exports a page and its descendants into a local folder, unpacked: the same layout as a zip export, one folder per
/// child page.
/// <code>
/// target/
///   Root.md
///   attachments/…            the root page's attachments
///   Child A/
///     Child A.md
///     attachments/…
///     Grandchild/
///       Grandchild.md
/// </code>
/// Without <c>overwrite</c>, only files that don't exist yet are created: every planned page folder and file is checked
/// before anything is written, and each file is opened with <see cref="FileMode.CreateNew"/>. With it, existing files
/// of the export are replaced. Either way no file is written outside the target folder, also through links.
/// </summary>
public sealed partial class ConfluenceService
{
    public const int MaxTreeDepth = 5;
    public const int MaxTreePages = 500;
    public const int DefaultTreePages = 50;
    internal const long MaxTreeBytes = 1024L * 1024 * 1024;

    /// <param name="Folder">The page's folder relative to the target ("" for the root page).</param>
    /// <param name="FileName">The Markdown file in <paramref name="Folder"/>.</param>
    private sealed record TreeNode(string Id, string Folder, string FileName, int Level);

    /// <summary>
    /// Writes <paramref name="pageId"/> and its child pages down to <paramref name="depth"/> levels (0: the page
    /// alone) as Markdown files with their attachments into <paramref name="targetDir"/>. Returns one line.
    /// </summary>
    /// <param name="intoExisting">Allow a target folder that already has files; they are never replaced.</param>
    /// <param name="overwrite">Allow a non-empty target and replace files the export writes again (e.g. a refresh).</param>
    public async Task<string> ExportTreeAsync(string pageId, string? targetDir, int depth, int maxPages, bool attachments, bool intoExisting, CancellationToken ct) =>
        await ExportTreeAsync(pageId, targetDir, depth, maxPages, attachments, intoExisting, overwrite: false, progress: null, ct).ConfigureAwait(false);

    public async Task<string> ExportTreeAsync(string pageId, string? targetDir, int depth, int maxPages, bool attachments, bool intoExisting, bool overwrite, CancellationToken ct) =>
        await ExportTreeAsync(pageId, targetDir, depth, maxPages, attachments, intoExisting, overwrite, progress: null, ct).ConfigureAwait(false);

    public async Task<string> ExportTreeAsync(string pageId, string? targetDir, int depth, int maxPages, bool attachments, bool intoExisting, bool overwrite,
        IProgress<WorkProgress>? progress, CancellationToken ct)
    {
        if (depth is < 0 or > MaxTreeDepth)
        {
            throw new ArgumentException($"depth must be 0 (the page alone) to {MaxTreeDepth}.");
        }

        if (maxPages is < 1 or > MaxTreePages)
        {
            throw new ArgumentException($"max_pages must be 1 to {MaxTreePages}.");
        }

        // Before any request: a refused folder costs nothing.
        var target = LocalTargetFolder.Validate(targetDir, intoExisting || overwrite);
        var id = await ResolvePageIdAsync(pageId, ct).ConfigureAwait(false);
        var root = await Api.GetPageAsync(id, includeBody: false, ct).ConfigureAwait(false);
        var (nodes, truncated) = await PlanTreeAsync([new TreeNode(root.Id, string.Empty, LocalSavePath.FileName(root.Title, ".md"), 0)],
            depth, maxPages, progress, ct).ConfigureAwait(false);
        var counts = await WriteTreeAsync(target, nodes, attachments, overwrite, progress, ct).ConfigureAwait(false);
        return Summary(counts, $" (depth {depth})", target.Path, attachments,
            truncated ? $"limit reached (max_pages={maxPages}), some pages may be left out" : null);
    }

    private sealed record TreeCounts(int Pages, int Files, int Missing, int Failed);

    /// <summary>Writes the planned pages; every path was checked by <see cref="EnsureNothingExists"/> unless overwriting.</summary>
    private async Task<TreeCounts> WriteTreeAsync(LocalTargetFolder.Target target, List<TreeNode> nodes, bool attachments, bool overwrite,
        IProgress<WorkProgress>? progress, CancellationToken ct)
    {
        if (!overwrite)
        {
            EnsureNothingExists(target, nodes);
        }

        int pages = 0, files = 0, missing = 0, failed = 0;
        long budget = MaxTreeBytes;
        for (var i = 0; i < nodes.Count; i++)
        {
            var node = nodes[i];
            ConfluencePage page;
            try
            {
                page = await Api.GetPageAsync(node.Id, includeBody: true, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (node.Level > 0 && !ct.IsCancellationRequested && ex is ConfluenceApiException or HttpRequestException or HttpIOException)
            {
                failed++; // removed or restricted since it was listed, or the network failed after retries; the rest still goes out
                continue;
            }

            progress?.Report(new WorkProgress(i + 1, nodes.Count, page.Title));
            var export = await ExportMarkdownAsync(page, attachments, ct, budget).ConfigureAwait(false);
            var folder = Path.Combine(target.Path, node.Folder);
            await using (var stream = LocalTargetFolder.Create(target, Path.Combine(folder, node.FileName), overwrite))
            await using (var writer = new StreamWriter(stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false)))
            {
                await writer.WriteAsync(export.Markdown.AsMemory(), ct).ConfigureAwait(false);
            }

            foreach (var (path, content) in export.Files)
            {
                await using var stream = LocalTargetFolder.Create(target, Path.Combine(folder, path.Replace('/', Path.DirectorySeparatorChar)), overwrite);
                await stream.WriteAsync(content, ct).ConfigureAwait(false);
                budget -= content.Length;
            }

            pages++;
            files += export.Files.Count;
            missing += export.Missing;
        }

        return new TreeCounts(pages, files, missing, failed);
    }

    private static string Summary(TreeCounts c, string scope, string targetPath, bool attachments, string? truncatedNote)
    {
        var sb = new StringBuilder($"Exported {c.Pages} page{(c.Pages == 1 ? "" : "s")}{scope} to {targetPath}");
        if (attachments)
        {
            sb.Append($", {c.Files} attachment{(c.Files == 1 ? "" : "s")}");
            if (c.Missing > 0)
            {
                sb.Append($", {c.Missing} not included");
            }
        }

        if (c.Failed > 0)
        {
            sb.Append($", {c.Failed} page{(c.Failed == 1 ? "" : "s")} not readable");
        }

        if (truncatedNote is not null)
        {
            sb.Append("; ").Append(truncatedNote);
        }

        return sb.Append('.').ToString();
    }

    /// <summary>
    /// The pages to export, breadth first (so a page limit keeps the upper levels), with their folders and file names.
    /// Sibling names are unique (case-insensitive) and never <c>attachments</c> or the parent's own file.
    /// </summary>
    /// <param name="reportDeeper">Count pages below <paramref name="depth"/> as left out (a space export).</param>
    private async Task<(List<TreeNode> Nodes, bool Truncated)> PlanTreeAsync(List<TreeNode> roots, int depth, int maxPages,
        IProgress<WorkProgress>? progress, CancellationToken ct, bool reportDeeper = false)
    {
        var nodes = new List<TreeNode>(roots);
        var truncated = false;
        for (var i = 0; i < nodes.Count; i++)
        {
            var parent = nodes[i];
            if (parent.Level >= depth)
            {
                // A space export has no depth of its own: say so when pages lie below its safety limit.
                if (reportDeeper && !truncated && (await Api.GetChildrenAsync(parent.Id, 1, ct).ConfigureAwait(false)).Count > 0)
                {
                    truncated = true;
                }

                continue;
            }

            if (nodes.Count >= maxPages)
            {
                truncated = true;
                break;
            }

            // Every child that still fits, page by page, plus one to tell whether the limit cut some off.
            var children = await Api.GetChildrenAsync(parent.Id, maxPages - nodes.Count + 1, ct).ConfigureAwait(false);
            var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { AttachmentFolder, parent.FileName };
            foreach (var child in children)
            {
                if (nodes.Count >= maxPages)
                {
                    truncated = true;
                    break;
                }

                if (!PageIdPattern(child.Id))
                {
                    continue;
                }

                var name = UniqueName(FolderName(child.Title), used);
                nodes.Add(new TreeNode(child.Id, Path.Combine(parent.Folder, name), name + ".md", parent.Level + 1));
            }

            progress?.Report(new WorkProgress(0, nodes.Count, $"listing pages: {nodes.Count} found"));
        }

        return (nodes, truncated);
    }

    /// <summary>A page folder name: a safe file name, shorter than for single files so nested paths stay well
    /// within the 260-character limit Windows still applies without long-path support.</summary>
    private static string FolderName(string title)
    {
        var name = LocalSavePath.FileName(title, string.Empty);
        return name.Length <= MaxFolderName ? name : LocalSavePath.FileName(name[..MaxFolderName], string.Empty);
    }

    private const int MaxFolderName = 60;

    private static bool PageIdPattern(string id) => PageId().IsMatch(id);

    /// <summary>
    /// Refuses before anything is written when a page's folder, the root page's file or its <c>attachments</c>
    /// folder is already there: an existing target is only ever added to.
    /// </summary>
    private static void EnsureNothingExists(LocalTargetFolder.Target target, List<TreeNode> nodes)
    {
        if (!target.Existed)
        {
            return;
        }

        var taken = new List<string>();
        foreach (var node in nodes)
        {
            var paths = node.Folder.Length == 0
                ? [Path.Combine(target.Path, node.FileName), Path.Combine(target.Path, AttachmentFolder)]
                : new[] { Path.Combine(target.Path, node.Folder) };
            taken.AddRange(paths.Where(p => File.Exists(p) || Directory.Exists(p)));
        }

        if (taken.Count > 0)
        {
            throw new ArgumentException($"{taken[0]}{(taken.Count > 1 ? $" and {taken.Count - 1} more" : "")} already exist{(taken.Count > 1 ? "" : "s")} in {target.Path}; nothing was written. Use a new folder, or overwrite=true to replace them.");
        }
    }
}
