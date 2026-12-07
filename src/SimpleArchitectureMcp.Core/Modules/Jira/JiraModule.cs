using System.Text.Json;
using SimpleArchitectureMcp.Server.Core.Http;
using SimpleArchitectureMcp.Server.Core.Modules;

namespace SimpleArchitectureMcp.Server.Modules.Jira;

public static class JiraModule
{
    public const string Name = "jira";
    public const string HttpClientName = "jira";
    public const string ToolPrefix = "jira_";

    /// <summary>
    /// Registers the Jira slice. Its tools are only listed while <c>Jira:BaseUrl</c> and <c>Jira:ApiToken</c> are
    /// configured (see <see cref="ModuleToolGate"/>), so an unconfigured module adds zero schema tokens.
    /// Settings can be changed at runtime through the settings page.
    /// </summary>
    public static IServiceCollection AddJiraServices(this IServiceCollection services, IConfiguration configuration)
    {
        var timeout = int.TryParse(configuration["Jira:TimeoutSeconds"], out var t) ? t : 30;

        services.AddModuleHttpClient(HttpClientName, TimeSpan.FromSeconds(Math.Clamp(timeout, 5, 300)));
        services.AddSingleton(sp => new JiraConnection(configuration, sp.GetRequiredService<IHttpClientFactory>()));
        services.AddSingleton(sp =>
        {
            var connection = sp.GetRequiredService<JiraConnection>();
            return new JiraService(() => connection.Adapter);
        });

        ModuleRegistry.From(services).Add(new ModuleDescriptor
        {
            Name = Name,
            Title = "Jira",
            Section = JiraOptions.SectionName,
            ToolPrefix = ToolPrefix,
            Settings =
            [
                new("BaseUrl", "Base URL", "url", Required: true,
                    Help: "The address of your Jira site, as you open it in the browser. · Cloud: https://your-site.atlassian.net · Data Center: https://host/context-path",
                    Example: "https://acme.atlassian.net"),
                new("Email", "Email", "email",
                    Help: "Cloud: the email address you sign in to Atlassian with (needed together with the API token). · Data Center: leave empty.",
                    Example: "jane.doe@acme.com"),
                new("ApiToken", "API token", "secret", Required: true,
                    Help: "Cloud: an API token, created at https://id.atlassian.com/manage-profile/security/api-tokens · Data Center: a personal access token (your profile picture > Profile > Personal Access Tokens)."),
                new("DeploymentType", "Deployment", "select", Options: ["Auto", "Cloud", "DataCenter"],
                    Help: "Auto: Cloud for *.atlassian.net or when an email is set, otherwise Data Center.", Default: "Auto"),
            ],
            SettingHelp = (section, setting) => setting.Key == "ApiToken"
                ? AtlassianTokenHelp.For(section, "/secure/ViewProfile.jspa?selectedTab=com.atlassian.pats.pats-plugin:jira-user-personal-access-tokens")
                : null,
            Status = sp =>
            {
                var state = sp.GetRequiredService<JiraConnection>().Current;
                return new ModuleStatus(state.Adapter is not null, state.Message);
            },
            Conversions =
            [
                new("issue-md", "Issue → Markdown (.md)", "text", "Issue key or URL, e.g. ABC-123", null,
                    (sp, input, ct) => sp.GetRequiredService<JiraService>().DownloadIssueAsync(input.Text!, ct)),
            ],
            Test = async (sp, ct) =>
            {
                var api = sp.GetRequiredService<JiraConnection>().Adapter;
                var me = await api.GetMyselfAsync(ct).ConfigureAwait(false);
                return $"Connected to Jira {api.DeploymentType} as {me.DisplayName ?? me.Name ?? me.AccountId}.";
            },
        });

        return services;
    }

    internal static IJiraApiAdapter CreateAdapter(JiraDeploymentType deployment, IHttpClientFactory factory, JiraOptions options) =>
        deployment == JiraDeploymentType.Cloud
            ? new CloudJiraAdapter(factory, options)
            : new DataCenterJiraAdapter(factory, options);
}
