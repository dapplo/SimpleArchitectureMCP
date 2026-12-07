using System.Text;
using System.Text.Json;
using SimpleArchitectureMcp.Server.Modules.Archi;
using SimpleArchitectureMcp.Server.Modules.Confluence;
using SimpleArchitectureMcp.Server.Modules.GitHub;
using SimpleArchitectureMcp.Server.Modules.Jira;
using SimpleArchitectureMcp.Server.Modules.Migration;

namespace SimpleArchitectureMcp.Server.Core.Cli;

/// <summary>
/// The Skill CLI's commands: <c>skill &lt;domain&gt; &lt;command&gt;</c>. Each one is a thin call into the same service
/// method as the MCP tool it names, so validation, conversion, path guards and compact output are shared. Names and
/// options are a public interface (Agent Skills call them): add, don't rename.
/// </summary>
public static class SkillCommands
{
    private const string Confluence = "confluence";
    private const string Jira = "jira";
    private const string GitHub = "github";
    private const string Archi = "archi";
    private const string Migration = "migration";

    private static bool Always(CliInvocation _) => true;

    /// <summary>Every module's commands (the full simple-architecture-mcp). A single-system CLI uses only its own list, so the
    /// other modules' code is trimmed away. One nested class per module, each with its own static initializer.</summary>
    public static IReadOnlyList<CliCommand> All =>
        [.. ForConfluence.Commands, .. ForJira.Commands, .. ForGitHub.Commands, .. ForArchi.Commands, .. ForMigration.Commands];

    /// <summary>The Confluence commands.</summary>
    public static class ForConfluence
    {
        private static readonly string[] PageFormats = ["markdown", "storage"];

        public static IReadOnlyList<CliCommand> Commands { get; } =
        [
            new(Confluence, "search", "confluence_search", "Confluence", "Search pages. Lines: id | title | space | updated, plus excerpt.",
                [new("query", CliKind.Text, "CQL, or plain text", Required: true), new("space-key", CliKind.Text, "Space key filter"),
                 new("limit", CliKind.Int, "Max 25", Default: "10")],
                (sp, a, ct) => Svc<ConfluenceService>(sp).SearchAsync(a.RequiredText("query"), a.Text("space-key"), a.Int("limit"), ct)),
            new(Confluence, "get-page", "confluence_get_page", "Confluence", "Get a page: front matter (id, title, version) and Markdown body.",
                [new("page-id", CliKind.Text, "Page id or page URL", Required: true), new("body-format", CliKind.Text, "markdown or storage", Default: "markdown", Choices: PageFormats)],
                (sp, a, ct) => Svc<ConfluenceService>(sp).GetPageAsync(a.RequiredText("page-id"), a.RequiredText("body-format"), ct)),
            new(Confluence, "get-children", "confluence_get_page_children", "Confluence", "List child pages as id | title.",
                [new("page-id", CliKind.Text, "Page id or page URL", Required: true), new("limit", CliKind.Int, "Max children", Default: "25")],
                (sp, a, ct) => Svc<ConfluenceService>(sp).GetChildrenAsync(a.RequiredText("page-id"), a.Int("limit"), ct)),
            new(Confluence, "export-page", "confluence_export_page", "Confluence", "Save a page as a local .md file, or a .zip with its attachments; returns one line, not the body.",
                [new("page-id", CliKind.Text, "Page id or page URL", Required: true), new("save-to", CliKind.Text, ".md file, .zip (Markdown + attachments), or folder (.md named after the title)", Required: true),
                 new("body-format", CliKind.Text, "markdown or storage", Default: "markdown", Choices: PageFormats),
                 new("overwrite", CliKind.Bool, "Replace an existing file that is not an earlier export")],
                (sp, a, ct) => Svc<ConfluenceService>(sp).ExportPageAsync(a.RequiredText("page-id"), a.RequiredText("save-to"), a.RequiredText("body-format"), a.Bool("overwrite"), ct)),
            new(Confluence, "export-tree", "confluence_export_tree", "Confluence", "Save a page and its child pages, or a whole space (--space), into a local folder (<title>.md + attachments/ per page, a subfolder per child); returns one line.",
                [new("page-id", CliKind.Text, "Page id or page URL"), new("space", CliKind.Text, "Instead of --page-id: space key or link; every page, --depth ignored"),
                 new("target-dir", CliKind.Text, "Folder, new or empty", Required: true),
                 new("depth", CliKind.Int, $"Child levels, 0-{ConfluenceService.MaxTreeDepth}; 0 = the page alone", Default: "1"),
                 new("max-pages", CliKind.Int, $"Default {ConfluenceService.DefaultTreePages}, max {ConfluenceService.MaxTreePages}; with --space {ConfluenceService.DefaultSpacePages}, max {ConfluenceService.MaxSpacePages}"),
                 new("attachments", CliKind.Bool, "Download attachments (--no-attachments to skip)", Default: "true"),
                 new("into-existing", CliKind.Bool, "Allow a non-empty target folder; existing files are kept"),
                 new("resume", CliKind.Bool, "Continue an export that stopped: same command, pages already saved are skipped"),
                 new("overwrite", CliKind.Bool, "Replace existing files (only inside the target folder)")],
                (sp, a, ct) => Svc<ConfluenceService>(sp).ExportAsync(a.Text("page-id"), a.Text("space"), a.RequiredText("target-dir"), a.Int("depth"), a.IntOrNull("max-pages"),
                    a.Bool("attachments"), a.Bool("into-existing"), a.Bool("overwrite"), a.Bool("resume"), SkillCli.Progress, ct)),
            new(Confluence, "create-page", "confluence_create_page", "Confluence", "Create a page from Markdown. Returns id and URL.",
                [new("space-key", CliKind.Text, "Space key", Required: true), new("title", CliKind.Text, "Page title", Required: true),
                 new("body", CliKind.LongText, "Markdown", Required: true), new("parent-id", CliKind.Text, "Parent page id or URL")],
                async (sp, a, ct) => await Svc<ConfluenceService>(sp).CreatePageAsync(a.RequiredText("space-key"), a.Text("parent-id"), a.RequiredText("title"),
                    await a.RequiredLongTextAsync("body", ct).ConfigureAwait(false), ct).ConfigureAwait(false),
                Always),
            new(Confluence, "update-page", "confluence_update_page", "Confluence", "Replace a page body; the version is incremented automatically.",
                [new("page-id", CliKind.Text, "Page id or page URL", Required: true), new("body", CliKind.LongText, "Markdown, or storage XHTML with --body-format storage", Required: true),
                 new("title", CliKind.Text, "New title; omit to keep"), new("body-format", CliKind.Text, "markdown or storage", Default: "markdown", Choices: PageFormats),
                 new("version-message", CliKind.Text, "Version comment")],
                async (sp, a, ct) => await Svc<ConfluenceService>(sp).UpdatePageAsync(a.RequiredText("page-id"), a.Text("title"),
                    await a.RequiredLongTextAsync("body", ct).ConfigureAwait(false), a.RequiredText("body-format"), a.Text("version-message"), ct).ConfigureAwait(false),
                Always),
            new(Confluence, "append-page", "confluence_append_to_page", "Confluence", "Append Markdown to the end of a page; existing content and macros are kept.",
                [new("page-id", CliKind.Text, "Page id or page URL", Required: true), new("body", CliKind.LongText, "Markdown", Required: true),
                 new("version-message", CliKind.Text, "Version comment")],
                async (sp, a, ct) => await Svc<ConfluenceService>(sp).AppendToPageAsync(a.RequiredText("page-id"),
                    await a.RequiredLongTextAsync("body", ct).ConfigureAwait(false), a.Text("version-message"), ct).ConfigureAwait(false),
                Always),
            new(Confluence, "upload-page", "confluence_upload_page", "Confluence", "Upload an edited export-page/export-tree .md; only edited blocks change.",
                [new("file", CliKind.Text, "The edited .md file (its front matter has the page id and version)", Required: true),
                 new("page-id", CliKind.Text, "Page id or URL, instead of the id in the file"),
                 new("force", CliKind.Bool, "Upload even if the page changed since the export"),
                 new("version-message", CliKind.Text, "Version comment")],
                (sp, a, ct) => Svc<ConfluenceService>(sp).UploadPageAsync(a.RequiredText("file"), a.Text("page-id"), a.Bool("force"), dryRun: false, a.Text("version-message"), ct),
                Always,
                (sp, a, ct) => Svc<ConfluenceService>(sp).UploadPageAsync(a.RequiredText("file"), a.Text("page-id"), a.Bool("force"), dryRun: true, a.Text("version-message"), ct)),
            new(Confluence, "add-drawio", ConfluenceModule.DrawioTool, "Confluence", "Upload a .drawio file to a page and show it with the draw.io macro; same name updates in place.",
                [new("page-id", CliKind.Text, "Page id or page URL", Required: true), new("file", CliKind.Text, "Local .drawio file", Required: true),
                 new("name", CliKind.Text, "Diagram name; default the file name"), new("png", CliKind.Text, "Optional PNG preview file")],
                (sp, a, ct) => Svc<ConfluenceService>(sp).AddDrawioAsync(a.RequiredText("page-id"), a.RequiredText("file"), a.Text("name"), a.Text("png"), null, ct),
                Always),
        ];
    }

    /// <summary>The Jira commands.</summary>
    public static class ForJira
    {
        public static IReadOnlyList<CliCommand> Commands { get; } =
        [
            new(Jira, "search", "jira_search", "Jira", "Search issues. Lines: key | type | status | assignee | updated | summary, then 'next cursor'.",
                [new("query", CliKind.Text, "JQL, an issue key, or plain text", Required: true), new("limit", CliKind.Int, "Max 50", Default: "20"),
                 new("cursor", CliKind.Text, "From the previous result's 'next cursor'")],
                (sp, a, ct) => Svc<JiraService>(sp).SearchAsync(a.RequiredText("query"), a.Int("limit"), a.Text("cursor"), ct)),
            new(Jira, "get-issue", "jira_get_issue", "Jira", "Get an issue: fields, Markdown description, latest comments.",
                [new("issue-key", CliKind.Text, "Issue key, e.g. OPS-12", Required: true), new("comments", CliKind.Int, "Latest comments, 0-50", Default: "5")],
                (sp, a, ct) => Svc<JiraService>(sp).GetIssueAsync(a.RequiredText("issue-key"), a.Int("comments"), ct)),
            new(Jira, "create-issue", "jira_create_issue", "Jira", "Create an issue. Returns key and URL.",
                [new("project-key", CliKind.Text, "Project key", Required: true), new("summary", CliKind.Text, "Summary", Required: true),
                 new("issue-type", CliKind.Text, "Task, Bug, Story, Sub-task, ...", Default: "Task"), new("description", CliKind.LongText, "Markdown"),
                 new("assignee", CliKind.Text, "me, username, email or name"), new("label", CliKind.List, "Label (repeat for more)"),
                 new("priority", CliKind.Text, "Priority name"), new("parent-key", CliKind.Text, "Parent issue key (sub-tasks)")],
                async (sp, a, ct) => await Svc<JiraService>(sp).CreateIssueAsync(a.RequiredText("project-key"), a.RequiredText("summary"), a.RequiredText("issue-type"),
                    await a.LongTextAsync("description", ct).ConfigureAwait(false), a.Text("assignee"), a.List("label"), a.Text("priority"), a.Text("parent-key"), ct).ConfigureAwait(false),
                Always),
            new(Jira, "update-issue", "jira_update_issue", "Jira", "Edit an issue; only the given fields change. Also assigns and adds/removes labels.",
                [new("issue-key", CliKind.Text, "Issue key", Required: true), new("summary", CliKind.Text, "New summary"),
                 new("description", CliKind.LongText, "Markdown; replaces the description"), new("priority", CliKind.Text, "Priority name"),
                 new("add-label", CliKind.List, "Label to add (repeat)"), new("remove-label", CliKind.List, "Label to remove (repeat)"),
                 new("assignee", CliKind.Text, "me, none, username, email or name")],
                async (sp, a, ct) => await Svc<JiraService>(sp).UpdateIssueAsync(a.RequiredText("issue-key"), a.Text("summary"),
                    await a.LongTextAsync("description", ct).ConfigureAwait(false), a.Text("priority"), a.List("add-label"), a.List("remove-label"), a.Text("assignee"), ct).ConfigureAwait(false),
                Always),
            new(Jira, "transition-issue", "jira_transition_issue", "Jira", "Change status (e.g. --transition Done). Without --transition: list the available transitions.",
                [new("issue-key", CliKind.Text, "Issue key", Required: true), new("transition", CliKind.Text, "Transition id or name, or target status"),
                 new("comment", CliKind.LongText, "Markdown comment to add"), new("resolution", CliKind.Text, "e.g. Fixed, if the workflow asks for one")],
                async (sp, a, ct) => await Svc<JiraService>(sp).TransitionAsync(a.RequiredText("issue-key"), a.Text("transition"),
                    await a.LongTextAsync("comment", ct).ConfigureAwait(false), a.Text("resolution"), ct).ConfigureAwait(false),
                a => a.Text("transition") is not null),
            new(Jira, "comment", "jira_add_comment", "Jira", "Add a Markdown comment to an issue.",
                [new("issue-key", CliKind.Text, "Issue key", Required: true), new("body", CliKind.LongText, "Markdown", Required: true)],
                async (sp, a, ct) => await Svc<JiraService>(sp).AddCommentAsync(a.RequiredText("issue-key"), await a.RequiredLongTextAsync("body", ct).ConfigureAwait(false), ct).ConfigureAwait(false),
                Always),
            new(Jira, "attach-file", "jira_attach_file", "Jira", "Attach a local file to an issue.",
                [new("issue-key", CliKind.Text, "Issue key", Required: true), new("file", CliKind.Text, "Local file", Required: true)],
                (sp, a, ct) => Svc<JiraService>(sp).AttachFileAsync(a.RequiredText("issue-key"), a.RequiredText("file"), ct),
                Always),
        ];
    }

    /// <summary>The GitHub commands.</summary>
    public static class ForGitHub
    {
        public static IReadOnlyList<CliCommand> Commands { get; } =
        [
            new(GitHub, "search", "github_search_issues", "GitHub", "Search issues (GitHub search syntax). Lines: #n | state | title | labels | assignees | updated.",
                [new("query", CliKind.Text, "e.g. 'is:open label:bug'", Required: true), new("repo", CliKind.Text, "owner/repo"),
                 new("limit", CliKind.Int, "Max 50", Default: "20"), new("page", CliKind.Int, "From the previous result's 'next page'", Default: "1")],
                (sp, a, ct) => Svc<GitHubService>(sp).SearchAsync(a.RequiredText("query"), a.Text("repo"), a.Int("limit"), a.Int("page"), ct)),
            new(GitHub, "get-issue", "github_get_issue", "GitHub", "Get an issue or pull request: metadata, body, latest comments.",
                [new("number", CliKind.Int, "Issue number", Required: true), new("repo", CliKind.Text, "owner/repo"),
                 new("comments", CliKind.Int, "Latest comments, 0-100", Default: "5")],
                (sp, a, ct) => Svc<GitHubService>(sp).GetIssueAsync(a.Text("repo"), a.Int("number"), a.Int("comments"), ct)),
            new(GitHub, "list-labels", "github_list_labels", "GitHub", "List the repository's labels (name | description).",
                [new("repo", CliKind.Text, "owner/repo")],
                (sp, a, ct) => Svc<GitHubService>(sp).ListLabelsAsync(a.Text("repo"), ct)),
            new(GitHub, "create-issue", "github_create_issue", "GitHub", "Create an issue (Markdown body). Returns its number and URL.",
                [new("title", CliKind.Text, "Title", Required: true), new("body", CliKind.LongText, "Markdown"), new("repo", CliKind.Text, "owner/repo"),
                 new("label", CliKind.List, "Label (repeat)"), new("assignee", CliKind.List, "Login (repeat)"), new("milestone", CliKind.Int, "Milestone number")],
                async (sp, a, ct) => await Svc<GitHubService>(sp).CreateIssueAsync(a.Text("repo"), a.RequiredText("title"), await a.LongTextAsync("body", ct).ConfigureAwait(false),
                    a.List("label"), a.List("assignee"), a.IntOrNull("milestone"), ct).ConfigureAwait(false),
                Always),
            new(GitHub, "update-issue", "github_update_issue", "GitHub", "Edit, close/reopen, label or assign an issue. Only given fields change.",
                [new("number", CliKind.Int, "Issue number", Required: true), new("repo", CliKind.Text, "owner/repo"), new("title", CliKind.Text, "New title"),
                 new("body", CliKind.LongText, "Markdown; replaces the description"), new("state", CliKind.Text, "open or closed", Choices: ["open", "closed"]),
                 new("state-reason", CliKind.Text, "completed, not_planned, duplicate or reopened"), new("milestone", CliKind.Int, "Milestone number; 0 clears"),
                 new("add-label", CliKind.List, "Label to add (repeat)"), new("remove-label", CliKind.List, "Label to remove (repeat)"),
                 new("add-assignee", CliKind.List, "Login to add (repeat)"), new("remove-assignee", CliKind.List, "Login to remove (repeat)")],
                async (sp, a, ct) => await Svc<GitHubService>(sp).UpdateIssueAsync(a.Text("repo"), a.Int("number"), a.Text("title"),
                    await a.LongTextAsync("body", ct).ConfigureAwait(false), a.Text("state"), a.Text("state-reason"), a.IntOrNull("milestone"),
                    a.List("add-label"), a.List("remove-label"), a.List("add-assignee"), a.List("remove-assignee"), ct).ConfigureAwait(false),
                Always),
            new(GitHub, "comment", "github_comment", "GitHub", "Comment on an issue (Markdown), or replace your comment's text with --comment-id.",
                [new("number", CliKind.Int, "Issue number", Required: true), new("body", CliKind.LongText, "Markdown", Required: true),
                 new("repo", CliKind.Text, "owner/repo"), new("comment-id", CliKind.Text, "Edit this comment instead")],
                async (sp, a, ct) => await Svc<GitHubService>(sp).CommentAsync(a.Text("repo"), a.Int("number"), await a.RequiredLongTextAsync("body", ct).ConfigureAwait(false),
                    a.LongOrNull("comment-id"), ct).ConfigureAwait(false),
                Always),
        ];
    }

    /// <summary>The Archi commands: local files only, nothing remote changes, and existing files the product didn't write are kept.</summary>
    public static class ForArchi
    {
        public static IReadOnlyList<CliCommand> Commands { get; } =
        [
            new(Archi, "create-model", "archi_create_model", "Archi", "Write an ArchiMate Open Exchange .xml from compact JSON (auto layout); renders PNGs unless --no-render.",
                [new("model", CliKind.LongText, "JSON: name, elements, relationships, views (see SKILL.md)", Required: true),
                 new("path", CliKind.Text, ".xml path; default the output folder"), new("render", CliKind.Bool, "Render the views to PNG", Default: "true"),
                 new("overwrite", CliKind.Bool, "Replace an existing file that is not an exchange model")],
                CreateModelAsync),
            new(Archi, "render-model", "archi_render", "Archi", "Render views of a .archimate or exchange .xml to PNG. Lines: view | png path | WxH.",
                [new("file", CliKind.Text, ".archimate or exchange .xml", Required: true), new("view", CliKind.List, "View name or id (repeat); default all"),
                 new("out-dir", CliKind.Text, "Output folder; default the configured one")],
                async (sp, a, ct) => ArchiService.AppendViews(new StringBuilder(),
                    await Svc<ArchiService>(sp).RenderAsync(a.RequiredText("file"), a.List("view"), a.Text("out-dir"), ct).ConfigureAwait(false))),
            new(Archi, "capture-layout", "archi_capture_layout", "Archi",
                "Copy the layout of a model adjusted in Archi (positions, sizes, nesting per view) into the model JSON, so create-model reproduces it.",
                [new("file", CliKind.Text, "The adjusted .archimate or exchange .xml", Required: true),
                 new("spec", CliKind.Text, "The model JSON file to update", Required: true), new("path", CliKind.Text, "Write here instead of --spec")],
                (sp, a, ct) => Svc<ArchiService>(sp).CaptureLayoutAsync(a.RequiredText("file"), a.RequiredText("spec"), a.Text("path"), ct)),
            new(Archi, "convert-model", "archi_to_drawio", "Archi", "Convert a model: --to drawio (a page per view), xml (Open Exchange) or archimate.",
                [new("file", CliKind.Text, ".archimate or exchange .xml", Required: true),
                 new("to", CliKind.Text, "drawio, xml or archimate", Required: true, Choices: ["drawio", "xml", "archimate"]),
                 new("view", CliKind.List, "drawio only: view name or id (repeat); default all"), new("path", CliKind.Text, "Output file; default the output folder"),
                 new("overwrite", CliKind.Bool, "Replace an existing file that the product didn't write")],
                ConvertModelAsync),
        ];
    }

    /// <summary>The Migration commands.</summary>
    public static class ForMigration
    {
        public static IReadOnlyList<CliCommand> Commands { get; } =
        [
            new(Migration, "migrate-issues", "migrate_issues", "Jira or GitHub",
                "Copy issues Jira<->GitHub with comments, labels, status, assignee, milestone, attachments. Skips copied issues, so a rerun resumes.",
                [new("target", CliKind.Text, "owner/repo (copy from Jira) or a Jira project key (copy from GitHub)", Required: true),
                 new("issue", CliKind.List, "Jira key, or GitHub #12 / owner/repo#12 (repeat)"), new("query", CliKind.Text, "Instead of --issue: JQL or GitHub search"),
                 new("cursor", CliKind.Text, "From the previous result's 'next cursor'"), new("limit", CliKind.Int, "Max 25", Default: "10"),
                 new("dry-run", CliKind.Bool, "Only show what would be created")],
                (sp, a, ct) => Migrate(sp, a, a.Bool("dry-run"), ct),
                a => !a.Bool("dry-run"),
                // The preview of an unconfirmed migration is its dry run: what would be created, nothing written.
                (sp, a, ct) => Migrate(sp, a, dryRun: true, ct)),
        ];
    }

    public static IEnumerable<string> Domains => All.Select(c => c.Domain).Distinct();

    public static CliCommand? Find(string domain, string name) =>
        All.FirstOrDefault(c => c.Domain.Equals(domain, StringComparison.OrdinalIgnoreCase) && c.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

    private static T Svc<T>(IServiceProvider sp) where T : notnull => sp.GetRequiredService<T>();

    private static Task<string> Migrate(IServiceProvider sp, CliInvocation a, bool dryRun, CancellationToken ct) =>
        Svc<MigrationService>(sp).MigrateAsync(a.RequiredText("target"), a.List("issue"), a.Text("query"), a.Text("cursor"), a.Int("limit"), dryRun, ct);

    private static async Task<string> CreateModelAsync(IServiceProvider sp, CliInvocation a, CancellationToken ct)
    {
        var json = await a.RequiredLongTextAsync("model", ct).ConfigureAwait(false);
        ArchiModelSpec spec;
        try
        {
            spec = JsonSerializer.Deserialize(json, ArchiJsonContext.Default.ArchiModelSpec)
                   ?? throw new CliUsageException("--model is empty.");
        }
        catch (JsonException ex)
        {
            throw new CliUsageException($"--model is not valid JSON: {ex.Message}");
        }

        var archi = Svc<ArchiService>(sp);
        var (file, summary) = await archi.CreateModelAsync(spec, a.Text("path"), a.Bool("overwrite"), ct).ConfigureAwait(false);
        var text = new StringBuilder().Append(file).Append(" (").Append(summary).Append(')').AppendLine();
        return a.Bool("render")
            ? ArchiService.AppendViews(text, await archi.RenderCreatedAsync(file, ct).ConfigureAwait(false))
            : text.ToString().TrimEnd();
    }

    private static async Task<string> ConvertModelAsync(IServiceProvider sp, CliInvocation a, CancellationToken ct)
    {
        var archi = Svc<ArchiService>(sp);
        var file = a.RequiredText("file");
        var to = a.RequiredText("to").ToLowerInvariant();
        if (to == "drawio")
        {
            var (drawio, pages) = await archi.ToDrawioAsync(file, a.List("view"), a.Text("path"), a.Bool("overwrite"), ct).ConfigureAwait(false);
            return $"{drawio} (pages: {string.Join(", ", pages)})";
        }

        if (a.List("view") is not null)
        {
            throw new CliUsageException("--view applies to --to drawio only; a model conversion keeps all views.");
        }

        var isXml = file.Trim().EndsWith(".xml", StringComparison.OrdinalIgnoreCase);
        if ((to == "xml") == isXml)
        {
            throw new CliUsageException($"{Path.GetFileName(file.Trim())} is already {(isXml ? "Open Exchange .xml" : "an .archimate model")}.");
        }

        return await archi.ConvertFormatAsync(file, a.Text("path"), a.Bool("overwrite"), ct).ConfigureAwait(false);
    }
}
