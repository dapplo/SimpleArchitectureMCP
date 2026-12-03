using System.Net;

namespace SimpleArchitectureMcp.Server.Modules.Confluence;

/// <summary>Deployment-specific REST calls. Business rules (versioning, conversion, output shaping) live in <see cref="ConfluenceService"/>.</summary>
public interface IConfluenceApiAdapter
{
    ConfluenceDeploymentType DeploymentType { get; }

    Task<IReadOnlyList<ConfluenceSearchHit>> SearchAsync(string cql, int limit, CancellationToken ct);

    Task<ConfluencePage> GetPageAsync(string pageId, bool includeBody, CancellationToken ct);

    Task<IReadOnlyList<ConfluencePageRef>> GetChildrenAsync(string pageId, int limit, CancellationToken ct);

    Task<ConfluencePageRef> CreatePageAsync(string spaceKey, string? parentId, string title, string storageBody, CancellationToken ct);

    Task UpdatePageAsync(string pageId, string title, string storageBody, int newVersion, string? versionMessage, CancellationToken ct);

    /// <summary>A space's home page and its top-level pages (pages without a parent), at most <paramref name="limit"/>.</summary>
    Task<ConfluenceSpaceRoots> GetSpaceRootsAsync(string spaceKey, int limit, CancellationToken ct) =>
        throw new NotSupportedException("Spaces are not supported by this adapter.");

    /// <summary>Renders storage-format markup to view HTML (used to detect which macros/apps exist).</summary>
    Task<string> RenderStorageAsync(string storage, CancellationToken ct);

    /// <summary>Creates the page attachment, or adds a new version when one with that file name exists.</summary>
    Task<ConfluenceAttachment> PutAttachmentAsync(string pageId, string fileName, string contentType, Stream content, CancellationToken ct);

    /// <summary>The page's attachments (latest versions), with their download paths.</summary>
    Task<IReadOnlyList<ConfluenceAttachmentFile>> GetAttachmentsAsync(string pageId, CancellationToken ct);

    /// <summary>Downloads an attachment listed by <see cref="GetAttachmentsAsync"/>; at most <paramref name="maxBytes"/>.</summary>
    Task<byte[]> DownloadAttachmentAsync(ConfluenceAttachmentFile attachment, long maxBytes, CancellationToken ct);
}

public sealed record ConfluenceSearchHit(string Id, string Title, string? SpaceKey, string? LastUpdated, string? Excerpt);

public sealed record ConfluencePage(string Id, string Title, int Version, string? StorageBody);

public sealed record ConfluenceAttachment(string Id, string Title, int Version);

/// <param name="DownloadPath">Server-relative download link (<c>/download/attachments/…</c>) from the attachment listing.</param>
public sealed record ConfluenceAttachmentFile(string Title, string? MediaType, long? FileSize, string DownloadPath);

/// <param name="HomepageId">The space's home page, or null when it has none.</param>
/// <param name="RootPages">Pages without a parent; the home page is usually one of them.</param>
public sealed record ConfluenceSpaceRoots(string Key, string Name, string? HomepageId, IReadOnlyList<ConfluencePageRef> RootPages);

public sealed record ConfluencePageRef(string Id, string Title, string? WebUrl = null);

public sealed class ConfluenceApiException(HttpStatusCode status, string message) : Exception(message), Core.Tools.IToolError
{
    public HttpStatusCode Status { get; } = status;
}
