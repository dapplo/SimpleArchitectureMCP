using System.Text.RegularExpressions;
using SimpleArchitectureMcp.Server.Core.Modules;
using SimpleArchitectureMcp.Server.Core.Security;

namespace SimpleArchitectureMcp.Server.Modules.Confluence;

/// <summary>
/// Settings-page download: a page as Markdown, the same content <c>confluence_get_page</c> returns. A page that shows
/// image attachments comes as a zip with the Markdown and an <c>images/</c> folder.
/// </summary>
public sealed partial class ConfluenceService
{
    public async Task<ConversionFile> DownloadPageAsync(string reference, CancellationToken ct)
    {
        var page = await Api.GetPageAsync(ParsePageReference(reference), includeBody: true, ct).ConfigureAwait(false);
        var export = await ExportMarkdownAsync(page, images: true, ct).ConfigureAwait(false);
        if (export.Images.Count == 0)
        {
            return ConversionFile.FromMarkdown(page.Title, export.Markdown);
        }

        using var zip = new MemoryStream();
        WriteZip(zip, LocalSavePath.FileName(page.Title, ".md"), export);
        return new ConversionFile(LocalSavePath.FileName(page.Title, ".zip"), "application/zip", zip.ToArray());
    }

    /// <summary>A page id, or a pasted page URL (…/pages/123/…, …?pageId=123).</summary>
    internal static string ParsePageReference(string? reference)
    {
        var text = reference?.Trim() ?? string.Empty;
        var m = PageIdInUrl().Match(text);
        return m.Success ? m.Groups[1].Value
            : PageId().IsMatch(text) ? text
            : throw new ArgumentException($"'{reference}' is not a page id or a page URL with an id (…/pages/123… or …?pageId=123).");
    }

    [GeneratedRegex(@"(?:/pages/|[?&]pageId=)(\d{1,20})(?!\d)")]
    private static partial Regex PageIdInUrl();
}
