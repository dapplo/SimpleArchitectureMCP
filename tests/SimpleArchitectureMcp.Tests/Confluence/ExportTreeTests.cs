using System.Net;
using SimpleArchitectureMcp.Server.Core.Security;
using SimpleArchitectureMcp.Server.Modules.Confluence;

namespace SimpleArchitectureMcp.Tests.Confluence;

public class ExportTreeTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>A page tree: id -> (title, children); every page has an attachment named after its id.</summary>
    private sealed class TreeAdapter : IConfluenceApiAdapter
    {
        public Dictionary<string, (string Title, string[] Children)> Pages { get; } = new()
        {
            ["1"] = ("Root", ["2", "3", "4"]),
            ["2"] = ("Child: A/B", ["5"]),
            ["3"] = ("attachments", []),       // would clash with the root's attachments folder
            ["4"] = ("child: a/b", []),        // same file name as page 2, apart from case
            ["5"] = ("Grandchild", ["6"]),
            ["6"] = ("Great-grandchild", []),
        };

        public HashSet<string> Unreadable { get; } = [];

        /// <summary>Pages whose attachment list fails like a dropped connection after the retries.</summary>
        public HashSet<string> CutOff { get; } = [];
        public List<string> BodyFetches { get; } = [];

        public ConfluenceDeploymentType DeploymentType => ConfluenceDeploymentType.Cloud;

        public Task<ConfluencePage> GetPageAsync(string pageId, bool includeBody, CancellationToken ct)
        {
            if (Unreadable.Contains(pageId))
            {
                throw new ConfluenceApiException(HttpStatusCode.Forbidden, "no");
            }

            if (includeBody)
            {
                BodyFetches.Add(pageId);
            }

            var body = $"<p>Page {pageId}</p><ac:image><ri:attachment ri:filename=\"img{pageId}.png\" /></ac:image>";
            return Task.FromResult(new ConfluencePage(pageId, Pages[pageId].Title, 1, includeBody ? body : null));
        }

        public Task<IReadOnlyList<ConfluencePageRef>> GetChildrenAsync(string pageId, int limit, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<ConfluencePageRef>>(Pages[pageId].Children.Take(limit).Select(c => new ConfluencePageRef(c, Pages[c].Title)).ToList());

        public Task<IReadOnlyList<ConfluenceAttachmentFile>> GetAttachmentsAsync(string pageId, CancellationToken ct) =>
            CutOff.Contains(pageId) ? throw new HttpIOException(HttpRequestError.ResponseEnded, "net_http_invalid_response_premature_eof (ResponseEnded)") :
            Task.FromResult<IReadOnlyList<ConfluenceAttachmentFile>>([new($"img{pageId}.png", "image/png", 3, $"/download/attachments/{pageId}/img{pageId}.png")]);

        public Task<byte[]> DownloadAttachmentAsync(ConfluenceAttachmentFile attachment, long maxBytes, CancellationToken ct) =>
            Task.FromResult(new byte[] { 1, 2, 3 });

        /// <summary>Top-level pages of the space "DOC"; page 1 is its home page.</summary>
        public List<string> SpaceRoots { get; } = ["1"];

        public Task<ConfluenceSpaceRoots> GetSpaceRootsAsync(string spaceKey, int limit, CancellationToken ct) =>
            spaceKey == "DOC"
                ? Task.FromResult(new ConfluenceSpaceRoots("DOC", "Documentation", "1", SpaceRoots.Select(id => new ConfluencePageRef(id, Pages[id].Title)).ToList()))
                : throw new ConfluenceApiException(HttpStatusCode.NotFound, $"Space '{spaceKey}' not found.");

        public Task<IReadOnlyList<ConfluenceSearchHit>> SearchAsync(string cql, int limit, CancellationToken ct) => throw new NotSupportedException();
        public Task<ConfluencePageRef> CreatePageAsync(string spaceKey, string? parentId, string title, string storageBody, CancellationToken ct) => throw new NotSupportedException();
        public Task UpdatePageAsync(string pageId, string title, string storageBody, int newVersion, string? versionMessage, CancellationToken ct) => throw new NotSupportedException();
        public Task<string> RenderStorageAsync(string storage, CancellationToken ct) => throw new NotSupportedException();
        public Task<ConfluenceAttachment> PutAttachmentAsync(string pageId, string fileName, string contentType, Stream content, CancellationToken ct) => throw new NotSupportedException();
    }

    /// <summary>
    /// A folder outside the program's folders as the guard sees them. Not the temp folder: on Windows that lives under
    /// AppData, which the guard refuses. The test runner's folder is declared "not ours" for the current test.
    /// </summary>
    private static string NewTarget()
    {
        LocalTargetFolder.UseOwnFolders([Path.Combine(AppContext.BaseDirectory, "not-the-target")]);
        return Path.Combine(AppContext.BaseDirectory, "tree-tests", Guid.NewGuid().ToString("N"));
    }

    private static string[] Listing(string dir) =>
        Directory.GetFileSystemEntries(dir, "*", SearchOption.AllDirectories)
            .Select(p => Path.GetRelativePath(dir, p).Replace('\\', '/'))
            .Order(StringComparer.Ordinal)
            .ToArray();

    [Fact]
    public async Task Writes_the_unpacked_layout_with_a_folder_per_child()
    {
        var dir = NewTarget();
        var result = await new ConfluenceService(new TreeAdapter()).ExportTreeAsync("1", dir, 2, 50, attachments: true, intoExisting: false, Ct);

        Assert.Equal($"Exported 5 pages (depth 2) to {Path.GetFullPath(dir)}, 5 attachments.", result);
        Assert.Equal(
        [
            "Child_ A_B", "Child_ A_B/Child_ A_B.md", "Child_ A_B/Grandchild", "Child_ A_B/Grandchild/Grandchild.md",
            "Child_ A_B/Grandchild/attachments", "Child_ A_B/Grandchild/attachments/img5.png",
            "Child_ A_B/attachments", "Child_ A_B/attachments/img2.png",
            "Root.md",
            "attachments", "attachments-2", "attachments-2/attachments-2.md", "attachments-2/attachments/img3.png", "attachments/img1.png",
            "child_ a_b-2", "child_ a_b-2/attachments", "child_ a_b-2/attachments/img4.png", "child_ a_b-2/child_ a_b-2.md",
        ], Listing(dir).Where(p => p != "attachments-2/attachments").ToArray());
        Assert.Contains("attachments/img5.png)", await File.ReadAllTextAsync(Path.Combine(dir, "Child_ A_B", "Grandchild", "Grandchild.md"), Ct));
        Directory.Delete(dir, recursive: true);
    }

    [Fact]
    public async Task Depth_zero_is_the_page_alone_and_attachments_can_be_left_out()
    {
        var dir = NewTarget();
        var api = new TreeAdapter();
        var result = await new ConfluenceService(api).ExportTreeAsync("1", dir, 0, 50, attachments: false, intoExisting: false, Ct);

        Assert.Equal($"Exported 1 page (depth 0) to {Path.GetFullPath(dir)}.", result);
        Assert.Equal(["Root.md"], Listing(dir));
        Directory.Delete(dir, recursive: true);
    }

    [Fact]
    public async Task Max_pages_keeps_the_upper_levels_and_says_so()
    {
        var dir = NewTarget();
        var api = new TreeAdapter();
        var result = await new ConfluenceService(api).ExportTreeAsync("1", dir, 5, 3, attachments: false, intoExisting: false, Ct);

        Assert.StartsWith($"Exported 3 pages (depth 5) to {Path.GetFullPath(dir)}; limit reached", result);
        Assert.Equal(["1", "2", "3"], api.BodyFetches);
        Directory.Delete(dir, recursive: true);
    }

    [Fact]
    public async Task More_than_a_hundred_children_are_all_exported()
    {
        var dir = NewTarget();
        var api = new TreeAdapter();
        var many = Enumerable.Range(100, 150).Select(i => i.ToString(System.Globalization.CultureInfo.InvariantCulture)).ToArray();
        api.Pages["1"] = ("Root", many);
        foreach (var id in many)
        {
            api.Pages[id] = ($"Page {id}", []);
        }

        var result = await new ConfluenceService(api).ExportTreeAsync("1", dir, 1, 500, attachments: false, intoExisting: false, Ct);

        Assert.Equal($"Exported 151 pages (depth 1) to {Path.GetFullPath(dir)}.", result);
        Directory.Delete(dir, recursive: true);
    }

    [Fact]
    public async Task An_unreadable_child_is_skipped()
    {
        var dir = NewTarget();
        var api = new TreeAdapter();
        api.Unreadable.Add("3");
        var result = await new ConfluenceService(api).ExportTreeAsync("1", dir, 1, 50, attachments: false, intoExisting: false, Ct);

        Assert.EndsWith(", 1 page not readable (run again with --resume / resume=true to retry only those).", result);
        Directory.Delete(dir, recursive: true);
    }

    [Fact]
    public async Task A_non_empty_folder_is_refused_unless_allowed_and_nothing_is_replaced()
    {
        var dir = Directory.CreateDirectory(NewTarget()).FullName;
        var notes = Path.Combine(dir, "notes.md");
        File.WriteAllText(notes, "mine");
        var svc = new ConfluenceService(new TreeAdapter());

        var ex = await Assert.ThrowsAsync<ArgumentException>(() => svc.ExportTreeAsync("1", dir, 1, 50, true, intoExisting: false, Ct));
        Assert.Contains("into_existing, resume or overwrite", ex.Message);

        await svc.ExportTreeAsync("1", dir, 1, 50, true, intoExisting: true, Ct);
        Assert.Equal("mine", File.ReadAllText(notes));
        Assert.True(File.Exists(Path.Combine(dir, "Root.md")));

        // A second run would replace the first: refused before anything is written.
        File.WriteAllText(Path.Combine(dir, "Root.md"), "edited");
        ex = await Assert.ThrowsAsync<ArgumentException>(() => svc.ExportTreeAsync("1", dir, 1, 50, true, intoExisting: true, Ct));
        Assert.Contains("nothing was written", ex.Message);
        Assert.Equal("edited", File.ReadAllText(Path.Combine(dir, "Root.md")));
        Directory.Delete(dir, recursive: true);
    }

    [Fact]
    public async Task Overwrite_replaces_the_exports_own_files_and_keeps_the_rest()
    {
        var dir = Directory.CreateDirectory(NewTarget()).FullName;
        var notes = Path.Combine(dir, "notes.md");
        File.WriteAllText(notes, "mine");
        var svc = new ConfluenceService(new TreeAdapter());
        await svc.ExportTreeAsync("1", dir, 1, 50, true, false, overwrite: true, Ct);
        File.WriteAllText(Path.Combine(dir, "Root.md"), "edited");

        await svc.ExportTreeAsync("1", dir, 1, 50, true, false, overwrite: true, Ct);

        Assert.StartsWith("---\nid: 1", File.ReadAllText(Path.Combine(dir, "Root.md")));
        Assert.Equal("mine", File.ReadAllText(notes));
        Directory.Delete(dir, recursive: true);
    }

    [Fact]
    public async Task Overwrite_never_writes_through_a_link_to_outside_the_target()
    {
        var dir = Directory.CreateDirectory(NewTarget()).FullName;
        var outside = Directory.CreateDirectory(Path.Combine(AppContext.BaseDirectory, "tree-tests", "outside-" + Guid.NewGuid().ToString("N"))).FullName;
        var victim = Path.Combine(outside, "victim.md");
        File.WriteAllText(victim, "keep");
        try
        {
            File.CreateSymbolicLink(Path.Combine(dir, "Root.md"), victim);
            Directory.CreateSymbolicLink(Path.Combine(dir, "Child_ A_B"), outside);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return; // Windows without the symlink privilege
        }

        var svc = new ConfluenceService(new TreeAdapter());
        await Assert.ThrowsAsync<ArgumentException>(() => svc.ExportTreeAsync("1", dir, 0, 50, true, false, overwrite: true, Ct));
        await Assert.ThrowsAsync<ArgumentException>(() => svc.ExportTreeAsync("1", dir, 1, 50, false, false, overwrite: true, Ct));
        Assert.Equal("keep", File.ReadAllText(victim));
        Assert.Equal(["victim.md"], Directory.GetFiles(outside).Select(Path.GetFileName).ToArray());

        var target = LocalTargetFolder.Validate(dir, allowExisting: true);
        Assert.Throws<ArgumentException>(() => LocalTargetFolder.Create(target, Path.Combine(dir, "..", "escape.md"), overwrite: true));
        Directory.Delete(dir, recursive: true);
        Directory.Delete(outside, recursive: true);
    }

    [Fact]
    public void Overwrite_does_not_replace_a_folder()
    {
        var dir = Directory.CreateDirectory(NewTarget()).FullName;
        Directory.CreateDirectory(Path.Combine(dir, "Root.md", "inner"));
        var target = LocalTargetFolder.Validate(dir, allowExisting: true);

        Assert.Throws<ArgumentException>(() => LocalTargetFolder.Create(target, Path.Combine(dir, "Root.md"), overwrite: true));
        Assert.True(Directory.Exists(Path.Combine(dir, "Root.md", "inner")));
        Directory.Delete(dir, recursive: true);
    }

    [Theory]
    [InlineData(-1, 50)]
    [InlineData(6, 50)]
    [InlineData(1, 0)]
    [InlineData(1, 501)]
    public async Task Depth_and_page_count_are_capped(int depth, int maxPages)
    {
        var dir = NewTarget();
        await Assert.ThrowsAsync<ArgumentException>(() => new ConfluenceService(new TreeAdapter()).ExportTreeAsync("1", dir, depth, maxPages, true, false, Ct));
        Assert.False(Directory.Exists(dir));
    }

    [Fact]
    public async Task Hidden_program_and_system_folders_are_refused()
    {
        var svc = new ConfluenceService(new TreeAdapter());
        var dir = NewTarget();
        await Assert.ThrowsAsync<ArgumentException>(() => svc.ExportTreeAsync("1", Path.Combine(dir, ".git", "x"), 1, 50, true, true, Ct));
        await Assert.ThrowsAsync<ArgumentException>(() => svc.ExportTreeAsync("1", Path.GetPathRoot(Path.GetFullPath(dir)), 1, 50, true, true, Ct));
        await Assert.ThrowsAsync<ArgumentException>(() => svc.ExportTreeAsync("1", Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), 1, 50, true, true, Ct));
        await Assert.ThrowsAsync<ArgumentException>(() => svc.ExportTreeAsync("1", OperatingSystem.IsWindows()
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "export")
            : "/etc/export", 1, 50, true, true, Ct));

        LocalTargetFolder.UseOwnFolders(null); // the real program folder: the test runner's
        await Assert.ThrowsAsync<ArgumentException>(() => svc.ExportTreeAsync("1", Path.Combine(AppContext.BaseDirectory, "export"), 1, 50, true, true, Ct));
        Assert.False(Directory.Exists(Path.Combine(AppContext.BaseDirectory, "export")));
    }

    [Fact]
    public async Task A_link_inside_an_existing_target_cannot_lead_outside()
    {
        var dir = Directory.CreateDirectory(NewTarget()).FullName;
        var outside = Directory.CreateDirectory(Path.Combine(AppContext.BaseDirectory, "tree-tests", "outside-" + Guid.NewGuid().ToString("N"))).FullName;
        try
        {
            Directory.CreateSymbolicLink(Path.Combine(dir, "Child_ A_B"), outside);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return; // Windows without the symlink privilege
        }

        var target = LocalTargetFolder.Validate(dir, allowExisting: true);
        Assert.Throws<ArgumentException>(() => LocalTargetFolder.CreateNew(target, Path.Combine(dir, "Child_ A_B", "x.md")));
        Assert.Throws<ArgumentException>(() => LocalTargetFolder.CreateNew(target, Path.Combine(dir, "..", "escape.md")));
        Assert.Empty(Directory.GetFileSystemEntries(outside));

        // The whole export refuses too: the child's folder already exists (as a link).
        var ex = await Assert.ThrowsAsync<ArgumentException>(() => new ConfluenceService(new TreeAdapter()).ExportTreeAsync("1", dir, 1, 50, true, true, Ct));
        Assert.Contains("nothing was written", ex.Message);
        Directory.Delete(dir, recursive: true);
        Directory.Delete(outside, recursive: true);
    }

    [Theory]
    [InlineData("CON", ".md", "_CON.md")]
    [InlineData("nul.txt", "", "_nul.txt")]
    [InlineData("..", ".md", "page.md")]
    [InlineData("Plan. ", ".md", "Plan.md")]
    [InlineData("../../etc/passwd", "", "_.._etc_passwd")]
    public void Titles_become_safe_file_names(string title, string extension, string expected) =>
        Assert.Equal(expected, LocalSavePath.FileName(title, extension));

    [Fact]
    public async Task A_space_with_one_top_level_page_is_exported_like_its_tree()
    {
        var dir = NewTarget();
        var api = new TreeAdapter();

        var result = await new ConfluenceService(api).ExportAsync(pageId: null, "https://wiki.example.com/display/DOC", dir, depth: 1, maxPages: null,
            attachments: false, intoExisting: false, overwrite: false, resume: false, progress: null, Ct);

        Assert.StartsWith("Exported 6 pages of space DOC (Documentation) to ", result, StringComparison.Ordinal);
        Assert.Contains("Root.md", Listing(dir));
        Assert.Contains("Child_ A_B/Grandchild/Great-grandchild/Great-grandchild.md", Listing(dir));   // no depth limit
    }

    [Fact]
    public async Task Several_top_level_pages_get_a_folder_each_home_page_first()
    {
        var dir = NewTarget();
        var api = new TreeAdapter();
        api.Pages["7"] = ("Orphan", []);
        api.SpaceRoots.Insert(0, "7");
        var progress = new List<Server.Core.Tools.WorkProgress>();

        var result = await new ConfluenceService(api).ExportSpaceAsync("DOC", dir, 1000, attachments: false, intoExisting: false, overwrite: false, resume: false,
            new SyncProgress(progress.Add), Ct);

        Assert.StartsWith("Exported 7 pages", result, StringComparison.Ordinal);
        var listing = Listing(dir);
        Assert.Contains("Root/Root.md", listing);
        Assert.Contains("Orphan/Orphan.md", listing);
        Assert.Equal("1", api.BodyFetches[0]);   // the home page first
        var written = progress.Where(p => p.Done > 0).ToList();
        Assert.Equal(Enumerable.Range(1, 7), written.Select(p => p.Done));
        Assert.All(written, p => Assert.Equal(7, p.Total));
    }

    [Theory]
    [InlineData("https://wiki.example.com/display/DOC")]
    [InlineData("https://acme.atlassian.net/wiki/spaces/DOC/overview")]
    [InlineData("https://wiki.example.com/spaces/viewspace.action?key=DOC")]
    public async Task A_space_link_means_its_home_page(string link)
    {
        var dir = NewTarget();
        var api = new TreeAdapter();

        await new ConfluenceService(api).ExportTreeAsync(link, dir, depth: 0, maxPages: 1, attachments: false, intoExisting: false, Ct);

        Assert.Equal(["1"], api.BodyFetches);
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData("1", "DOC")]
    public async Task Export_needs_either_a_page_or_a_space(string? pageId, string? space)
    {
        var ex = await Assert.ThrowsAsync<ArgumentException>(() => new ConfluenceService(new TreeAdapter())
            .ExportAsync(pageId, space, NewTarget(), 1, null, false, false, false, false, null, Ct));
        Assert.Contains("either page_id", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_unknown_space_is_an_error_before_anything_is_written()
    {
        var dir = NewTarget();

        await Assert.ThrowsAsync<ConfluenceApiException>(() => new ConfluenceService(new TreeAdapter()).ExportSpaceAsync("NOPE", dir, 10, false, false, false, false, null, Ct));
        Assert.False(Directory.Exists(dir) && Directory.EnumerateFileSystemEntries(dir).Any());
    }

    /// <summary>Reports synchronously (Progress&lt;T&gt; posts to the thread pool).</summary>
    private sealed class SyncProgress(Action<Server.Core.Tools.WorkProgress> report) : IProgress<Server.Core.Tools.WorkProgress>
    {
        public void Report(Server.Core.Tools.WorkProgress value) => report(value);
    }

    [Fact]
    public async Task A_stopped_export_says_how_far_it_got_and_resume_continues_it()
    {
        var dir = NewTarget();
        var api = new TreeAdapter();
        api.CutOff.Add("5");   // the connection drops at the grandchild; the root and the children are saved by then

        var stopped = await Assert.ThrowsAnyAsync<Exception>(() =>
            new ConfluenceService(api).ExportTreeAsync("1", dir, 5, 50, attachments: true, intoExisting: false, Ct));
        Assert.Contains("closed before the answer was complete", Server.Core.Tools.ErrorText.Describe(stopped, "Confluence", Ct), StringComparison.Ordinal);
        Assert.Contains("--resume", stopped.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("Grandchild/Grandchild.md", Listing(dir));

        // A half-written attachment of the page that was cut off is written again.
        Directory.CreateDirectory(Path.Combine(dir, "Child_ A_B", "Grandchild", "attachments"));
        await File.WriteAllBytesAsync(Path.Combine(dir, "Child_ A_B", "Grandchild", "attachments", "img5.png"), [9], Ct);

        api.CutOff.Clear();
        api.BodyFetches.Clear();
        var result = await new ConfluenceService(api).ExportAsync("1", null, dir, 5, 50, attachments: true, intoExisting: false, overwrite: false,
            resume: true, progress: null, Ct);

        Assert.Equal(["5", "6"], api.BodyFetches);   // the saved pages are not fetched again
        Assert.StartsWith("Exported 2 pages", result, StringComparison.Ordinal);
        Assert.Contains("4 already saved (skipped)", result, StringComparison.Ordinal);
        Assert.Contains("Child_ A_B/Grandchild/Great-grandchild/Great-grandchild.md", Listing(dir));
        Assert.Equal([1, 2, 3], await File.ReadAllBytesAsync(Path.Combine(dir, "Child_ A_B", "Grandchild", "attachments", "img5.png"), Ct));
    }

    [Fact]
    public async Task A_folder_from_an_earlier_export_suggests_resume()
    {
        var dir = NewTarget();
        await new ConfluenceService(new TreeAdapter()).ExportTreeAsync("1", dir, 0, 50, attachments: false, intoExisting: false, Ct);

        var ex = await Assert.ThrowsAsync<ArgumentException>(() =>
            new ConfluenceService(new TreeAdapter()).ExportTreeAsync("1", dir, 0, 50, attachments: false, intoExisting: true, Ct));
        Assert.Contains("resume=true", ex.Message, StringComparison.Ordinal);
    }
}
