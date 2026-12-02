using System.Runtime.CompilerServices;
using SimpleArchitectureMcp.Server.Core.Cli;

namespace SimpleArchitectureMcp.Tests;

internal static class TestSetup
{
    /// <summary>The Skill CLI tests run the full program's CLI (every module), as <c>simple-architecture-mcp skill</c> does.</summary>
    [ModuleInitializer]
    internal static void Init() => SkillCli.Host = SkillHost.All;
}
