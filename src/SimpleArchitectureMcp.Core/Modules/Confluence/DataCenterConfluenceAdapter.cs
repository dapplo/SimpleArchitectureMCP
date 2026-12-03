namespace SimpleArchitectureMcp.Server.Modules.Confluence;

/// <summary>Confluence Data Center / Server: REST API v1 under the configured base URL (context path respected).</summary>
public sealed class DataCenterConfluenceAdapter(IHttpClientFactory httpClientFactory, ConfluenceOptions options)
    : ConfluenceAdapterBase(httpClientFactory, options.GetApiBaseAddress(ConfluenceDeploymentType.DataCenter),
        options.CreateAuthorization(ConfluenceDeploymentType.DataCenter))
{
    private const string Content = "rest/api/content";

    public override ConfluenceDeploymentType DeploymentType => ConfluenceDeploymentType.DataCenter;

    protected override string RestApiPrefix => "rest/api/";

    public override async Task<ConfluencePage> GetPageAsync(string pageId, bool includeBody, CancellationToken ct)
    {
        var content = await GetAsync($"{Content}/{pageId}?expand=version{(includeBody ? ",body.storage" : string.Empty)}",
            ConfluenceJsonContext.Default.V1Content, ct).ConfigureAwait(false);
        return new ConfluencePage(content.Id ?? pageId, content.Title ?? string.Empty, content.Version?.Number ?? 0, content.Body?.Storage?.Value);
    }

    public override Task<IReadOnlyList<ConfluencePageRef>> GetChildrenAsync(string pageId, int limit, CancellationToken ct) =>
        PagesAsync($"{Content}/{pageId}/child/page?", limit, ct);

    public override async Task<ConfluenceSpaceRoots> GetSpaceRootsAsync(string spaceKey, int limit, CancellationToken ct)
    {
        var key = Uri.EscapeDataString(spaceKey);
        var space = await GetAsync($"rest/api/space/{key}?expand=homepage", ConfluenceJsonContext.Default.V1Space, ct).ConfigureAwait(false);
        var roots = await PagesAsync($"rest/api/space/{key}/content/page?depth=root&", limit, ct).ConfigureAwait(false);
        return new ConfluenceSpaceRoots(space.Key ?? spaceKey, space.Name ?? spaceKey, space.Homepage?.Id, roots);
    }

    /// <summary>
    /// Up to <paramref name="limit"/> pages of a v1 list, page by page while the response links a next one. The
    /// server may return fewer than asked per request (its own cap), so <c>start</c> advances by what came back.
    /// </summary>
    /// <param name="pathAndFilter">Path, '?' and any query parameters before <c>limit</c>, each followed by '&amp;'.</param>
    private async Task<IReadOnlyList<ConfluencePageRef>> PagesAsync(string pathAndFilter, int limit, CancellationToken ct)
    {
        var pages = new List<ConfluencePageRef>();
        var start = 0;
        while (pages.Count < limit)
        {
            var size = Math.Min(limit - pages.Count, V1PageSize);
            var list = await GetAsync($"{pathAndFilter}limit={size}{(start == 0 ? "" : $"&start={start}")}",
                ConfluenceJsonContext.Default.V1ContentList, ct).ConfigureAwait(false);
            pages.AddRange(list.Results.Where(r => r.Id is not null).Select(r => new ConfluencePageRef(r.Id!, r.Title ?? string.Empty)));
            start += list.Results.Count;
            if (list.Results.Count == 0 || string.IsNullOrEmpty(list.Links?.Next))
            {
                break;
            }
        }

        return pages;
    }

    private const int V1PageSize = 100;

    public override async Task<ConfluencePageRef> CreatePageAsync(string spaceKey, string? parentId, string title, string storageBody, CancellationToken ct)
    {
        var request = new V1CreateRequest
        {
            Title = title,
            Space = new V1Space { Key = spaceKey },
            Ancestors = string.IsNullOrEmpty(parentId) ? null : [new V1Ancestor { Id = parentId }],
            Body = new V1WriteBody { Storage = new StorageValue { Value = storageBody } },
        };
        var content = await SendAsync(HttpMethod.Post, Content, request,
            ConfluenceJsonContext.Default.V1CreateRequest, ConfluenceJsonContext.Default.V1Content, ct).ConfigureAwait(false);
        return new ConfluencePageRef(content.Id ?? string.Empty, content.Title ?? title, WebUrl(content.Links, BaseAddress));
    }

    public override async Task UpdatePageAsync(string pageId, string title, string storageBody, int newVersion, string? versionMessage, CancellationToken ct)
    {
        var request = new V1UpdateRequest
        {
            Id = pageId,
            Title = title,
            Version = new VersionInfo { Number = newVersion, Message = versionMessage },
            Body = new V1WriteBody { Storage = new StorageValue { Value = storageBody } },
        };
        await SendAsync(HttpMethod.Put, $"{Content}/{pageId}", request,
            ConfluenceJsonContext.Default.V1UpdateRequest, ConfluenceJsonContext.Default.V1Content, ct).ConfigureAwait(false);
    }
}
