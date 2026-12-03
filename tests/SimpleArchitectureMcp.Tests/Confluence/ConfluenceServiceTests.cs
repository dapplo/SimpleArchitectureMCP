using System.Net;
using SimpleArchitectureMcp.Server.Modules.Confluence;

namespace SimpleArchitectureMcp.Tests.Confluence;

public class ConfluenceServiceTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    internal sealed class FakeAdapter : IConfluenceApiAdapter
    {
        public ConfluencePage Page { get; set; } = new("7", "Existing title", 4,
            "<p>keep</p><ac:structured-macro ac:name=\"jira\"><ac:parameter ac:name=\"key\">X-1</ac:parameter></ac:structured-macro>");

        public List<(string Id, string Title, string Body, int Version, string? Message)> Updates { get; } = [];
        public int ConflictsToThrow { get; set; }
        public List<bool> BodyRequests { get; } = [];

        public ConfluenceDeploymentType DeploymentType => ConfluenceDeploymentType.DataCenter;

        public List<string> Queries { get; } = [];
        public IReadOnlyList<ConfluenceSearchHit>? Hits { get; set; }
        public List<string> PageIds { get; } = [];

        public Task<IReadOnlyList<ConfluenceSearchHit>> SearchAsync(string cql, int limit, CancellationToken ct)
        {
            Queries.Add(cql);
            return Task.FromResult(Hits ?? [new("1", "A", "OPS", "2026-01-01", "ex"), new("2", "B", null, null, null)]);
        }

        public Task<ConfluencePage> GetPageAsync(string pageId, bool includeBody, CancellationToken ct)
        {
            PageIds.Add(pageId);
            BodyRequests.Add(includeBody);
            return Task.FromResult(Page with { StorageBody = includeBody ? Page.StorageBody : null });
        }

        public Task<IReadOnlyList<ConfluencePageRef>> GetChildrenAsync(string pageId, int limit, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<ConfluencePageRef>>([new("8", "Child")]);

        public Task<ConfluencePageRef> CreatePageAsync(string spaceKey, string? parentId, string title, string storageBody, CancellationToken ct) =>
            Task.FromResult(new ConfluencePageRef("9", title, "https://w/9"));

        public List<(string Name, string ContentType, int Length)> Attachments { get; } = [];

        public Func<string, string> Render { get; set; } = storage => storage;

        public Task<string> RenderStorageAsync(string storage, CancellationToken ct) => Task.FromResult(Render(storage));

        public Task<ConfluenceAttachment> PutAttachmentAsync(string pageId, string fileName, string contentType, Stream content, CancellationToken ct)
        {
            using var copy = new MemoryStream();
            content.CopyTo(copy);
            Attachments.Add((fileName, contentType, (int)copy.Length));
            return Task.FromResult(new ConfluenceAttachment("att" + Attachments.Count, fileName, Attachments.Count(a => a.Name == fileName) + 2));
        }

        public Dictionary<string, byte[]> Files { get; } = [];
        public int AttachmentListings { get; private set; }

        public Task<IReadOnlyList<ConfluenceAttachmentFile>> GetAttachmentsAsync(string pageId, CancellationToken ct)
        {
            AttachmentListings++;
            return Task.FromResult<IReadOnlyList<ConfluenceAttachmentFile>>(
                Files.Select(f => new ConfluenceAttachmentFile(f.Key, Path.HasExtension(f.Key) ? "image/png" : "application/vnd.jgraph.mxfile", f.Value.Length, "/download/attachments/" + pageId + "/" + f.Key)).ToList());
        }

        public Task<byte[]> DownloadAttachmentAsync(ConfluenceAttachmentFile attachment, long maxBytes, CancellationToken ct) =>
            Files[attachment.Title].Length > maxBytes
                ? throw new ConfluenceApiException(HttpStatusCode.RequestEntityTooLarge, "too large")
                : Task.FromResult(Files[attachment.Title]);

        public Task UpdatePageAsync(string pageId, string title, string storageBody, int newVersion, string? versionMessage, CancellationToken ct)
        {
            if (ConflictsToThrow-- > 0)
            {
                Page = Page with { Version = Page.Version + 1 }; // a concurrent edit happened
                throw new ConfluenceApiException(HttpStatusCode.Conflict, "conflict");
            }

            Updates.Add((pageId, title, storageBody, newVersion, versionMessage));
            return Task.CompletedTask;
        }
    }

    [Fact]
    public async Task Update_increments_version_and_keeps_title()
    {
        var api = new FakeAdapter();
        var result = await new ConfluenceService(api).UpdatePageAsync("7", null, "# New", "markdown", "via mcp", Ct);

        Assert.Equal("Updated 7 to version 5.", result);
        var update = Assert.Single(api.Updates);
        Assert.Equal(("7", "Existing title", "<h1>New</h1>", 5, "via mcp"), update);
        Assert.Equal([false], api.BodyRequests); // metadata only, no body round trip
    }

    [Fact]
    public async Task Update_with_storage_format_passes_xhtml_through()
    {
        var api = new FakeAdapter();
        await new ConfluenceService(api).UpdatePageAsync("7", "Renamed", "<p>raw</p>", "storage", null, Ct);
        Assert.Equal(("7", "Renamed", "<p>raw</p>", 5, null), api.Updates.Single());
    }

    [Fact]
    public async Task Update_retries_once_on_version_conflict()
    {
        var api = new FakeAdapter { ConflictsToThrow = 1 };
        var result = await new ConfluenceService(api).UpdatePageAsync("7", null, "x", null, null, Ct);
        Assert.Equal("Updated 7 to version 6.", result);
    }

    [Fact]
    public async Task Append_preserves_existing_storage_and_macros()
    {
        var api = new FakeAdapter();
        var result = await new ConfluenceService(api).AppendToPageAsync("7", "- added", null, Ct);

        Assert.Equal("Appended to 7; now version 5.", result);
        Assert.Equal(api.Page.StorageBody + "<ul><li>added</li></ul>", api.Updates.Single().Body);
    }

    [Fact]
    public async Task A_display_url_is_looked_up_by_space_and_title()
    {
        var api = new FakeAdapter { Hits = [new("41", "Release notes", "DOC", null, null), new("42", "Release Notes", "DOC", null, null)] };

        await new ConfluenceService(api).GetPageAsync("https://wiki.example.com/display/DOC/Release+Notes", null, Ct);

        Assert.Equal("type = page AND space = \"DOC\" AND title = \"Release Notes\"", Assert.Single(api.Queries));
        Assert.Equal("42", Assert.Single(api.PageIds));   // the exact title wins over a case-insensitive match
    }

    [Fact]
    public async Task Ids_page_urls_and_short_links_need_no_search()
    {
        var api = new FakeAdapter();
        var svc = new ConfluenceService(api);

        await svc.GetPageAsync("7", null, Ct);
        await svc.GetPageAsync("https://acme.atlassian.net/wiki/spaces/DOC/pages/98765/My+Page", null, Ct);
        await svc.GetPageAsync("https://confluence.example.com/x/D4AB", null, Ct);

        Assert.Empty(api.Queries);
        Assert.Equal(["7", "98765", "98319"], api.PageIds);
    }

    [Fact]
    public async Task A_title_link_is_looked_up_by_space_and_title()
    {
        var api = new FakeAdapter { Hits = [new("43", "Release Notes", "DOC", null, null)] };

        await new ConfluenceService(api).GetPageAsync("https://wiki.example.com/pages/viewpage.action?spaceKey=DOC&title=Release+Notes", null, Ct);

        Assert.Equal("type = page AND space = \"DOC\" AND title = \"Release Notes\"", Assert.Single(api.Queries));
        Assert.Equal("43", Assert.Single(api.PageIds));
    }

    [Theory]
    [InlineData("DOC", "DOC")]
    [InlineData("https://wiki.example.com/display/DOC", "DOC")]
    [InlineData("https://wiki.example.com/display/DOC/Some+Page", "DOC")]
    [InlineData("https://acme.atlassian.net/wiki/spaces/DOC/overview", "DOC")]
    [InlineData("https://acme.atlassian.net/wiki/spaces/~me/pages/123/Title", "~me")]
    [InlineData("https://wiki.example.com/pages/viewpage.action?spaceKey=DOC&title=X", "DOC")]
    [InlineData("https://wiki.example.com/spaces/viewspace.action?key=DOC", "DOC")]
    public void Space_key_from_a_key_or_link(string reference, string key) =>
        Assert.Equal(key, ConfluenceService.ParseSpaceKey(reference));

    [Theory]
    [InlineData("https://wiki.example.com/display/DOC/Missing+Page")]
    [InlineData("https://wiki.example.com/display/D%22OC/Page")]
    public async Task A_display_url_without_a_page_is_an_argument_error(string url)
    {
        var api = new FakeAdapter { Hits = [] };

        await Assert.ThrowsAsync<ArgumentException>(() => new ConfluenceService(api).GetPageAsync(url, null, Ct));
    }

    [Fact]
    public async Task Get_page_returns_front_matter_and_markdown()
    {
        var md = await new ConfluenceService(new FakeAdapter()).GetPageAsync("7", null, Ct);
        Assert.Equal("---\nid: 7\ntitle: Existing title\nversion: 4\n---\nkeep\n\n**[Confluence Macro: jira | key=X-1]**", md);
    }

    // Not the temp folder: on Windows that lives under AppData, which the save guard refuses.
    private static string NewSaveDir() => Path.Combine(AppContext.BaseDirectory, "save-tests", Guid.NewGuid().ToString("N"));

    [Fact]
    public async Task Export_page_writes_markdown_and_returns_only_a_confirmation()
    {
        var dir = NewSaveDir();
        var path = Path.Combine(dir, "sub", "page.md");
        var result = await new ConfluenceService(new FakeAdapter()).ExportPageAsync("7", path, null, Ct);

        Assert.Equal($"Saved 7 'Existing title' v4 to {Path.GetFullPath(path)} (1 KB).", result);
        Assert.Equal("---\nid: 7\ntitle: Existing title\nversion: 4\n---\nkeep\n\n**[Confluence Macro: jira | key=X-1]**", await File.ReadAllTextAsync(path, Ct));
        Directory.Delete(dir, recursive: true);
    }

    [Fact]
    public async Task Export_page_folder_names_the_file_after_the_title()
    {
        var dir = NewSaveDir();
        Directory.CreateDirectory(dir);
        var api = new FakeAdapter();
        api.Page = api.Page with { Title = "Plan: Q1/Q2?" };
        await new ConfluenceService(api).ExportPageAsync("7", dir, "storage", Ct);

        var file = Assert.Single(Directory.GetFiles(dir));
        Assert.Equal("Plan_ Q1_Q2_.xhtml", Path.GetFileName(file));
        Assert.Contains("---\n<p>keep</p><ac:structured-macro", await File.ReadAllTextAsync(file, Ct));
        Directory.Delete(dir, recursive: true);
    }

    [Theory]
    [InlineData(".ssh/notes.md")]
    [InlineData("AppData/Roaming/x.md")]
    [InlineData("ok/.bashrc.md")]
    [InlineData("ok/run.sh")]
    [InlineData("ok/page.xhtml")] // markdown goes to .md, .markdown or .txt only
    public async Task Export_page_refuses_hidden_folders_and_other_extensions(string relative)
    {
        var dir = NewSaveDir();
        var path = Path.Combine(dir, relative);
        await Assert.ThrowsAsync<ArgumentException>(() => new ConfluenceService(new FakeAdapter()).ExportPageAsync("7", path, null, Ct));
        Assert.False(File.Exists(path));
    }

    [Fact]
    public async Task Export_page_replaces_earlier_exports_but_other_files_only_when_asked()
    {
        var dir = Directory.CreateDirectory(NewSaveDir()).FullName;
        var svc = new ConfluenceService(new FakeAdapter());
        var notes = Path.Combine(dir, "notes.md");
        File.WriteAllText(notes, "# my notes");

        var ex = await Assert.ThrowsAsync<ArgumentException>(() => svc.ExportPageAsync("7", notes, null, Ct));
        Assert.Contains("overwrite=true", ex.Message);
        Assert.Equal("# my notes", File.ReadAllText(notes));

        var export = Path.Combine(dir, "page.md");
        await svc.ExportPageAsync("7", export, null, Ct);
        await svc.ExportPageAsync("7", export, null, Ct); // refreshing an export is fine
        await svc.ExportPageAsync("7", notes, null, overwrite: true, Ct);
        Assert.StartsWith("---\nid: 7", File.ReadAllText(notes));
        Directory.Delete(dir, recursive: true);
    }

    private static FakeAdapter PageWithAttachments()
    {
        var api = new FakeAdapter();
        api.Page = api.Page with
        {
            StorageBody = "<p>Look:</p><p><ac:image ac:alt=\"Arch\"><ri:attachment ri:filename=\"arch diagram (v2).png\" /></ac:image></p>"
                + "<p><ac:image><ri:attachment ri:filename=\"Arch Diagram (v2).PNG\" /></ac:image></p>" // another file, same name ignoring case
                + "<p><ac:image><ri:attachment ri:filename=\"gone.png\" /></ac:image></p>"
                + "<p><ac:image><ri:attachment ri:filename=\"other.png\"><ri:page ri:content-title=\"Other page\" /></ri:attachment></ac:image></p>"
                + "<p><ac:image><ri:url ri:value=\"https://img.example/x.png\" /></ac:image></p>"
                + "<p>Read <ac:link><ri:attachment ri:filename=\"spec.pdf\" /><ac:plain-text-link-body><![CDATA[the spec]]></ac:plain-text-link-body></ac:link>"
                + " and <ac:link><ri:attachment ri:filename=\"notes.txt\" /></ac:link>.</p>"
                + "<ac:structured-macro ac:name=\"drawio\"><ac:parameter ac:name=\"diagramName\">Overview</ac:parameter></ac:structured-macro>",
        };
        api.Files["arch diagram (v2).png"] = [1, 2, 3];
        api.Files["Arch Diagram (v2).PNG"] = [4];
        api.Files["Overview"] = [8]; // the draw.io diagram itself
        api.Files["Overview.png"] = [5, 6];
        api.Files["other.png"] = [7]; // same name on this page, but the link points at another page
        api.Files["spec.pdf"] = [9];
        api.Files["notes.txt"] = [10];
        api.Files["unused.xlsx"] = [11]; // not shown on the page, still part of the export
        return api;
    }

    private static Dictionary<string, byte[]> ReadZip(Stream stream)
    {
        using var zip = new System.IO.Compression.ZipArchive(stream, System.IO.Compression.ZipArchiveMode.Read);
        return zip.Entries.ToDictionary(e => e.FullName, e =>
        {
            using var s = e.Open();
            using var copy = new MemoryStream();
            s.CopyTo(copy);
            return copy.ToArray();
        });
    }

    [Fact]
    public async Task Zip_export_packs_markdown_and_all_attachments()
    {
        var dir = NewSaveDir();
        var path = Path.Combine(dir, "page.zip");
        var api = PageWithAttachments();
        var result = await new ConfluenceService(api).ExportPageAsync("7", path, null, Ct);

        Assert.Equal($"Saved 7 'Existing title' v4 to {Path.GetFullPath(path)} (1 KB, 8 attachments, 2 not included).", result);
        Dictionary<string, byte[]> entries;
        await using (var file = File.OpenRead(path))
        {
            entries = ReadZip(file);
        }

        Assert.Equal(["Existing title.md", "attachments/arch diagram (v2).png", "attachments/Arch Diagram (v2)-2.PNG", "attachments/Overview.drawio",
            "attachments/Overview.png", "attachments/other.png", "attachments/spec.pdf", "attachments/notes.txt", "attachments/unused.xlsx"], entries.Keys);
        Assert.Equal([1, 2, 3], entries["attachments/arch diagram (v2).png"]);
        Assert.Equal([8], entries["attachments/Overview.drawio"]);
        var md = System.Text.Encoding.UTF8.GetString(entries["Existing title.md"]);
        Assert.StartsWith("---\nid: 7\ntitle: Existing title\nversion: 4\n---\nLook:", md);
        Assert.Contains("![Arch](attachments/arch%20diagram%20%28v2%29.png)", md);
        Assert.Contains("![](attachments/Arch%20Diagram%20%28v2%29-2.PNG)", md);
        Assert.Contains("![](gone.png)", md);
        Assert.Contains("![](other.png)", md);
        Assert.Contains("![](https://img.example/x.png)", md);
        Assert.Contains("Read [the spec](attachments/spec.pdf) and [notes.txt](attachments/notes.txt).", md);
        Assert.Contains("**[Confluence Macro: drawio | diagramName=Overview]**", md);
        Assert.Contains("![Overview](attachments/Overview.png)", md);

        // Re-exporting replaces the earlier zip; another zip is kept unless overwrite is set.
        await new ConfluenceService(api).ExportPageAsync("7", path, null, Ct);
        var foreign = Path.Combine(dir, "foreign.zip");
        await using (var f = File.Create(foreign))
        using (var zip = new System.IO.Compression.ZipArchive(f, System.IO.Compression.ZipArchiveMode.Create))
        {
            zip.CreateEntry("readme.md");
        }

        await Assert.ThrowsAsync<ArgumentException>(() => new ConfluenceService(api).ExportPageAsync("7", foreign, null, Ct));
        await new ConfluenceService(api).ExportPageAsync("7", foreign, null, overwrite: true, Ct);
        Directory.Delete(dir, recursive: true);
    }

    [Fact]
    public async Task Zip_export_needs_markdown_and_md_export_downloads_nothing()
    {
        var api = PageWithAttachments();
        var dir = NewSaveDir();
        await Assert.ThrowsAsync<ArgumentException>(() => new ConfluenceService(api).ExportPageAsync("7", Path.Combine(dir, "p.zip"), "storage", Ct));
        await new ConfluenceService(api).ExportPageAsync("7", Path.Combine(dir, "p.md"), null, Ct);
        Assert.Equal(0, api.AttachmentListings);
        Directory.Delete(dir, recursive: true);
    }

    [Fact]
    public async Task Settings_download_is_a_zip_only_when_the_page_has_attachments()
    {
        var md = await new ConfluenceService(new FakeAdapter()).DownloadPageAsync("7", Ct);
        Assert.Equal("Existing title.md", md.FileName);

        var zip = await new ConfluenceService(PageWithAttachments()).DownloadPageAsync("7", Ct);
        Assert.Equal(("Existing title.zip", "application/zip"), (zip.FileName, zip.ContentType));
        Assert.Contains("attachments/unused.xlsx", ReadZip(new MemoryStream(zip.Content)).Keys);
    }

    [Theory]
    [InlineData("Plain title", "Plain title")]
    [InlineData("Plan: Q1", "\"Plan: Q1\"")]
    [InlineData("C# #tips", "\"C# #tips\"")]
    [InlineData("[Draft] \"x\"", "\"[Draft] \\\"x\\\"\"")]
    [InlineData("true", "\"true\"")]
    [InlineData("2026 roadmap", "\"2026 roadmap\"")]
    public async Task Front_matter_title_stays_valid_yaml(string title, string yaml)
    {
        var api = new FakeAdapter();
        api.Page = api.Page with { Title = title };
        Assert.StartsWith($"---\nid: 7\ntitle: {yaml}\nversion: 4\n---\n", await new ConfluenceService(api).GetPageAsync("7", null, Ct));
    }

    [Fact]
    public async Task Exports_write_out_the_table_of_contents_but_get_page_keeps_the_macro()
    {
        var api = new FakeAdapter();
        api.Page = api.Page with
        {
            StorageBody = "<p><ac:structured-macro ac:name=\"toc\"><ac:parameter ac:name=\"maxLevel\">3</ac:parameter></ac:structured-macro></p>"
                + "<h1>Intro</h1><h2>Why?</h2><h4>Too deep</h4><h2>How it works</h2><h3>Step 1: C# [x]</h3><h1>Intro</h1>"
            + "<p>See <ac:link ac:anchor=\"Existingtitle-Howitworks\" /> and <ac:link ac:anchor=\"Why?\"><ac:plain-text-link-body><![CDATA[why]]></ac:plain-text-link-body></ac:link>"
            + " and <ac:link ac:anchor=\"nowhere\" />.</p>",
        };
        var svc = new ConfluenceService(api);

        Assert.Contains("**[Confluence Macro: toc | maxLevel=3]**", await svc.GetPageAsync("7", null, Ct));

        var md = System.Text.Encoding.UTF8.GetString((await svc.DownloadPageAsync("7", Ct)).Content);
        Assert.Equal("---\nid: 7\ntitle: Existing title\nversion: 4\n---\n"
            + "- [Intro](#Intro)\n  - [Why?](#Why%3F)\n  - [How it works](#How%20it%20works)\n    - [Step 1: C# \\[x]](#Step%201%20C%20x)\n- [Intro](#Intro)\n\n"
            + "# Intro\n\n## Why?\n\n#### Too deep\n\n## How it works\n\n### Step 1: C# \\[x]\n\n# Intro\n\n"
            + "See [How it works](#How%20it%20works) and [why](#Why%3F) and [nowhere](#nowhere).", md);

        var dir = NewSaveDir();
        var path = Path.Combine(dir, "p.md");
        await svc.ExportPageAsync("7", path, null, Ct);
        Assert.Equal(md, await File.ReadAllTextAsync(path, Ct));
        Directory.Delete(dir, recursive: true);
    }

    [Fact]
    public async Task Search_and_children_are_compact()
    {
        var svc = new ConfluenceService(new FakeAdapter());
        Assert.Equal("1 | A | OPS | 2026-01-01\n  ex\n2 | B | - | -", await svc.SearchAsync("q", null, 100, Ct));
        Assert.Equal("8 | Child", await svc.GetChildrenAsync("7", 25, Ct));
    }

    [Theory]
    [InlineData("abc")]
    [InlineData("1/../2")]
    [InlineData("")]
    public async Task Rejects_non_numeric_page_ids(string id) =>
        await Assert.ThrowsAsync<ArgumentException>(() => new ConfluenceService(new FakeAdapter()).GetPageAsync(id, null, Ct));

    [Fact]
    public async Task Rejects_unknown_format() =>
        await Assert.ThrowsAsync<ArgumentException>(() => new ConfluenceService(new FakeAdapter()).GetPageAsync("7", "html", Ct));
    [Fact]
    public async Task Add_drawio_uploads_attachments_and_appends_the_macro()
    {
        var dir = NewDir();
        try
        {
            var file = Path.Combine(dir, "Web shop.drawio");
            File.WriteAllText(file, "<mxfile/>");
            File.WriteAllBytes(Path.Combine(dir, "p.png"), [1, 2, 3]);
            var fake = new FakeAdapter();
            var service = new ConfluenceService(() => fake);

            var result = await service.AddDrawioAsync("7", file, null, Path.Combine(dir, "p.png"), null, Ct);

            Assert.Equal("Added draw.io diagram 'Web shop' (attachment v3 + PNG preview) on 7; page version 5.", result);
            Assert.Equal([("Web shop", "application/vnd.jgraph.mxfile", 9), ("Web shop.png", "image/png", 3)], fake.Attachments);
            var body = Assert.Single(fake.Updates).Body;
            Assert.StartsWith(fake.Page.StorageBody!, body); // existing content and macros stay
            Assert.Contains("""<ac:structured-macro ac:name="drawio" ac:schema-version="1" ac:macro-id=""", body);
            Assert.Contains("""<ac:parameter ac:name="diagramName">Web shop</ac:parameter>""", body);
            Assert.Contains("""<ac:parameter ac:name="revision">3</ac:parameter>""", body);
            Assert.Contains("""<ac:parameter ac:name="pageId">7</ac:parameter>""", body);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public async Task Add_drawio_again_only_bumps_the_revision()
    {
        var dir = NewDir();
        try
        {
            var file = Path.Combine(dir, "a.drawio");
            File.WriteAllText(file, "<mxfile/>");
            var fake = new FakeAdapter();
            fake.Page = fake.Page with { StorageBody = "<p>x</p>" + DrawioMacro.Create("Arch & co", "7", 1) };
            var service = new ConfluenceService(() => fake);

            var result = await service.AddDrawioAsync("7", file, "Arch & co", null, null, Ct);

            Assert.StartsWith("Updated draw.io diagram 'Arch & co' (attachment v3)", result);
            var body = Assert.Single(fake.Updates).Body;
            Assert.Single(System.Text.RegularExpressions.Regex.Matches(body, "ac:name=\"drawio\""));
            Assert.Contains("""<ac:parameter ac:name="diagramName">Arch &amp; co</ac:parameter>""", body);
            Assert.Contains("""<ac:parameter ac:name="revision">3</ac:parameter>""", body);
            Assert.DoesNotContain("""<ac:parameter ac:name="revision">1</ac:parameter>""", body);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public async Task Add_drawio_validates_inputs()
    {
        var service = new ConfluenceService(() => new FakeAdapter());
        var dir = NewDir();
        var file = Path.Combine(dir, "x.tmp");
        File.WriteAllText(file, "x");
        try
        {
            Assert.Contains("expected a .drawio", (await Assert.ThrowsAsync<ArgumentException>(() => service.AddDrawioAsync("7", file, null, null, null, Ct))).Message);
            Assert.Contains("not found", (await Assert.ThrowsAsync<ArgumentException>(() => service.AddDrawioAsync("7", file + ".drawio", null, null, null, Ct))).Message);
            await Assert.ThrowsAsync<ArgumentException>(() => service.AddDrawioAsync("x", file, null, null, null, Ct));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    // simple-architecture-mcp's own output folder is allowed on every OS (on Windows the temp folder lies under AppData).
    private static string NewDir() =>
        Directory.CreateDirectory(Path.Combine(SimpleArchitectureMcp.Server.Core.Security.LocalFiles.OwnOutputRoot, "test-" + Guid.NewGuid().ToString("N")[..8])).FullName;
}
