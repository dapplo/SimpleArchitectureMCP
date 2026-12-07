namespace SimpleArchitectureMcp.Server.Modules;

/// <summary>
/// Where to create the token, for the base URL, email and deployment entered just before it in <c>config</c>: Cloud
/// gets the Atlassian account page, Data Center the token page of the user's own server.
/// </summary>
internal static class AtlassianTokenHelp
{
    public const string CloudTokenPage = "https://id.atlassian.com/manage-profile/security/api-tokens";

    /// <param name="section">The module's section so far (BaseUrl, Email, DeploymentType).</param>
    /// <param name="dataCenterPath">The token page under the base URL, e.g. <c>/plugins/personalaccesstokens/usertokens.action</c>.</param>
    public static string? For(IConfiguration section, string dataCenterPath)
    {
        if (!Uri.TryCreate(section["BaseUrl"]?.Trim(), UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
        {
            return null;
        }

        var deployment = section["DeploymentType"];
        var cloud = string.Equals(deployment, "Cloud", StringComparison.OrdinalIgnoreCase)
            || (!string.Equals(deployment, "DataCenter", StringComparison.OrdinalIgnoreCase)
                && (uri.Host.EndsWith(".atlassian.net", StringComparison.OrdinalIgnoreCase) || !string.IsNullOrWhiteSpace(section["Email"])));

        if (cloud)
        {
            return $"Cloud: create an API token at {CloudTokenPage} · Sign in there with your Atlassian account (the email above).";
        }

        var root = uri.GetLeftPart(UriPartial.Path).TrimEnd('/');
        return $"Data Center: create a personal access token at {root}{dataCenterPath} · (or: your profile picture > Profile > Personal Access Tokens)";
    }
}
