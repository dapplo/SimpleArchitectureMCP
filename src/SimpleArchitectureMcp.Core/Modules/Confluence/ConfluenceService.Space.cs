using System.Text.RegularExpressions;
using SimpleArchitectureMcp.Server.Core.Security;
using SimpleArchitectureMcp.Server.Core.Tools;

namespace SimpleArchitectureMcp.Server.Modules.Confluence;

/// <summary>
/// Page references that carry no id (a title link, a space link), and exporting a whole space.
/// </summary>
public sealed partial class ConfluenceService
{
    public const int MaxSpacePages = 5000;
    public const int DefaultSpacePages = 1000;
    internal const int MaxSpaceDepth = 30;

    /// <summary>
    /// The page id for anything <see cref="ValidateId"/> takes, plus references without an id, looked up on the configured
    /// Confluence: <c>…/display/SPACE/Page+Title</c> and <c>…/viewpage.action?spaceKey=SPACE&amp;title=Title</c> (one search),
    /// and a space link (<c>…/display/SPACE</c>, <c>…/spaces/SPACE</c>, <c>…/spaces/SPACE/overview</c>), which means the
    /// space's home page.
    /// </summary>
    internal async Task<string> ResolvePageIdAsync(string? reference, CancellationToken ct)
    {
        if (TryValidateId(reference, out var id))
        {
            return id;
        }

        var text = reference?.Trim() ?? string.Empty;
        if (DisplayUrl().Match(text) is { Success: true } display)
        {
            return await FindByTitleAsync(Unescape(display.Groups[1].Value), Unescape(display.Groups[2].Value), reference, ct).ConfigureAwait(false);
        }

        if (QueryValue(text, "spaceKey") is { } space && QueryValue(text, "title") is { } title)
        {
            return await FindByTitleAsync(space, title, reference, ct).ConfigureAwait(false);
        }

        if (SpaceKeyOfLink(text) is { } key)
        {
            var roots = await Api.GetSpaceRootsAsync(CheckSpaceKey(key, reference), 1, ct).ConfigureAwait(false);
            return roots.HomepageId ?? throw new ArgumentException($"Space {roots.Key} has no home page; give a page of it instead.");
        }

        return ValidateId(reference);   // throws with the list of what is accepted
    }

    /// <summary>
    /// <see cref="ExportTreeAsync(string, string?, int, int, bool, bool, bool, bool, IProgress{WorkProgress}?, CancellationToken)"/> for
    /// <paramref name="pageId"/>, or <see cref="ExportSpaceAsync"/> when <paramref name="space"/> is given (then
    /// <paramref name="depth"/> is ignored). <paramref name="maxPages"/> null: the default of the chosen export.
    /// </summary>
    public Task<string> ExportAsync(string? pageId, string? space, string? targetDir, int depth, int? maxPages, bool attachments, bool intoExisting,
        bool overwrite, bool resume, IProgress<WorkProgress>? progress, CancellationToken ct)
    {
        var hasPage = !string.IsNullOrWhiteSpace(pageId);
        var hasSpace = !string.IsNullOrWhiteSpace(space);
        if (hasPage == hasSpace)
        {
            throw new ArgumentException("Give either page_id (a page and its children) or space (the whole space).");
        }

        return hasSpace
            ? ExportSpaceAsync(space!, targetDir, maxPages ?? DefaultSpacePages, attachments, intoExisting, overwrite, resume, progress, ct)
            : ExportTreeAsync(pageId!, targetDir, depth, maxPages ?? DefaultTreePages, attachments, intoExisting, overwrite, resume, progress, ct);
    }

    /// <summary>
    /// Exports every page of a space into <paramref name="targetDir"/>: each top-level page (the home page first) with all
    /// its descendants, in the layout of <see cref="ExportTreeAsync(string, string?, int, int, bool, bool, bool, bool, IProgress{WorkProgress}?, CancellationToken)"/>.
    /// A space with one top-level page puts it straight into the target; otherwise each gets its own folder. Returns one line.
    /// </summary>
    /// <param name="space">A space key, or a link to the space or to any of its pages.</param>
    public async Task<string> ExportSpaceAsync(string space, string? targetDir, int maxPages, bool attachments, bool intoExisting, bool overwrite,
        bool resume, IProgress<WorkProgress>? progress, CancellationToken ct)
    {
        var key = ParseSpaceKey(space);
        if (maxPages is < 1 or > MaxSpacePages)
        {
            throw new ArgumentException($"max_pages must be 1 to {MaxSpacePages}.");
        }

        var target = LocalTargetFolder.Validate(targetDir, intoExisting || overwrite || resume, allowParameter: AllowExisting);
        var info = await Api.GetSpaceRootsAsync(key, maxPages + 1, ct).ConfigureAwait(false);   // one more: were some left out?
        var roots = info.RootPages.Where(r => PageIdPattern(r.Id)).ToList();
        if (info.HomepageId is { } home && roots.FindIndex(r => r.Id == home) is var at and > 0)
        {
            (roots[0], roots[at]) = (roots[at], roots[0]);   // the home page first
        }
        else if (info.HomepageId is { } missingHome && roots.Count == 0)
        {
            roots.Add(new ConfluencePageRef(missingHome, (await Api.GetPageAsync(missingHome, includeBody: false, ct).ConfigureAwait(false)).Title));
        }

        if (roots.Count == 0)
        {
            return $"Space {info.Key} has no pages you can read; nothing was written.";
        }

        var rootNodes = new List<TreeNode>();
        if (roots.Count == 1)
        {
            rootNodes.Add(new TreeNode(roots[0].Id, string.Empty, LocalSavePath.FileName(roots[0].Title, ".md"), 0));
        }
        else
        {
            var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { AttachmentFolder };
            foreach (var root in roots.Take(maxPages))
            {
                var name = UniqueName(FolderName(root.Title), used);
                rootNodes.Add(new TreeNode(root.Id, name, name + ".md", 0));
            }
        }
        var (nodes, truncated) = await PlanTreeAsync(rootNodes, MaxSpaceDepth, maxPages, progress, ct, reportDeeper: true).ConfigureAwait(false);
        truncated |= roots.Count > maxPages;
        var counts = await WriteTreeAsync(target, nodes, attachments, overwrite, resume, progress, ct).ConfigureAwait(false);
        return Summary(counts, $" of space {info.Key} ({info.Name})", target.Path, attachments,
            truncated ? $"limit reached (max_pages={maxPages}, or deeper than {MaxSpaceDepth} levels), some pages may be left out" : null);
    }

    private async Task<string> FindByTitleAsync(string space, string title, string? reference, CancellationToken ct)
    {
        title = title.Trim();
        var cql = $"type = page AND space = \"{CqlString(CheckSpaceKey(space, reference))}\" AND title = \"{CqlString(title)}\"";
        var hits = await Api.SearchAsync(cql, 5, ct).ConfigureAwait(false);
        var hit = hits.FirstOrDefault(h => string.Equals(h.Title, title, StringComparison.Ordinal))
                  ?? hits.FirstOrDefault(h => string.Equals(h.Title, title, StringComparison.OrdinalIgnoreCase))
                  ?? (hits.Count == 1 ? hits[0] : null);
        return hit?.Id ?? throw new ArgumentException($"No page '{title}' found in space {space} for '{reference}'.");
    }

    /// <summary>The space key of a space reference: a key, or any space or page link that names the space.</summary>
    internal static string ParseSpaceKey(string? reference)
    {
        var text = reference?.Trim() ?? string.Empty;
        string? key = null;
        if (ConfluenceCql.IsSpaceKey(text))
        {
            key = text;
        }
        else if (SpaceKeyOfLink(text) is { } link)
        {
            key = link;
        }
        else if (DisplayUrl().Match(text) is { Success: true } display)
        {
            key = Unescape(display.Groups[1].Value);
        }
        else if (QueryValue(text, "spaceKey") is { } fromQuery)
        {
            key = fromQuery;
        }
        else if (SpacePath().Match(text) is { Success: true } path)
        {
            key = Unescape(path.Groups[1].Value);
        }

        return key is not null ? CheckSpaceKey(key, reference)
            : throw new ArgumentException($"'{reference}' is not a space key or a space link (…/display/SPACE, …/spaces/SPACE).");
    }

    private static string? SpaceKeyOfLink(string text)
    {
        if (text.Contains("viewspace.action", StringComparison.OrdinalIgnoreCase))
        {
            return QueryValue(text, "key");
        }

        return SpaceLink().Match(text) is { Success: true } m ? Unescape(m.Groups[1].Value) : null;
    }

    private static string CheckSpaceKey(string key, string? reference) =>
        ConfluenceCql.IsSpaceKey(key) ? key : throw new ArgumentException($"Invalid space key '{key}' in '{reference}'.");

    private static string? QueryValue(string url, string name)
    {
        var query = url.IndexOf('?', StringComparison.Ordinal) is var q and >= 0 ? url[(q + 1)..].Split('#')[0] : null;
        foreach (var pair in query?.Split('&') ?? [])
        {
            var eq = pair.IndexOf('=', StringComparison.Ordinal);
            if (eq > 0 && string.Equals(pair[..eq], name, StringComparison.Ordinal) && pair[(eq + 1)..] is { Length: > 0 } value)
            {
                return Unescape(value);
            }
        }

        return null;
    }

    private static string Unescape(string s) => Uri.UnescapeDataString(s.Replace('+', ' '));

    private static string CqlString(string s) => s.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal);

    // /display/<space key>/<title>; blog posts (/display/KEY/2024/01/31/Title) have more segments and aren't matched.
    [GeneratedRegex(@"/display/(~?[A-Za-z0-9_.%-]+)/([^/?#]+)/?(?:[?#]|$)")]
    private static partial Regex DisplayUrl();

    // The space itself: /display/KEY, /spaces/KEY, /spaces/KEY/overview (Cloud), with an optional trailing slash or query.
    [GeneratedRegex(@"/(?:display|spaces)/(~?[A-Za-z0-9_.%-]+)(?:/overview)?/?(?:[?#]|$)")]
    private static partial Regex SpaceLink();

    // Any page link under a space: /spaces/KEY/pages/…
    [GeneratedRegex(@"/spaces/(~?[A-Za-z0-9_.%-]+)/")]
    private static partial Regex SpacePath();
}
