using System.IO.Compression;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using SimpleArchitectureMcp.Server.Core.Security;

namespace SimpleArchitectureMcp.Server.Modules.Confluence;

/// <summary>
/// Page exports with images: the page's own image attachments (and draw.io previews) are downloaded and packed
/// next to the Markdown in a zip, linked as <c>images/&lt;file&gt;</c>. Image bytes only ever go to a file, never
/// into tool output.
/// </summary>
public sealed partial class ConfluenceService
{
    internal const string ImageFolder = "images";
    internal const long MaxImageBytes = 50L * 1024 * 1024;
    internal const long MaxExportImageBytes = 200L * 1024 * 1024;

    private static readonly XNamespace Ac = "http://atlassian.com/content";
    private static readonly XNamespace Ri = "http://atlassian.com/resource/identifier";

    /// <param name="Images">Zip entry path (<c>images/…</c>) and bytes.</param>
    /// <param name="Missing">Referenced images that are not attachments of this page or could not be downloaded.</param>
    internal sealed record PageExport(string Markdown, IReadOnlyList<(string Path, byte[] Content)> Images, int Missing);

    /// <summary>
    /// Renders the page as Markdown for a file (same header and body as <see cref="GetPageAsync"/>), with a table of
    /// contents macro written out as a list of the page's headings. With <paramref name="images"/>, the page's image
    /// attachments are downloaded and the image links point at <c>images/…</c>; pages without attachment images
    /// cost no extra request.
    /// </summary>
    internal async Task<PageExport> ExportMarkdownAsync(ConfluencePage page, bool images, CancellationToken ct)
    {
        XElement root;
        try
        {
            root = ConfluenceMarkupConverter.ParseStorage(page.StorageBody ?? string.Empty);
        }
        catch (XmlException)
        {
            return new PageExport(RenderPage(page, storage: false).ToString(), [], 0);
        }

        ResolveToc(root);
        if (!images)
        {
            return new PageExport(Render(page, root), [], 0);
        }

        // Each reference: the attachment it names, and how to point it at the local copy.
        var references = new List<(string FileName, Action<string> Link, bool Optional)>();
        var missing = 0;
        foreach (var image in root.Descendants(Ac + "image"))
        {
            if (image.Element(Ri + "attachment") is { } att && (string?)att.Attribute(Ri + "filename") is { Length: > 0 } name)
            {
                if (IsOnThisPage(att, page))
                {
                    references.Add((name, local => att.SetAttributeValue(Ri + "filename", local), false));
                }
                else
                {
                    missing++; // an attachment of another page keeps its link
                }
            }
        }

        foreach (var macro in root.Descendants(Ac + "structured-macro").Where(m => (string?)m.Attribute(Ac + "name") == "drawio").ToList())
        {
            var diagram = macro.Elements(Ac + "parameter").FirstOrDefault(p => (string?)p.Attribute(Ac + "name") == "diagramName")?.Value.Trim();
            if (!string.IsNullOrEmpty(diagram))
            {
                // The draw.io app keeps a PNG preview next to the diagram; show it below the macro placeholder.
                references.Add((diagram + ".png", local => macro.AddAfterSelf(new XElement(Ac + "image",
                    new XAttribute(Ac + "alt", diagram), new XElement(Ri + "attachment", new XAttribute(Ri + "filename", local)))), true));
            }
        }

        var files = new List<(string Path, byte[] Content)>();
        if (references.Count > 0)
        {
            var attachments = await Api.GetAttachmentsAsync(page.Id, ct).ConfigureAwait(false);
            var byTitle = new Dictionary<string, ConfluenceAttachmentFile>(StringComparer.Ordinal);
            foreach (var a in attachments)
            {
                byTitle.TryAdd(a.Title, a);
            }

            var local = new Dictionary<string, string?>(StringComparer.Ordinal); // attachment title -> entry path (null: failed)
            var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            long total = 0;
            foreach (var (fileName, link, optional) in references)
            {
                if (!local.TryGetValue(fileName, out var path))
                {
                    path = null;
                    if (byTitle.TryGetValue(fileName, out var attachment) && total + (attachment.FileSize ?? 0) <= MaxExportImageBytes)
                    {
                        try
                        {
                            var bytes = await Api.DownloadAttachmentAsync(attachment, Math.Min(MaxImageBytes, MaxExportImageBytes - total), ct).ConfigureAwait(false);
                            total += bytes.Length;
                            path = ImageFolder + "/" + UniqueName(fileName, used);
                            files.Add((path, bytes));
                        }
                        catch (ConfluenceApiException)
                        {
                            // Too large, gone or forbidden: keep the original link and carry on with the rest.
                        }
                    }

                    local[fileName] = path;
                }

                if (path is not null)
                {
                    link(path);
                }
                else if (!optional)
                {
                    missing++;
                }
            }
        }

        return new PageExport(Render(page, root), files, missing);
    }

    private static string Render(ConfluencePage page, XElement root) =>
        ConfluenceMarkupConverter.ToMarkdown(root, new StringBuilder($"---\nid: {page.Id}\ntitle: {page.Title}\nversion: {page.Version}\n---\n")).ToString();

    /// <summary>
    /// Replaces each <c>toc</c> macro with a nested list of the page's headings (honouring minLevel and maxLevel),
    /// linked with the anchors Markdown viewers such as GitHub generate. Only for files: <c>confluence_get_page</c>
    /// keeps the macro placeholder, so the Markdown can be written back without turning the macro into a static list.
    /// </summary>
    internal static void ResolveToc(XElement root)
    {
        var macros = root.Descendants(Ac + "structured-macro").Where(m => (string?)m.Attribute(Ac + "name") == "toc").ToList();
        if (macros.Count == 0)
        {
            return;
        }

        var slugs = new Dictionary<string, int>(StringComparer.Ordinal);
        var headings = root.Descendants()
            .Where(e => e.Name.Namespace == XNamespace.None && e.Name.LocalName is ['h', >= '1' and <= '6'])
            .Select(e => (Level: e.Name.LocalName[1] - '0', Text: Spaces().Replace(e.Value, " ").Trim()))
            .Where(h => h.Text.Length > 0)
            .Select(h => (h.Level, h.Text, Anchor: Slug(h.Text, slugs)))
            .ToList();

        foreach (var macro in macros)
        {
            int Level(string name, int fallback) =>
                int.TryParse(macro.Elements(Ac + "parameter").FirstOrDefault(p => (string?)p.Attribute(Ac + "name") == name)?.Value.Trim(), out var v) ? v : fallback;

            var min = Level("minLevel", 1);
            var max = Level("maxLevel", 6);
            var shown = headings.Where(h => h.Level >= min && h.Level <= max).ToList();
            var list = shown.Count == 0 ? null : TocList(shown, 0, shown.Count, shown.Min(h => h.Level));
            // A macro alone in its paragraph replaces the paragraph; an empty table of contents disappears.
            var target = macro.Parent is { Name.LocalName: "p" } p && p.Nodes().All(n => n == macro || n is XText { Value: var t } && string.IsNullOrWhiteSpace(t)) ? p : macro;
            if (list is null)
            {
                target.Remove();
            }
            else
            {
                target.ReplaceWith(list);
            }
        }
    }

    /// <summary>A list of headings[from..to); deeper headings nest under the item before them.</summary>
    private static XElement TocList(List<(int Level, string Text, string Anchor)> headings, int from, int to, int level)
    {
        var list = new XElement("ul");
        XElement? item = null;
        for (var i = from; i < to;)
        {
            if (headings[i].Level <= level || item is null)
            {
                item = new XElement("li", new XElement("a", new XAttribute("href", "#" + headings[i].Anchor), headings[i].Text));
                list.Add(item);
                i++;
                continue;
            }

            var end = i;
            while (end < to && headings[end].Level > level)
            {
                end++;
            }

            item.Add(TocList(headings, i, end, headings.Skip(i).Take(end - i).Min(h => h.Level)));
            i = end;
        }

        return list;
    }

    /// <summary>GitHub's heading anchor: lower case, punctuation dropped, spaces as '-', repeats numbered.</summary>
    private static string Slug(string text, Dictionary<string, int> seen)
    {
        var sb = new StringBuilder(text.Length);
        foreach (var c in text.ToLowerInvariant())
        {
            if (char.IsLetterOrDigit(c) || c is '-' or '_')
            {
                sb.Append(c);
            }
            else if (c == ' ')
            {
                sb.Append('-');
            }
        }

        var slug = sb.ToString();
        if (seen.TryGetValue(slug, out var n))
        {
            seen[slug] = n + 1;
            return $"{slug}-{n}";
        }

        seen[slug] = 1;
        return slug;
    }

    [System.Text.RegularExpressions.GeneratedRegex(@"\s+")]
    private static partial System.Text.RegularExpressions.Regex Spaces();

    /// <summary>An attachment reference without a page, or naming this page, refers to this page's attachments.</summary>
    private static bool IsOnThisPage(XElement attachment, ConfluencePage page) =>
        attachment.Elements().FirstOrDefault() is not { } owner
        || (owner.Name == Ri + "page" && (string?)owner.Attribute(Ri + "content-title") == page.Title);

    private static string UniqueName(string fileName, HashSet<string> used)
    {
        var safe = LocalSavePath.FileName(fileName, string.Empty);
        var stem = Path.GetFileNameWithoutExtension(safe);
        var extension = Path.GetExtension(safe);
        var name = safe;
        for (var i = 2; !used.Add(name); i++)
        {
            name = $"{stem}-{i}{extension}";
        }

        return name;
    }

    /// <summary>Writes the Markdown as <paramref name="markdownName"/> and the images under <c>images/</c>.</summary>
    internal static void WriteZip(Stream destination, string markdownName, PageExport export)
    {
        using var zip = new ZipArchive(destination, ZipArchiveMode.Create, leaveOpen: true);
        using (var writer = new StreamWriter(zip.CreateEntry(markdownName, CompressionLevel.Optimal).Open(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false)))
        {
            writer.Write(export.Markdown);
        }

        foreach (var (path, content) in export.Images)
        {
            using var entry = zip.CreateEntry(path, CompressionLevel.Fastest).Open();
            entry.Write(content);
        }
    }

    /// <summary>An earlier zip export: a Markdown file at the top level that starts with the export header.</summary>
    private static bool IsEarlierZipExport(string path)
    {
        try
        {
            using var zip = ZipFile.OpenRead(path);
            foreach (var entry in zip.Entries)
            {
                if (entry.FullName.Contains('/') || !entry.FullName.EndsWith(".md", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                using var reader = new StreamReader(entry.Open());
                var head = new char[8];
                return reader.ReadBlock(head, 0, head.Length) == head.Length && new string(head) == "---\nid: ";
            }
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException)
        {
            // not a zip, or unreadable
        }

        return false;
    }
}
