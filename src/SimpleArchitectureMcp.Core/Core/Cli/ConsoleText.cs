using System.Text;

namespace SimpleArchitectureMcp.Server.Core.Cli;

/// <summary>
/// The CLI writes UTF-8. A Windows console shows bytes in its own code page (437/850 in cmd by default), so box lines and
/// arrows came out as <c>ΓöÇ</c> / <c>Γåæ</c>. <see cref="UseUtf8"/> switches the console to UTF-8 for the run and puts the
/// old code pages back at the end, so the cmd window is left as it was. Pipes and files are not affected: an agent that
/// redirects the output gets the same UTF-8 bytes as before.
/// </summary>
internal static class ConsoleText
{
    /// <summary>
    /// Whether the terminal can show non-ASCII text such as <c>─ ↑ ↓ …</c>. True outside Windows (terminals there are
    /// UTF-8) and on Windows once the console was switched to UTF-8; false when that failed, and the UI then uses ASCII.
    /// </summary>
    public static bool Unicode { get; private set; } = !OperatingSystem.IsWindows();

    /// <summary>Switches a Windows console to UTF-8 output and input; dispose to restore the previous code pages.</summary>
    public static IDisposable UseUtf8()
    {
        if (!OperatingSystem.IsWindows())
        {
            return Restore.None;
        }

        if (Console.IsOutputRedirected && Console.IsErrorRedirected && Console.IsInputRedirected)
        {
            // No console to show anything on (an agent, a pipe): leave the code pages alone.
            return Restore.None;
        }

        Encoding? output = null, input = null;
        try
        {
            output = Console.OutputEncoding;
            input = Console.InputEncoding;
            var utf8 = new UTF8Encoding(false);
            if (output.CodePage != 65001)
            {
                Console.OutputEncoding = utf8;
            }

            if (input.CodePage != 65001)
            {
                Console.InputEncoding = utf8;
            }

            Unicode = Console.OutputEncoding.CodePage == 65001;
        }
        catch (Exception ex) when (ex is IOException or PlatformNotSupportedException or UnauthorizedAccessException)
        {
            Unicode = false;
        }

        return new Restore(output, input);
    }

    /// <summary><paramref name="unicode"/> when the terminal shows it, else <paramref name="ascii"/>.</summary>
    public static string Pick(string unicode, string ascii) => Unicode ? unicode : ascii;

    private sealed class Restore(Encoding? output, Encoding? input) : IDisposable
    {
        public static readonly Restore None = new(null, null);

        public void Dispose()
        {
            try
            {
                if (output is not null && Console.OutputEncoding.CodePage != output.CodePage)
                {
                    Console.OutputEncoding = output;
                }

                if (input is not null && Console.InputEncoding.CodePage != input.CodePage)
                {
                    Console.InputEncoding = input;
                }
            }
            catch (Exception ex) when (ex is IOException or PlatformNotSupportedException or UnauthorizedAccessException)
            {
                // Best effort: the window keeps UTF-8, which still shows text correctly.
            }
        }
    }
}
