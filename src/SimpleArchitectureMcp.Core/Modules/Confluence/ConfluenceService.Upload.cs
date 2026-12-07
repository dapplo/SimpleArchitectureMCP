using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using SimpleArchitectureMcp.Server.Core.Security;

namespace SimpleArchitectureMcp.Server.Modules.Confluence;

/// <summary>
/// Uploads an exported Markdown file after it was edited (in Obsidian, an editor, by an agent): only the blocks that
/// were changed are converted, everything else keeps its original storage XHTML. The page id and version come from the
/// file's front matter; a page that changed since the export is refused unless forced.
/// </summary>
public sealed partial class ConfluenceService
{
    internal const long MaxUploadMarkdownBytes = 5L * 1024 * 1024;

    /// <param name="filePath">A .md file written by export-page or export-tree (front matter with id and version).</param>
    /// <param name="pageId">Instead of the id in the front matter.</param>
    /// <param name="force">Upload even when the page has a newer version than the file (the other edits are overwritten where they overlap).</param>
    /// <param name="dryRun">Only say what would change.</param>
    public async Task<string> UploadPageAsync(string filePath, string? pageId, bool force, bool dryRun, string? versionMessage, CancellationToken ct)
    {
        var file = LocalFiles.ValidateUpload(filePath, MaxUploadMarkdownBytes, Size, "file");
        var text = await File.ReadAllTextAsync(file.FullName, Encoding.UTF8, ct).ConfigureAwait(false);
        var (front, body) = SplitFrontMatter(text);

        var reference = !string.IsNullOrWhiteSpace(pageId) ? pageId
            : front.TryGetValue("id", out var fileId) ? fileId
            : throw new ArgumentException($"{file.Name} has no page id in its front matter (id: …). Pass page_id (--page-id).");
        var id = await ResolvePageIdAsync(reference, ct).ConfigureAwait(false);
        var page = await Api.GetPageAsync(id, includeBody: true, ct).ConfigureAwait(false);

        if (front.TryGetValue("version", out var v) && int.TryParse(v, NumberStyles.None, CultureInfo.InvariantCulture, out var fileVersion)
            && fileVersion != page.Version && !force)
        {
            throw new ArgumentException($"Page {id} changed since {file.Name} was exported (version {fileVersion} in the file, {page.Version} now). "
                + "Uploading would undo those edits. Export the page again and redo your change, or pass force=true (--force) to upload anyway.");
        }

        var title = front.TryGetValue("title", out var t) && t.Length > 0 && t != page.Title ? t : null;
        var merge = await MergeAsync(page, body, ct).ConfigureAwait(false);
        if (merge.Unchanged && title is null)
        {
            return $"No changes: {file.Name} matches page {id} (version {page.Version}); nothing was uploaded.";
        }

        var what = $"{Count(merge.Changed, "block")} changed, {Count(merge.Added, "new block")}, {Count(merge.Removed, "block")} removed, "
            + $"{Count(merge.Kept, "block")} kept as they are{(title is null ? "" : $", title -> '{title}'")}";
        if (dryRun)
        {
            return $"Would update page {id} '{page.Title}' (version {page.Version}) from {file.Name}: {what}.";
        }

        // The merge is based on this version: a save by someone else in between must not be overwritten.
        await Api.UpdatePageAsync(id, title ?? page.Title, merge.Storage, page.Version + 1,
            string.IsNullOrWhiteSpace(versionMessage) ? null : versionMessage, ct).ConfigureAwait(false);
        return $"Updated page {id} to version {page.Version + 1} from {file.Name}: {what}. Export it again before the next edit.";
    }

    private static string Count(int n, string noun) => $"{n} {noun}{(n == 1 ? "" : "s")}";

    /// <summary>
    /// Puts <paramref name="edited"/> into the page's storage. Each block of the page is rendered as the export wrote
    /// it (table of contents written out, same-page links, attachment links into <c>attachments/</c> when the file uses
    /// them), so untouched blocks compare equal and keep their original XHTML.
    /// </summary>
    internal async Task<ConfluenceMarkupConverter.MergeResult> MergeAsync(ConfluencePage page, string edited, CancellationToken ct)
    {
        XElement original, copy;
        try
        {
            original = ConfluenceMarkupConverter.ParseStorage(page.StorageBody ?? string.Empty);
            copy = ConfluenceMarkupConverter.ParseStorage(page.StorageBody ?? string.Empty);
        }
        catch (XmlException)
        {
            throw new ArgumentException($"Page {page.Id} has storage XHTML that can't be read, so it can't be merged. Use update-page to replace it.");
        }

        var blocks = ConfluenceMarkupConverter.Blocks(original);
        var copies = ConfluenceMarkupConverter.Blocks(copy);

        // Wrap each block of the copy, so the export rewrites below (which may replace or add nodes) stay inside it.
        var wrappers = new List<XElement>(copies.Count);
        foreach (var nodes in copies)
        {
            var wrapper = new XElement("merge-block");
            nodes[0].AddBeforeSelf(wrapper);
            foreach (var node in nodes)
            {
                node.Remove();
                wrapper.Add(node);
            }

            wrappers.Add(wrapper);
        }

        var headings = Headings(copy);
        ResolveToc(copy, headings);
        ResolveAnchorLinks(copy, headings, page);

        // The file links its attachments locally when it was exported with them; then map those links back.
        var local = new Dictionary<string, string>(StringComparer.Ordinal);   // attachment title -> path in the export
        if (edited.Contains("](" + AttachmentFolder + "/", StringComparison.Ordinal))
        {
            var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var attachment in await Api.GetAttachmentsAsync(page.Id, ct).ConfigureAwait(false))
            {
                if (!local.ContainsKey(attachment.Title))
                {
                    local[attachment.Title] = AttachmentFolder + "/" + UniqueName(LocalFileName(attachment), used);
                }
            }

            UseLocalFiles(copy, page, local);
        }

        var markdown = wrappers.Select(w => ConfluenceMarkupConverter.BlockMarkdown(w.Nodes())).ToList();
        var byLink = local.ToDictionary(p => Uri.UnescapeDataString(LinkPath(p.Value)), p => p.Key, StringComparer.Ordinal);
        return ConfluenceMarkupConverter.Merge(original, blocks, markdown, edited,
            text => ConfluenceMarkupConverter.ToStorage(byLink.Count == 0 ? text : LocalLink().Replace(text, m =>
                byLink.TryGetValue(Uri.UnescapeDataString(m.Groups[2].Value), out var title)
                    ? $"](<attachment:{title}>)"
                    : m.Value)));
    }

    /// <summary>Front matter keys (id, title, version) and the body after it.</summary>
    internal static (Dictionary<string, string> Front, string Body) SplitFrontMatter(string text)
    {
        var front = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        text = text.TrimStart('﻿').Replace("\r\n", "\n", StringComparison.Ordinal);
        var end = text.StartsWith("---\n", StringComparison.Ordinal) ? text.IndexOf("\n---\n", 3, StringComparison.Ordinal) : -1;
        if (end < 0)
        {
            return (front, text);
        }

        foreach (var line in text[4..end].Split('\n'))
        {
            if (line.IndexOf(':', StringComparison.Ordinal) is var colon and > 0)
            {
                var value = line[(colon + 1)..].Trim();
                if (value.Length >= 2 && value[0] == '"' && value[^1] == '"')
                {
                    value = value[1..^1].Replace("\\\"", "\"", StringComparison.Ordinal).Replace("\\\\", "\\", StringComparison.Ordinal);
                }

                front[line[..colon].Trim()] = value;
            }
        }

        return (front, text[(end + 5)..]);
    }

    /// <summary>A Markdown link or image destination: <c>](attachments/…)</c>, optionally in angle brackets.</summary>
    [GeneratedRegex(@"\]\((<?)(attachments/[^)>\s]+)(>?)\)")]
    private static partial Regex LocalLink();
}
