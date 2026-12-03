using System.Text.RegularExpressions;
using SimpleArchitectureMcp.Server.Core.Modules;
using SimpleArchitectureMcp.Server.Core.Security;

namespace SimpleArchitectureMcp.Server.Modules.Confluence;

/// <summary>
/// Settings-page download: a page as Markdown, the same content <c>confluence_get_page</c> returns. A page with
/// attachments comes as a zip with the Markdown and an <c>attachments/</c> folder.
/// </summary>
public sealed partial class ConfluenceService
{
    public async Task<ConversionFile> DownloadPageAsync(string reference, CancellationToken ct)
    {
        var page = await Api.GetPageAsync(await ResolvePageIdAsync(reference, ct).ConfigureAwait(false), includeBody: true, ct).ConfigureAwait(false);
        var export = await ExportMarkdownAsync(page, attachments: true, ct).ConfigureAwait(false);
        if (export.Files.Count == 0)
        {
            return ConversionFile.FromMarkdown(page.Title, export.Markdown);
        }

        using var zip = new MemoryStream();
        WriteZip(zip, LocalSavePath.FileName(page.Title, ".md"), export);
        return new ConversionFile(LocalSavePath.FileName(page.Title, ".zip"), "application/zip", zip.ToArray());
    }

    /// <summary>A page id, or a pasted page URL (…/pages/123/…, …?pageId=123).</summary>
    internal static string ParsePageReference(string? reference) => ValidateId(reference);

    [GeneratedRegex(@"(?:/pages/(?:edit-v2/|edit/)?|[?&]pageId=)(\d{1,20})(?!\d)")]
    private static partial Regex PageIdInUrl();
}
