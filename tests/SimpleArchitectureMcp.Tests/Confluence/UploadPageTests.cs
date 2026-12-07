using SimpleArchitectureMcp.Server.Core.Security;
using SimpleArchitectureMcp.Server.Modules.Confluence;
using static SimpleArchitectureMcp.Tests.Confluence.ConfluenceServiceTests;

namespace SimpleArchitectureMcp.Tests.Confluence;

public class UploadPageTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private const string Layout =
        "<ac:layout><ac:layout-section ac:type=\"two_equal\"><ac:layout-cell><p>Left <span style=\"color: rgb(255,0,0);\">red</span> text.</p></ac:layout-cell>"
        + "<ac:layout-cell><ac:structured-macro ac:name=\"info\" ac:schema-version=\"1\"><ac:rich-text-body><p>Panel body.</p></ac:rich-text-body></ac:structured-macro>"
        + "</ac:layout-cell></ac:layout-section></ac:layout>";

    private const string Storage = "<h1>Intro</h1><p>First paragraph.</p>" + Layout
        + "<p><ac:image><ri:attachment ri:filename=\"pic one.png\" /></ac:image></p><p>Last paragraph.</p>";

    private static FakeAdapter Api() => new()
    {
        Page = new ConfluencePage("7", "Design", 4, Storage),
        Files = { ["pic one.png"] = [1, 2, 3] },
    };

    /// <summary>Exports page 7 with its attachments the way export-tree does and returns the .md path.</summary>
    private static async Task<string> ExportAsync(FakeAdapter api)
    {
        LocalTargetFolder.UseOwnFolders([Path.Combine(AppContext.BaseDirectory, "not-the-target")]);
        var dir = Path.Combine(AppContext.BaseDirectory, "upload-tests", Guid.NewGuid().ToString("N"));
        await new ConfluenceService(api).ExportTreeAsync("7", dir, 0, 1, attachments: true, intoExisting: false, Ct);
        return Path.Combine(dir, "Design.md");
    }

    private static async Task EditAsync(string file, string from, string to)
    {
        var text = await File.ReadAllTextAsync(file, Ct);
        Assert.Contains(from, text, StringComparison.Ordinal);
        await File.WriteAllTextAsync(file, text.Replace(from, to, StringComparison.Ordinal), Ct);
    }

    [Fact]
    public async Task An_untouched_export_changes_nothing()
    {
        var api = Api();
        var file = await ExportAsync(api);

        var result = await new ConfluenceService(api).UploadPageAsync(file, null, force: false, dryRun: false, null, Ct);

        Assert.StartsWith("No changes", result, StringComparison.Ordinal);
        Assert.Empty(api.Updates);
    }

    [Fact]
    public async Task Only_the_edited_paragraph_is_converted_and_layouts_macros_and_colours_stay()
    {
        var api = Api();
        var file = await ExportAsync(api);
        await EditAsync(file, "First paragraph.", "First paragraph, **edited**.");

        var preview = await new ConfluenceService(api).UploadPageAsync(file, null, force: false, dryRun: true, null, Ct);
        Assert.StartsWith("Would update page 7 'Design' (version 4)", preview, StringComparison.Ordinal);
        Assert.Empty(api.Updates);

        var result = await new ConfluenceService(api).UploadPageAsync(file, null, force: false, dryRun: false, null, Ct);

        Assert.Contains("1 block changed, 0 new blocks, 0 blocks removed, 5 blocks kept", result, StringComparison.Ordinal);
        var (_, _, body, version, _) = Assert.Single(api.Updates);
        Assert.Equal(5, version);
        Assert.Equal("<h1>Intro</h1><p>First paragraph, <strong>edited</strong>.</p>" + Layout
            + "<p><ac:image><ri:attachment ri:filename=\"pic one.png\" /></ac:image></p><p>Last paragraph.</p>", body);
    }

    [Fact]
    public async Task An_edit_inside_a_layout_cell_keeps_the_layout_and_the_other_cell()
    {
        var api = Api();
        var file = await ExportAsync(api);
        await EditAsync(file, "Panel body.", "Panel body, changed.");

        await new ConfluenceService(api).UploadPageAsync(file, null, force: false, dryRun: false, null, Ct);

        var body = Assert.Single(api.Updates).Body;
        Assert.Contains("<ac:layout><ac:layout-section ac:type=\"two_equal\"><ac:layout-cell><p>Left <span style=\"color: rgb(255,0,0);\">red</span> text.</p></ac:layout-cell><ac:layout-cell>", body, StringComparison.Ordinal);
        Assert.Contains("Panel body, changed.", body, StringComparison.Ordinal);
        Assert.Contains("<h1>Intro</h1><p>First paragraph.</p>", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task New_text_with_a_local_image_links_the_attachment_and_deleted_text_goes()
    {
        var api = Api();
        var file = await ExportAsync(api);
        await EditAsync(file, "Last paragraph.", "New paragraph.\n\n![again](attachments/pic%20one.png)");
        await EditAsync(file, "First paragraph.\n\n", "");

        var result = await new ConfluenceService(api).UploadPageAsync(file, null, force: false, dryRun: false, null, Ct);

        var body = Assert.Single(api.Updates).Body;
        Assert.DoesNotContain("First paragraph.", body, StringComparison.Ordinal);
        Assert.DoesNotContain("Last paragraph.", body, StringComparison.Ordinal);
        Assert.Contains("New paragraph.", body, StringComparison.Ordinal);
        Assert.Contains(Layout, body, StringComparison.Ordinal);
        Assert.Equal(2, System.Text.RegularExpressions.Regex.Count(body, "ri:filename=\"pic one.png\""));
        Assert.Contains("1 block removed", result, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_page_changed_since_the_export_is_refused_unless_forced()
    {
        var api = Api();
        var file = await ExportAsync(api);
        await EditAsync(file, "First paragraph.", "Mine.");
        api.Page = api.Page with { Version = 6 };

        var ex = await Assert.ThrowsAsync<ArgumentException>(() => new ConfluenceService(api).UploadPageAsync(file, null, false, false, null, Ct));
        Assert.Contains("version 4 in the file, 6 now", ex.Message, StringComparison.Ordinal);
        Assert.Empty(api.Updates);

        await new ConfluenceService(api).UploadPageAsync(file, null, force: true, dryRun: false, null, Ct);
        Assert.Equal(7, Assert.Single(api.Updates).Version);
    }

    [Fact]
    public void Front_matter_gives_id_title_and_version()
    {
        var (front, body) = ConfluenceService.SplitFrontMatter("---\r\nid: 7\r\ntitle: \"A: \\\"quoted\\\" title\"\r\nversion: 4\r\n---\r\nBody");

        Assert.Equal("7", front["id"]);
        Assert.Equal("A: \"quoted\" title", front["title"]);
        Assert.Equal("4", front["version"]);
        Assert.Equal("Body", body);
    }
}
