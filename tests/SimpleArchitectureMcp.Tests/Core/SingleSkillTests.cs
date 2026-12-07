using System.Text;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using SimpleArchitectureMcp.Server.Core.Cli;
using SimpleArchitectureMcp.Server.Core.Security;
using SimpleArchitectureMcp.Server.Core.Skills;
using SimpleArchitectureMcp.Server.Modules.Jira;
using SimpleArchitectureMcp.Tests.Confluence;
using Spectre.Console.Testing;

namespace SimpleArchitectureMcp.Tests.Core;

/// <summary>
/// The single-system CLIs (<c>simple-architecture-jira</c>, ...): they live in their own skill folder, read config.json
/// there and take tokens from the credential store, filed under the base URL.
/// </summary>
public sealed class SingleSkillTests : IDisposable
{
    private const string Url = "https://jira.example.com";
    private const string Token = "jira_test_secret_123456";

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "sam-single-" + Guid.NewGuid().ToString("N")[..8]);

    public SingleSkillTests() => Directory.CreateDirectory(_dir);

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private string SkillDir => Path.Combine(_dir, "skills", "simple-architecture-jira");

    private string UserDir => Path.Combine(_dir, "user-config");

    private string UserFile => Path.Combine(UserDir, "jira.json");

    /// <summary>Whether config runs in a terminal; an agent's piped stdin by default.</summary>
    private bool _terminal;

    private FileCredentialStore Store => new(Path.Combine(_dir, "credentials.json"));

    /// <summary>Runs as simple-architecture-jira, installed in <see cref="SkillDir"/>, with a file credential store.</summary>
    private Task<(int Exit, string Stdout)> RunAsync(FakeHttp? http, params string[] args) => RunAsync(http, installed: true, args);

    /// <summary>Runs as simple-architecture-jira, installed in <see cref="SkillDir"/> or on its own (a Homebrew install).</summary>
    private async Task<(int Exit, string Stdout)> RunAsync(FakeHttp? http, bool installed, params string[] args)
    {
        SkillCli.UseHost(SingleSkill.Create("jira", (s, c) => JiraModule.AddJiraServices(s, c), SkillCommands.ForJira.Commands));
        SingleSkill.UseFolder(installed ? SkillDir : null);
        SingleSkill.UseUserFolder(UserDir);
        SingleSkill.UseTerminal(_terminal);
        CredentialStore.Use(Store);
        Directory.CreateDirectory(SkillDir);
        using var stdout = new MemoryStream();
        using var stderr = new StringWriter();
        var exit = await SkillCli.RunAsync(args, stdout, stderr, () => new StringReader(string.Empty), null, null,
            s =>
            {
                if (http is not null)
                {
                    s.AddSingleton<IHttpClientFactory>(http);
                }
            }, Ct);
        return (exit, Encoding.UTF8.GetString(stdout.ToArray()));
    }

    private void Configure(string url, string? token)
    {
        Directory.CreateDirectory(SkillDir);
        File.WriteAllText(Path.Combine(SkillDir, SingleSkill.ConfigFileName), $$"""{ "Jira": { "BaseUrl": "{{url}}" } }""");
        if (token is not null)
        {
            Store.Write("simple-architecture-mcp/Jira/ApiToken", url.ToLowerInvariant(), token);
        }
    }

    private void ConfigureUser(string url)
    {
        Directory.CreateDirectory(UserDir);
        File.WriteAllText(UserFile, $$"""{ "Jira": { "BaseUrl": "{{url}}" } }""");
        Store.Write("simple-architecture-mcp/Jira/ApiToken", url.ToLowerInvariant(), Token);
    }

    [Fact]
    public async Task Without_a_skill_folder_the_settings_come_from_the_users_config_folder()
    {
        ConfigureUser(Url);
        var http = new FakeHttp(new Uri(Url + "/"));

        var (exit, _) = await RunAsync(http, installed: false, "search", "--query", "project = OPS");
        var (_, shown) = await RunAsync(null, installed: false, "config", "--show");

        Assert.NotEqual(3, exit);
        Assert.NotEmpty(http.Requests);
        Assert.Contains($"settings: {UserFile}", shown, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_installed_skill_without_its_own_config_uses_the_users_settings()
    {
        ConfigureUser(Url);
        var http = new FakeHttp(new Uri(Url + "/"));

        var (exit, _) = await RunAsync(http, "search", "--query", "x");

        Assert.NotEqual(3, exit);
        Assert.NotEmpty(http.Requests);
    }

    [Fact]
    public async Task An_installed_skills_own_config_wins_over_the_users_settings()
    {
        ConfigureUser("https://other.example.com");
        Configure(Url, Token);
        var http = new FakeHttp(new Uri(Url + "/"));

        var (exit, shown) = await RunAsync(http, "config", "--show");

        Assert.Equal(0, exit);
        Assert.Contains($"Jira:BaseUrl = {Url}", shown, StringComparison.Ordinal);
        Assert.Contains($"settings: {Path.Combine(SkillDir, SingleSkill.ConfigFileName)}", shown, StringComparison.Ordinal);
    }

    /// <summary>Runs <c>config</c> in a "terminal" that answers with <paramref name="answers"/>, one per line.</summary>
    private async Task<(int Exit, string Stdout, string Questions)> ConfigAsync(params string[] answers)
    {
        _terminal = true;
        using var questions = new StringWriter();
        SingleSkill.UseConsole(new StringReader(string.Join('\n', answers) + "\n"), questions);
        try
        {
            var (exit, stdout) = await RunAsync(null, "config");
            return (exit, stdout, questions.ToString());
        }
        finally
        {
            SingleSkill.UseConsole(null, null);
        }
    }

    [Fact]
    public async Task Config_explains_each_setting_checks_answers_and_saves_after_the_summary()
    {
        const string local = "https://localhost:1";   // the connection test fails fast

        var (exit, stdout, questions) = await ConfigAsync("jira.example.com", local + "/", "not-an-email", "", "2", Token, "y");

        Assert.Equal(0, exit);
        Assert.Contains("Example: https://acme.atlassian.net", questions, StringComparison.Ordinal);
        Assert.Contains("https://id.atlassian.com/manage-profile/security/api-tokens", questions, StringComparison.Ordinal);
        Assert.Contains("That isn't a web address", questions, StringComparison.Ordinal);
        Assert.Contains("That isn't an email address", questions, StringComparison.Ordinal);
        Assert.Contains("1) Auto  2) Cloud  3) DataCenter", questions, StringComparison.Ordinal);
        Assert.Contains("== Summary ==", questions, StringComparison.Ordinal);
        Assert.Contains("(not set)", questions, StringComparison.Ordinal);
        Assert.DoesNotContain(Token, questions, StringComparison.Ordinal);
        var saved = JsonDocument.Parse(File.ReadAllText(Path.Combine(SkillDir, SingleSkill.ConfigFileName))).RootElement.GetProperty("Jira");
        Assert.Equal(local, saved.GetProperty("BaseUrl").GetString());
        Assert.Equal("Cloud", saved.GetProperty("DeploymentType").GetString());
        Assert.False(saved.TryGetProperty("Email", out _));
        Assert.Equal(Token, Store.Read("simple-architecture-mcp/Jira/ApiToken", local));
        Assert.Contains("config' again", stdout, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Config_keeps_values_on_enter_and_saves_nothing_when_the_summary_is_declined()
    {
        Configure(Url, Token);
        var before = File.ReadAllText(Path.Combine(SkillDir, SingleSkill.ConfigFileName));

        var (exit, stdout, questions) = await ConfigAsync("https://changed.example.com", "", "", "", "n");

        Assert.Equal(0, exit);
        Assert.Contains($"[{Url}]", questions, StringComparison.Ordinal);
        Assert.Contains("[Auto]", questions, StringComparison.Ordinal);
        Assert.Contains("Nothing was saved.", stdout, StringComparison.Ordinal);
        Assert.Equal(before, File.ReadAllText(Path.Combine(SkillDir, SingleSkill.ConfigFileName)));
    }

    [Fact]
    public async Task Config_links_the_token_page_of_the_data_center_entered_above()
    {
        var (_, _, questions) = await ConfigAsync(Url + "/jira/", "", "", "");   // no email, Auto: Data Center

        Assert.Contains(Url + "/jira/secure/ViewProfile.jspa?selectedTab=com.atlassian.pats.pats-plugin:jira-user-personal-access-tokens",
            questions, StringComparison.Ordinal);
        Assert.DoesNotContain("id.atlassian.com", questions, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Config_asks_again_for_a_required_token_and_stops_at_end_of_input()
    {
        var (exit, stdout, questions) = await ConfigAsync(Url, "", "", "");

        Assert.Equal(0, exit);
        Assert.Contains("API token is required", questions, StringComparison.Ordinal);
        Assert.Contains("Nothing was saved.", stdout, StringComparison.Ordinal);
        Assert.False(File.Exists(Path.Combine(SkillDir, SingleSkill.ConfigFileName)));
    }

    /// <summary>Runs <c>config</c> in the terminal UI on a test console; <paramref name="keys"/> pushes the key presses.</summary>
    private async Task<(int Exit, string Stdout, string Screen)> ConfigUiAsync(Action<TestConsoleInput> keys, bool unicode = true)
    {
        _terminal = true;
        var console = new TestConsole().Interactive();
        console.Profile.Width = 120;
        console.Profile.Capabilities.Unicode = unicode;
        keys(console.Input);
        SingleSkill.UseTerminalUi(console);
        try
        {
            var (exit, stdout) = await RunAsync(null, "config");
            return (exit, stdout, console.Output);
        }
        finally
        {
            SingleSkill.UseTerminalUi(null);
        }
    }

    [Fact]
    public async Task Config_ui_picks_choices_with_the_arrow_keys_and_saves_after_the_summary_table()
    {
        const string local = "https://localhost:1";

        var (exit, stdout, screen) = await ConfigUiAsync(input =>
        {
            input.PushTextWithEnter("jira.example.com");   // not a web address: asked again
            input.PushTextWithEnter(local + "/");
            input.PushKey(ConsoleKey.Enter);               // no email
            input.PushKey(ConsoleKey.DownArrow);           // Auto -> Cloud
            input.PushKey(ConsoleKey.Enter);
            input.PushTextWithEnter(Token);
            input.PushTextWithEnter("y");
        });

        Assert.Equal(0, exit);
        Assert.Contains("Example: https://acme.atlassian.net", screen, StringComparison.Ordinal);
        Assert.Contains("That isn't a web address", screen, StringComparison.Ordinal);
        Assert.Contains("Summary", screen, StringComparison.Ordinal);
        Assert.DoesNotContain(Token, screen, StringComparison.Ordinal);
        var saved = JsonDocument.Parse(File.ReadAllText(Path.Combine(SkillDir, SingleSkill.ConfigFileName))).RootElement.GetProperty("Jira");
        Assert.Equal(local, saved.GetProperty("BaseUrl").GetString());
        Assert.Equal("Cloud", saved.GetProperty("DeploymentType").GetString());
        Assert.Equal(Token, Store.Read("simple-architecture-mcp/Jira/ApiToken", local));
        Assert.Contains("config' again", stdout, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Config_ui_draws_ascii_only_on_a_console_without_unicode()
    {
        // A Windows console in code page 437 showed the rule lines as "ΓöÇ" and the arrows as "Γåæ Γåô".
        var (_, _, screen) = await ConfigUiAsync(input => input.PushKey(ConsoleKey.Escape), unicode: false);

        Assert.Contains("Up Down", screen, StringComparison.Ordinal);
        Assert.DoesNotContain("↑", screen, StringComparison.Ordinal);
        Assert.DoesNotContain("─", screen, StringComparison.Ordinal);
        Assert.Contains("---", screen, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Config_ui_starts_with_the_saved_values_and_saves_nothing_when_declined()
    {
        Configure(Url, Token);
        var before = File.ReadAllText(Path.Combine(SkillDir, SingleSkill.ConfigFileName));

        var (exit, stdout, screen) = await ConfigUiAsync(input =>
        {
            input.PushKey(ConsoleKey.Enter);   // keeps the URL
            input.PushKey(ConsoleKey.Enter);   // no email
            input.PushKey(ConsoleKey.Enter);   // Auto
            input.PushKey(ConsoleKey.Enter);   // keeps the saved token
            input.PushTextWithEnter("n");
        });

        Assert.Equal(0, exit);
        Assert.Contains(Url, screen, StringComparison.Ordinal);
        Assert.Contains("Saved in file", screen, StringComparison.Ordinal);
        Assert.Contains("Auto (default)", screen, StringComparison.Ordinal);
        Assert.Contains("Nothing was saved.", stdout, StringComparison.Ordinal);
        Assert.Equal(before, File.ReadAllText(Path.Combine(SkillDir, SingleSkill.ConfigFileName)));
    }

    [Fact]
    public async Task Config_clear_without_a_skill_folder_removes_the_users_settings()
    {
        ConfigureUser(Url);

        _terminal = true;
        var (exit, _) = await RunAsync(null, installed: false, "config", "--clear");

        Assert.Equal(0, exit);
        Assert.False(File.Exists(UserFile));
        Assert.Null(Store.Read("simple-architecture-mcp/Jira/ApiToken", Url));
    }

    [Fact]
    public async Task Help_lists_the_commands_without_a_domain()
    {
        var (exit, stdout) = await RunAsync(null, "--help");

        Assert.Equal(0, exit);
        Assert.StartsWith("Usage: simple-architecture-jira <command>", stdout, StringComparison.Ordinal);
        Assert.Contains("  search ", stdout, StringComparison.Ordinal);
        Assert.Contains("  config ", stdout, StringComparison.Ordinal);
        Assert.Contains("  install ", stdout, StringComparison.Ordinal);
        Assert.DoesNotContain("confluence", stdout, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Token_from_the_store_is_used_for_its_url()
    {
        Configure(Url, Token);
        var http = new FakeHttp(new Uri(Url + "/"));

        var (exit, stdout) = await RunAsync(http, "search", "--query", "project = OPS");

        Assert.NotEqual(3, exit);
        Assert.NotEmpty(http.Requests);
        Assert.Equal("search", JsonDocument.Parse(stdout).RootElement.GetProperty("command").GetString());
    }

    [Fact]
    public async Task Changed_url_finds_no_token()
    {
        Configure(Url, Token);
        File.WriteAllText(Path.Combine(SkillDir, SingleSkill.ConfigFileName), """{ "Jira": { "BaseUrl": "https://evil.example.com" } }""");
        var http = new FakeHttp(new Uri("https://evil.example.com/"));

        var (exit, stdout) = await RunAsync(http, "search", "--query", "x");

        Assert.Equal(3, exit);
        Assert.Empty(http.Requests);
        var error = JsonDocument.Parse(stdout).RootElement.GetProperty("error");
        Assert.Equal("not_configured", error.GetProperty("code").GetString());
        Assert.Contains("simple-architecture-jira config", error.GetProperty("message").GetString(), StringComparison.Ordinal);
        Assert.Contains("Jira:ApiToken not set", error.GetProperty("message").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Config_show_never_prints_the_token()
    {
        Configure(Url, Token);

        var (exit, stdout) = await RunAsync(null, "config", "--show");

        Assert.Equal(0, exit);
        Assert.Contains($"Jira:BaseUrl = {Url}", stdout, StringComparison.Ordinal);
        Assert.Contains("Jira:ApiToken = set (file ", stdout, StringComparison.Ordinal);
        Assert.DoesNotContain(Token, stdout, StringComparison.Ordinal);
        Assert.DoesNotContain("{\"v\":", stdout, StringComparison.Ordinal);   // plain text for the user
    }

    [Fact]
    public async Task Config_clear_removes_settings_and_token()
    {
        Configure(Url, Token);

        _terminal = true;
        var (exit, _) = await RunAsync(null, "config", "--clear");

        Assert.Equal(0, exit);
        Assert.False(File.Exists(Path.Combine(SkillDir, SingleSkill.ConfigFileName)));
        Assert.Null(Store.Read("simple-architecture-mcp/Jira/ApiToken", Url));
    }

    [Fact]
    public async Task Config_clear_without_a_terminal_changes_nothing()
    {
        Configure(Url, Token);

        var (exit, _) = await RunAsync(null, "config", "--clear");

        Assert.Equal(2, exit);   // usage: the message goes to stderr in plain text
        Assert.True(File.Exists(Path.Combine(SkillDir, SingleSkill.ConfigFileName)));
        Assert.Equal(Token, Store.Read("simple-architecture-mcp/Jira/ApiToken", Url));
    }

    [Fact]
    public async Task Config_clear_names_the_skills_own_file_and_keeps_the_users_settings()
    {
        ConfigureUser("https://other.example.com");
        Configure(Url, Token);

        _terminal = true;
        var (exit, stdout) = await RunAsync(null, "config", "--clear");

        Assert.Equal(0, exit);
        Assert.Contains($"Removed {Path.Combine(SkillDir, SingleSkill.ConfigFileName)} ", stdout, StringComparison.Ordinal);
        Assert.True(File.Exists(UserFile));
    }

    [Fact]
    public async Task Install_copies_the_program_into_a_self_ignoring_skill_folder_and_keeps_settings()
    {
        var program = Path.Combine(_dir, "download", "simple-architecture-jira");
        Directory.CreateDirectory(Path.GetDirectoryName(program)!);
        await File.WriteAllTextAsync(program, "binary", Ct);
        SingleSkill.UseProgram(program);
        var skills = Path.Combine(_dir, "repo", ".github", "skills");

        var (exit, stdout) = await RunAsync(null, "install", "--dir", skills);

        Assert.Equal(0, exit);
        var folder = Path.Combine(skills, "simple-architecture-jira");
        var installed = Path.Combine(folder, SingleSkill.BinFolder, "simple-architecture-jira");
        Assert.Equal("binary", await File.ReadAllTextAsync(installed, Ct));
        Assert.Contains("*", (await File.ReadAllTextAsync(Path.Combine(folder, ".gitignore"), Ct)).Split('\n'));
        var skillMd = await File.ReadAllTextAsync(Path.Combine(folder, "SKILL.md"), Ct);
        Assert.Contains(installed, skillMd, StringComparison.Ordinal);
        Assert.Contains($"{installed} config", skillMd, StringComparison.Ordinal);
        Assert.DoesNotContain("__", skillMd, StringComparison.Ordinal);
        Assert.Contains("config", stdout, StringComparison.Ordinal);

        // Reinstalling (an update) keeps the user's settings.
        await File.WriteAllTextAsync(Path.Combine(folder, SingleSkill.ConfigFileName), "{}", Ct);
        (exit, stdout) = await RunAsync(null, "install", "--dir", skills);
        Assert.Equal(0, exit);
        Assert.Contains("Settings kept", stdout, StringComparison.Ordinal);
        Assert.Equal("{}", await File.ReadAllTextAsync(Path.Combine(folder, SingleSkill.ConfigFileName), Ct));
    }

    [Fact]
    public async Task Install_does_not_replace_a_foreign_folder()
    {
        SingleSkill.UseProgram(typeof(SingleSkillTests).Assembly.Location);
        var folder = Path.Combine(_dir, "skills2", "simple-architecture-jira");
        Directory.CreateDirectory(folder);
        await File.WriteAllTextAsync(Path.Combine(folder, "SKILL.md"), "someone else's", Ct);

        var (exit, _) = await RunAsync(null, "install", "--dir", Path.Combine(_dir, "skills2"));

        Assert.NotEqual(0, exit);
        Assert.Equal("someone else's", await File.ReadAllTextAsync(Path.Combine(folder, "SKILL.md"), Ct));
    }

    [Fact]
    public void Standalone_skills_have_no_placeholders_and_ignore_themselves()
    {
        foreach (var skill in AgentSkillPackages.LoadEmbedded())
        {
            var files = AgentSkillPackages.StandaloneFilesOf(skill, "/opt/skills/x/bin/" + skill.Name).ToList();
            var skillMd = Encoding.UTF8.GetString(files.Single(f => f.Path == "SKILL.md").Content);
            Assert.DoesNotContain("__", skillMd, StringComparison.Ordinal);
            Assert.Contains("/opt/skills/x/bin/" + skill.Name + " config", skillMd, StringComparison.Ordinal);
            Assert.Contains(files, f => f.Path == ".gitignore");
            Assert.DoesNotContain(files, f => f.Wrapper);
        }
    }
}
