using SimpleArchitectureMcp.Server.Core.Tools;

namespace SimpleArchitectureMcp.Server.Core.Cli;

/// <summary>
/// One status line on stderr, rewritten in place (<c>[12/80] Page title</c>) and cleared at the end. Only used when stderr
/// is a terminal: an agent runs the command with redirected output and gets no progress text, so it costs no tokens.
/// </summary>
internal sealed class TerminalProgress(TextWriter stderr) : IProgress<WorkProgress>
{
    private static readonly TimeSpan Interval = TimeSpan.FromMilliseconds(100);
    private readonly Lock _gate = new();
    private DateTime _last = DateTime.MinValue;
    private bool _shown;

    /// <summary>A terminal progress line, or null when stderr is redirected (an agent, a pipe, a file).</summary>
    public static TerminalProgress? ForConsole(TextWriter stderr) => Console.IsErrorRedirected ? null : new TerminalProgress(stderr);

    public void Report(WorkProgress value)
    {
        lock (_gate)
        {
            var now = DateTime.UtcNow;
            if (now - _last < Interval && value.Done < value.Total)
            {
                return;
            }

            _last = now;
            var text = value.Done > 0 ? $"[{value.Done}/{value.Total}] {value.Message}" : value.Message;
            var width = Math.Max(20, SafeWidth() - 1);
            stderr.Write("\r\u001b[2K" + (text.Length > width ? Shorten(text, width) : text));
            stderr.Flush();
            _shown = true;
        }
    }

    private static string Shorten(string text, int width)
    {
        var ellipsis = ConsoleText.Pick("…", "...");
        return text[..(width - ellipsis.Length)] + ellipsis;
    }

    /// <summary>Removes the line before the result is printed.</summary>
    public void Clear()
    {
        lock (_gate)
        {
            if (_shown)
            {
                stderr.Write("\r\u001b[2K");
                stderr.Flush();
                _shown = false;
            }
        }
    }

    private static int SafeWidth()
    {
        try
        {
            return Console.WindowWidth > 0 ? Console.WindowWidth : 80;
        }
        catch (IOException)
        {
            return 80;
        }
    }
}
