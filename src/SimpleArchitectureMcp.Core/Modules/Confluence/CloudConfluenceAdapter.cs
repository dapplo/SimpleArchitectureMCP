using System.Collections.Concurrent;
using System.Net;

namespace SimpleArchitectureMcp.Server.Modules.Confluence;

/// <summary>Confluence Cloud: REST API v2 for pages, v1 for CQL search. Paths are relative to the site root.</summary>
public sealed class CloudConfluenceAdapter(IHttpClientFactory httpClientFactory, ConfluenceOptions options)
    : ConfluenceAdapterBase(httpClientFactory, options.GetApiBaseAddress(ConfluenceDeploymentType.Cloud),
        options.CreateAuthorization(ConfluenceDeploymentType.Cloud))
{
    private const string V2 = "wiki/api/v2/";
    private readonly ConcurrentDictionary<string, string> _spaceIds = new(StringComparer.OrdinalIgnoreCase);
    private readonly Uri _wikiBase = new(options.GetApiBaseAddress(ConfluenceDeploymentType.Cloud), "wiki/");

    public override ConfluenceDeploymentType DeploymentType => ConfluenceDeploymentType.Cloud;

    protected override string RestApiPrefix => "wiki/rest/api/";

    public override async Task<ConfluencePage> GetPageAsync(string pageId, bool includeBody, CancellationToken ct)
    {
        var page = await GetAsync($"{V2}pages/{pageId}{(includeBody ? "?body-format=storage" : string.Empty)}",
            ConfluenceJsonContext.Default.V2Page, ct).ConfigureAwait(false);
        return new ConfluencePage(page.Id ?? pageId, page.Title ?? string.Empty, page.Version?.Number ?? 0, page.Body?.Storage?.Value);
    }

    public override Task<IReadOnlyList<ConfluencePageRef>> GetChildrenAsync(string pageId, int limit, CancellationToken ct) =>
        PagesAsync($"{V2}pages/{pageId}/children", string.Empty, limit, ct);

    public override async Task<ConfluencePageRef> CreatePageAsync(string spaceKey, string? parentId, string title, string storageBody, CancellationToken ct)
    {
        var request = new V2CreatePageRequest
        {
            SpaceId = await ResolveSpaceIdAsync(spaceKey, ct).ConfigureAwait(false),
            Title = title,
            ParentId = parentId,
            Body = new StorageValue { Value = storageBody },
        };
        var page = await SendAsync(HttpMethod.Post, $"{V2}pages", request,
            ConfluenceJsonContext.Default.V2CreatePageRequest, ConfluenceJsonContext.Default.V2Page, ct).ConfigureAwait(false);
        return new ConfluencePageRef(page.Id ?? string.Empty, page.Title ?? title, WebUrl(page.Links, _wikiBase));
    }

    public override async Task UpdatePageAsync(string pageId, string title, string storageBody, int newVersion, string? versionMessage, CancellationToken ct)
    {
        var request = new V2UpdatePageRequest
        {
            Id = pageId,
            Title = title,
            Body = new StorageValue { Value = storageBody },
            Version = new VersionInfo { Number = newVersion, Message = versionMessage },
        };
        await SendAsync(HttpMethod.Put, $"{V2}pages/{pageId}", request,
            ConfluenceJsonContext.Default.V2UpdatePageRequest, ConfluenceJsonContext.Default.V2Page, ct).ConfigureAwait(false);
    }

    public override async Task<ConfluenceSpaceRoots> GetSpaceRootsAsync(string spaceKey, int limit, CancellationToken ct)
    {
        var spaces = await GetAsync($"{V2}spaces?keys={Uri.EscapeDataString(spaceKey)}&limit=1",
            ConfluenceJsonContext.Default.V2SpaceList, ct).ConfigureAwait(false);
        var space = spaces.Results.FirstOrDefault(s => s.Id is not null)
            ?? throw new ConfluenceApiException(HttpStatusCode.NotFound, $"Space '{spaceKey}' not found.");
        _spaceIds[spaceKey] = space.Id!;
        var roots = await PagesAsync($"{V2}spaces/{space.Id}/pages", "depth=root&status=current&", limit, ct).ConfigureAwait(false);
        return new ConfluenceSpaceRoots(space.Key ?? spaceKey, space.Name ?? spaceKey, space.HomepageId, roots);
    }

    /// <summary>Up to <paramref name="limit"/> pages of a v2 list, following its cursor (at most <see cref="V2PageSize"/> per request).</summary>
    /// <param name="filter">Query parameters before <c>limit</c>, each followed by '&amp;'.</param>
    private async Task<IReadOnlyList<ConfluencePageRef>> PagesAsync(string path, string filter, int limit, CancellationToken ct)
    {
        var pages = new List<ConfluencePageRef>();
        string? cursor = null;
        do
        {
            var size = Math.Min(limit - pages.Count, V2PageSize);
            var list = await GetAsync($"{path}?{filter}limit={size}{(cursor is null ? "" : "&cursor=" + Uri.EscapeDataString(cursor))}",
                ConfluenceJsonContext.Default.V2PageList, ct).ConfigureAwait(false);
            pages.AddRange(list.Results.Where(r => r.Id is not null).Select(r => new ConfluencePageRef(r.Id!, r.Title ?? string.Empty)));
            cursor = list.Results.Count > 0 ? QueryValue(list.Links?.Next, "cursor") : null;
        }
        while (cursor is not null && pages.Count < limit);

        return pages;
    }

    private const int V2PageSize = 250;

    /// <summary>v2 needs the numeric space id; resolve (and cache) it from the key.</summary>
    private async Task<string> ResolveSpaceIdAsync(string spaceKey, CancellationToken ct)
    {
        if (_spaceIds.TryGetValue(spaceKey, out var cached))
        {
            return cached;
        }

        var spaces = await GetAsync($"{V2}spaces?keys={Uri.EscapeDataString(spaceKey)}&limit=1",
            ConfluenceJsonContext.Default.V2SpaceList, ct).ConfigureAwait(false);
        var id = spaces.Results.FirstOrDefault()?.Id
            ?? throw new ConfluenceApiException(HttpStatusCode.NotFound, $"Space '{spaceKey}' not found.");
        _spaceIds[spaceKey] = id;
        return id;
    }
}
