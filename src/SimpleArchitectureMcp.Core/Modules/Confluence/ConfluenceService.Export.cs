using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using SimpleArchitectureMcp.Server.Core.Security;

namespace SimpleArchitectureMcp.Server.Modules.Confluence;

/// <summary>
/// Page exports for people and note apps such as Obsidian: the Markdown plus all of the page's attachments in an
/// <c>attachments/</c> folder (in a zip), images and attachment links pointing there, the table of contents written
/// out, and same-page links as Obsidian heading links. Attachment bytes only ever go to a file, never into tool output.
/// </summary>
public sealed partial class ConfluenceService
{
    internal const string AttachmentFolder = "attachments";
    internal const long MaxAttachmentBytes = 50L * 1024 * 1024;
    internal const long MaxExportBytes = 200L * 1024 * 1024;

    private static readonly XNamespace Ac = "http://atlassian.com/content";
    private static readonly XNamespace Ri = "http://atlassian.com/resource/identifier";

    /// <param name="Files">Zip entry path (<c>attachments/…</c>) and bytes.</param>
    /// <param name="Missing">Attachments the page shows or links that are not in <paramref name="Files"/>: attached to
    /// another page, too large, or not downloadable.</param>
    internal sealed record PageExport(string Markdown, IReadOnlyList<(string Path, byte[] Content)> Files, int Missing);

    /// <summary>
    /// Renders the page as Markdown for a file (same front matter and body as <see cref="GetPageAsync"/>), with the
    /// table of contents written out and same-page links as heading links. With <paramref name="attachments"/>, every
    /// attachment of the page is downloaded and the images and attachment links point at <c>attachments/…</c>.
    /// </summary>
    /// <param name="maxBytes">Attachment budget for this page; at most <see cref="MaxExportBytes"/>.</param>
    internal async Task<PageExport> ExportMarkdownAsync(ConfluencePage page, bool attachments, CancellationToken ct, long maxBytes = MaxExportBytes)
    {
        maxBytes = Math.Min(maxBytes, MaxExportBytes);
        XElement root;
        try
        {
            root = ConfluenceMarkupConverter.ParseStorage(page.StorageBody ?? string.Empty);
        }
        catch (XmlException)
        {
            return new PageExport(RenderPage(page, storage: false).ToString(), [], 0);
        }

        var headings = Headings(root);
        ResolveToc(root, headings);
        ResolveAnchorLinks(root, headings, page);
        if (!attachments)
        {
            return new PageExport(Render(page, root), [], 0);
        }

        var files = new List<(string Path, byte[] Content)>();
        var local = new Dictionary<string, string>(StringComparer.Ordinal); // attachment title -> entry path
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        long total = 0;
        foreach (var attachment in await Api.GetAttachmentsAsync(page.Id, ct).ConfigureAwait(false))
        {
            if (local.ContainsKey(attachment.Title) || total + (attachment.FileSize ?? 0) > maxBytes)
            {
                continue;
            }

            try
            {
                var bytes = await Api.DownloadAttachmentAsync(attachment, Math.Min(MaxAttachmentBytes, maxBytes - total), ct).ConfigureAwait(false);
                total += bytes.Length;
                var path = AttachmentFolder + "/" + UniqueName(LocalFileName(attachment), used);
                files.Add((path, bytes));
                local[attachment.Title] = path;
            }
            catch (Exception ex) when (ex is ConfluenceApiException or HttpRequestException or HttpIOException && !ct.IsCancellationRequested)
            {
                // Too large, gone, forbidden or cut off after retries: the link keeps pointing at Confluence; carry on with the rest.
            }
        }

        var missing = UseLocalFiles(root, page, local);
        return new PageExport(Render(page, root), files, missing);
    }

    /// <summary>
    /// Points the page's images and attachment links at the local copies in <paramref name="local"/> (attachment title
    /// -> path in the export) and adds the draw.io PNG previews. Returns how many shown or linked attachments have no copy.
    /// </summary>
    private static int UseLocalFiles(XElement root, ConfluencePage page, IReadOnlyDictionary<string, string> local)
    {
        var missing = 0;
        foreach (var image in root.Descendants(Ac + "image").ToList())
        {
            if (image.Element(Ri + "attachment") is { } att && (string?)att.Attribute(Ri + "filename") is { Length: > 0 } name)
            {
                if (IsOnThisPage(att, page) && local.TryGetValue(name, out var path))
                {
                    att.SetAttributeValue(Ri + "filename", LinkPath(path));
                }
                else
                {
                    missing++;
                }
            }
        }

        foreach (var link in root.Descendants(Ac + "link").ToList())
        {
            if (link.Element(Ri + "attachment") is { } att && (string?)att.Attribute(Ri + "filename") is { Length: > 0 } name)
            {
                if (IsOnThisPage(att, page) && local.TryGetValue(name, out var path))
                {
                    link.ReplaceWith(new XElement("a", new XAttribute("href", LinkPath(path)), LinkBody(link) ?? (object)name));
                }
                else
                {
                    missing++;
                }
            }
        }

        foreach (var macro in root.Descendants(Ac + "structured-macro").Where(m => (string?)m.Attribute(Ac + "name") == "drawio").ToList())
        {
            // The draw.io app keeps a PNG preview next to the diagram; show it below the macro placeholder.
            var diagram = Parameter(macro, "diagramName");
            if (!string.IsNullOrEmpty(diagram) && local.TryGetValue(diagram + ".png", out var preview))
            {
                macro.AddAfterSelf(new XElement(Ac + "image", new XAttribute(Ac + "alt", diagram),
                    new XElement(Ri + "attachment", new XAttribute(Ri + "filename", LinkPath(preview)))));
            }
        }

        return missing;
    }

    private static string Render(ConfluencePage page, XElement root) =>
        ConfluenceMarkupConverter.ToMarkdown(root, FrontMatter(page)).ToString();

    /// <summary>YAML front matter (Obsidian shows it as properties); a title YAML would misread is quoted.</summary>
    private static StringBuilder FrontMatter(ConfluencePage page)
    {
        var title = page.Title;
        if (title.Length == 0 || PlainYaml().IsMatch(title) is false)
        {
            title = "\"" + title.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal) + "\"";
        }

        return new StringBuilder($"---\nid: {page.Id}\ntitle: {title}\nversion: {page.Version}\n---\n");
    }

    /// <summary>A file name for the attachment; a draw.io diagram (stored without extension) gets <c>.drawio</c>.</summary>
    private static string LocalFileName(ConfluenceAttachmentFile attachment) =>
        Path.GetExtension(attachment.Title).Length == 0 && attachment.MediaType?.Contains("jgraph", StringComparison.OrdinalIgnoreCase) == true
            ? attachment.Title + ".drawio"
            : attachment.Title;

    /// <summary>
    /// A link destination without spaces or brackets, which CommonMark, GitHub and Obsidian all read the same way.
    /// </summary>
    internal static string LinkPath(string path)
    {
        var sb = new StringBuilder(path.Length);
        foreach (var c in path)
        {
            _ = c switch
            {
                '%' => sb.Append("%25"),
                ' ' => sb.Append("%20"),
                '(' => sb.Append("%28"),
                ')' => sb.Append("%29"),
                '<' => sb.Append("%3C"),
                '>' => sb.Append("%3E"),
                '#' => sb.Append("%23"),
                '?' => sb.Append("%3F"),
                '[' => sb.Append("%5B"),
                ']' => sb.Append("%5D"),
                '^' => sb.Append("%5E"),
                '|' => sb.Append("%7C"),
                _ => sb.Append(c),
            };
        }

        return sb.ToString();
    }

    private static List<XNode>? LinkBody(XElement link) =>
        link.Element(Ac + "plain-text-link-body") is { } plain && plain.Value.Length > 0 ? [new XText(plain.Value)]
        : link.Element(Ac + "link-body") is { } rich && rich.Nodes().Any() ? rich.Nodes().ToList()
        : null;

    private static string? Parameter(XElement macro, string name) =>
        macro.Elements(Ac + "parameter").FirstOrDefault(p => (string?)p.Attribute(Ac + "name") == name)?.Value.Trim();

    /// <summary>An attachment reference without a page, or naming this page, refers to this page's attachments.</summary>
    private static bool IsOnThisPage(XElement attachment, ConfluencePage page) =>
        attachment.Elements().FirstOrDefault() is not { } owner
        || (owner.Name == Ri + "page" && (string?)owner.Attribute(Ri + "content-title") == page.Title);

    private static List<(int Level, string Text)> Headings(XElement root) =>
        root.Descendants()
            .Where(e => e.Name.Namespace == XNamespace.None && e.Name.LocalName is ['h', >= '1' and <= '6'])
            .Select(e => (Level: e.Name.LocalName[1] - '0', Text: Spaces().Replace(e.Value, " ").Trim()))
            .Where(h => h.Text.Length > 0)
            .ToList();

    /// <summary>
    /// A link to a heading of the same note as Obsidian writes it: <c>#Heading%20text</c>. Characters Obsidian can't
    /// carry in a heading link (<c># ^ [ ] |</c>, and <c>:</c>) are left out, as Obsidian does.
    /// </summary>
    internal static string HeadingLink(string heading) =>
        "#" + LinkPath(Spaces().Replace(new string(heading.Where(c => c is not ('#' or '^' or '[' or ']' or '|' or ':')).ToArray()), " ").Trim());

    /// <summary>
    /// Replaces each <c>toc</c> macro with a nested list of the page's headings (honouring minLevel and maxLevel),
    /// as heading links. Only for files: <c>confluence_get_page</c> keeps the macro placeholder, so the Markdown can
    /// be written back without turning the macro into a static list.
    /// </summary>
    internal static void ResolveToc(XElement root, List<(int Level, string Text)> headings)
    {
        foreach (var macro in root.Descendants(Ac + "structured-macro").Where(m => (string?)m.Attribute(Ac + "name") == "toc").ToList())
        {
            var min = int.TryParse(Parameter(macro, "minLevel"), out var a) ? a : 1;
            var max = int.TryParse(Parameter(macro, "maxLevel"), out var b) ? b : 6;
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
    private static XElement TocList(List<(int Level, string Text)> headings, int from, int to, int level)
    {
        var list = new XElement("ul");
        XElement? item = null;
        for (var i = from; i < to;)
        {
            if (headings[i].Level <= level || item is null)
            {
                item = new XElement("li", new XElement("a", new XAttribute("href", HeadingLink(headings[i].Text)), headings[i].Text));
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

    /// <summary>
    /// Confluence links to an anchor on the same page (the heading text, or Confluence's id for it such as
    /// <c>Page-Heading</c>) become heading links when a heading matches; others are left alone.
    /// </summary>
    private static void ResolveAnchorLinks(XElement root, List<(int Level, string Text)> headings, ConfluencePage page)
    {
        var byKey = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (_, text) in headings)
        {
            byKey.TryAdd(AnchorKey(text), text);
            byKey.TryAdd(AnchorKey(page.Title + "-" + text), text); // Confluence's generated heading ids
        }

        foreach (var link in root.Descendants(Ac + "link").ToList())
        {
            var anchor = (string?)link.Attribute(Ac + "anchor");
            var target = link.Elements().FirstOrDefault(e => e.Name.Namespace == Ri);
            var samePage = target is null || (target.Name == Ri + "page" && (string?)target.Attribute(Ri + "content-title") == page.Title);
            if (string.IsNullOrEmpty(anchor) || !samePage || !byKey.TryGetValue(AnchorKey(anchor), out var heading))
            {
                continue;
            }

            link.ReplaceWith(new XElement("a", new XAttribute("href", HeadingLink(heading)), LinkBody(link) ?? (object)heading));
        }
    }

    private static string AnchorKey(string text) => new(text.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());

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

    /// <summary>Writes the Markdown as <paramref name="markdownName"/> and the attachments under <c>attachments/</c>.</summary>
    internal static void WriteZip(Stream destination, string markdownName, PageExport export)
    {
        using var zip = new ZipArchive(destination, ZipArchiveMode.Create, leaveOpen: true);
        using (var writer = new StreamWriter(zip.CreateEntry(markdownName, CompressionLevel.Optimal).Open(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false)))
        {
            writer.Write(export.Markdown);
        }

        foreach (var (path, content) in export.Files)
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

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();

    // A YAML plain scalar that stays a string: no indicator at the start, no ": " or " #", no edge spaces, not a
    // value YAML would read as something else.
    [GeneratedRegex(@"^(?![-?:,\[\]{}#&*!|>'""%@`\s])(?!.*(?::\s|\s#|:$))(?!(?i:true|false|yes|no|on|off|null|~)$)(?![-+]?[\d.])[^\x00-\x1f]*(?<!\s)$")]
    private static partial Regex PlainYaml();
}
