using System.Text;
using SimpleArchitectureMcp.Server.Core.Modules;

namespace SimpleArchitectureMcp.Server.Core.Cli;

/// <summary>The questions of <c>config</c>: the terminal UI (<see cref="SpectreConfigPrompt"/>) or plain lines (<see cref="ConfigPrompt"/>).</summary>
internal interface IConfigUi
{
    /// <summary>Whether Ctrl+C reaches the prompts through the cancellation token (else it must end the program).</summary>
    bool ObservesCancellation { get; }

    void Intro(string self, string file, string store);

    void Section(string title, int index, int count);

    /// <summary>Asks for a value that isn't a token. Returns the new value, or null when it is (or stays) empty.</summary>
    Task<string?> AskAsync(ModuleSetting setting, string? current, CancellationToken ct);

    /// <summary>Asks for a token without showing it. Returns the new token, or null to keep the saved one (<paramref name="saved"/> says where) or leave it unset.</summary>
    Task<string?> AskSecretAsync(ModuleSetting setting, string? saved, CancellationToken ct);

    void Summary(IReadOnlyList<(string Title, List<(string Label, string Value)> Rows)> modules);

    Task<bool> ConfirmAsync(string question, CancellationToken ct);

    /// <summary>A line of progress (saving, testing).</summary>
    void Note(string text);

    /// <summary>The user stopped (Ctrl+C or end of input).</summary>
    void Stopped();
}

/// <summary>
/// Plain-line questions of <c>config</c> (<c>--plain</c>, or a terminal without cursor control), for a person at a
/// terminal: each setting is explained (what it is, an example, where
/// to get a token, whether it's optional, its default) before it is asked, answers are checked (web addresses, emails,
/// choices, required values) and asked again when they don't fit, and tokens are read without showing them.
/// Everything goes to <see cref="Output"/> (stderr), never to stdout.
/// </summary>
internal sealed class ConfigPrompt(TextReader input, TextWriter output, bool console) : IConfigUi
{
    public bool ObservesCancellation => false;

    public Task<string?> AskAsync(ModuleSetting setting, string? current, CancellationToken ct) => Task.FromResult(Ask(setting, current));

    public Task<string?> AskSecretAsync(ModuleSetting setting, string? saved, CancellationToken ct) => Task.FromResult(AskSecret(setting, saved));

    public Task<bool> ConfirmAsync(string question, CancellationToken ct) => Task.FromResult(Confirm(question));

    public void Summary(IReadOnlyList<(string Title, List<(string Label, string Value)> Rows)> modules)
    {
        output.WriteLine();
        output.WriteLine("== Summary ==");
        var width = modules.SelectMany(m => m.Rows).Select(r => r.Label.Length).DefaultIfEmpty(0).Max();
        foreach (var (title, rows) in modules)
        {
            output.WriteLine($"  {title}");
            foreach (var (label, value) in rows)
            {
                output.WriteLine($"    {label.PadRight(width)}  {value}");
            }
        }

        output.WriteLine();
    }

    public void Note(string text) => output.WriteLine(text);

    public void Stopped()
    {
        output.WriteLine();
        output.WriteLine("Stopped. Nothing was saved.");
    }

    /// <summary>The user pressed Ctrl+D / Ctrl+Z (end of input): stop without saving.</summary>
    internal sealed class StoppedException() : OperationCanceledException("Stopped. Nothing was saved.");

    public TextWriter Output => output;

    /// <summary>The introduction: how to answer, where the answers go.</summary>
    public void Intro(string self, string file, string store)
    {
        output.WriteLine($"{self} config");
        output.WriteLine();
        output.WriteLine("Answer each question and press Enter:");
        output.WriteLine("  Enter alone   keeps the value shown in [brackets]");
        output.WriteLine("  -             clears an optional value");
        output.WriteLine("  Ctrl+C        stops without saving anything");
        output.WriteLine($"Settings are saved in {file}.");
        output.WriteLine($"Tokens are kept apart from them, in {store}.");
    }

    public void Section(string title, int index, int count)
    {
        output.WriteLine();
        output.WriteLine(count > 1 ? $"== {title} ({index} of {count}) ==" : $"== {title} ==");
    }

    /// <summary>Asks for a value that isn't a token. Returns the new value, or null when it is (or stays) empty.</summary>
    public string? Ask(ModuleSetting setting, string? current)
    {
        Describe(setting);
        var options = setting.Options ?? [];
        if (options.Count > 0)
        {
            output.WriteLine("    Choices: " + string.Join("  ", options.Select((o, i) => $"{i + 1}) {o}")));
        }

        while (true)
        {
            output.Write($"  > {setting.Label}{Bracket(current, setting.Default)}: ");
            var line = ReadLine().Trim();
            if (line.Length == 0)
            {
                if (string.IsNullOrEmpty(current) && setting.Required)
                {
                    Problem($"{setting.Label} is required{(setting.Example is { } e ? $", for example {e}" : "")}.");
                    continue;
                }

                return current;
            }

            if (line == "-")
            {
                if (setting.Required)
                {
                    Problem($"{setting.Label} is required and can't be cleared.");
                    continue;
                }

                return null;
            }

            if (options.Count > 0)
            {
                var choice = int.TryParse(line, out var n) && n >= 1 && n <= options.Count
                    ? options[n - 1]
                    : options.FirstOrDefault(o => o.Equals(line, StringComparison.OrdinalIgnoreCase));
                if (choice is null)
                {
                    Problem($"Type one of {string.Join(", ", options)}, or its number (1-{options.Count}).");
                    continue;
                }

                return choice;
            }

            if (Check(setting, line) is { } problem)
            {
                Problem(problem);
                continue;
            }

            return setting.Kind == "url" ? line.TrimEnd('/') : line;
        }
    }

    /// <summary>
    /// Asks for a token without showing it (a * per character). Returns the new token, or null to keep what is saved
    /// (<paramref name="saved"/> says where), or to leave an optional token unset.
    /// </summary>
    public string? AskSecret(ModuleSetting setting, string? saved)
    {
        Describe(setting);
        output.WriteLine("    The token stays hidden while you type or paste it (* per character).");
        while (true)
        {
            output.Write($"  > {setting.Label}{(saved is null ? "" : $" [{saved}; Enter keeps it]")}: ");
            var value = ReadSecret().Trim();
            if (value.Length > 0)
            {
                return value;
            }

            if (saved is null && setting.Required)
            {
                Problem($"{setting.Label} is required. Paste it and press Enter, or press Ctrl+C to stop.");
                continue;
            }

            return null;
        }
    }

    /// <summary>Asks yes or no; Enter means <paramref name="yes"/>.</summary>
    public bool Confirm(string question, bool yes = true)
    {
        while (true)
        {
            output.Write($"{question} [{(yes ? "Y/n" : "y/N")}]: ");
            var line = ReadLine().Trim().ToLowerInvariant();
            if (line.Length == 0)
            {
                return yes;
            }

            if (line is "y" or "yes")
            {
                return true;
            }

            if (line is "n" or "no")
            {
                return false;
            }

            Problem("Type y or n.");
        }
    }

    /// <summary>What the setting is, then an example or its default. Lines are indented under the name.</summary>
    private void Describe(ModuleSetting setting)
    {
        output.WriteLine();
        var tag = setting.Required ? "required" : setting.Default is { } d ? $"optional, default {d}" : "optional";
        output.WriteLine($"  {setting.Label} ({tag})");
        if (setting.Help is { Length: > 0 } help)
        {
            foreach (var part in help.Split(" · "))
            {
                output.WriteLine("    " + part);
            }
        }

        if (setting.Example is { } example)
        {
            output.WriteLine($"    Example: {example}");
        }
    }

    private static string Bracket(string? current, string? fallback) =>
        !string.IsNullOrEmpty(current) ? $" [{current}]" : fallback is not null ? $" [{fallback}]" : string.Empty;

    /// <summary>Why the answer doesn't fit the setting's kind, or null when it does.</summary>
    internal static string? Check(ModuleSetting setting, string value)
    {
        switch (setting.Kind)
        {
            case "url":
                if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) || uri.Scheme is not ("https" or "http") || string.IsNullOrEmpty(uri.Host))
                {
                    return $"That isn't a web address. Start it with https://{(setting.Example is { } e ? $", like {e}" : "")}.";
                }

                return null;
            case "email":
                var at = value.IndexOf('@', StringComparison.Ordinal);
                return at <= 0 || at == value.Length - 1 || value.Any(char.IsWhiteSpace)
                    ? $"That isn't an email address{(setting.Example is { } x ? $", like {x}" : "")}."
                    : null;
            default:
                return null;
        }
    }

    private void Problem(string message) => output.WriteLine($"    ! {message}");

    private string ReadLine() => input.ReadLine() ?? throw new StoppedException();

    /// <summary>Reads a token: hidden at a real console, a plain line otherwise (tests).</summary>
    private string ReadSecret()
    {
        if (!console)
        {
            var line = ReadLine();
            output.WriteLine(new string('*', line.Trim().Length));
            return line;
        }

        var value = new StringBuilder();
        while (true)
        {
            var key = Console.ReadKey(intercept: true);
            if (key.Key == ConsoleKey.Enter)
            {
                output.WriteLine();
                return value.ToString();
            }

            if (key.Key == ConsoleKey.Backspace)
            {
                if (value.Length > 0)
                {
                    value.Length--;
                    output.Write("\b \b");
                }

                continue;
            }

            if (!char.IsControl(key.KeyChar))
            {
                value.Append(key.KeyChar);
                output.Write('*');
            }
        }
    }
}
