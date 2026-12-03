namespace SimpleArchitectureMcp.Server.Core.Tools;

/// <summary>
/// Progress of a long operation (a tree or space export): <paramref name="Done"/> of <paramref name="Total"/> items, 0 while
/// the work is still being planned. The MCP server sends it as progress notifications when the client asks for them; the
/// command line shows it only in a terminal (see <see cref="Cli.TerminalProgress"/>), never to an agent.
/// </summary>
public readonly record struct WorkProgress(int Done, int Total, string Message);
