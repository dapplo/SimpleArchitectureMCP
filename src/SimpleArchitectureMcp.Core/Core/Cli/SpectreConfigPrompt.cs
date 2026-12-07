using System.Text.RegularExpressions;
using SimpleArchitectureMcp.Server.Core.Modules;
using Spectre.Console;

namespace SimpleArchitectureMcp.Server.Core.Cli;

/// <summary>
/// The terminal UI of <c>config</c> (Spectre.Console, on stderr): each setting is explained first, text fields start
/// with the saved value to edit, choices are picked with the arrow keys, tokens show as <c>*</c>, and a table sums
/// everything up before it is saved. Ctrl+C cancels a prompt through the token. Works in Windows Terminal, the
/// Windows console, macOS Terminal/iTerm and Linux terminals; without cursor control <c>config</c> uses
/// <see cref="ConfigPrompt"/> instead.
/// </summary>
internal sealed partial class SpectreConfigPrompt(IAnsiConsole console) : IConfigUi
{
    public bool ObservesCancellation => true;

    /// <summary>Whether this console can show the UI: a terminal that takes keys and moves the cursor.</summary>
    public static bool Supported(IAnsiConsole console) =>
        console.Profile.Capabilities.Interactive && console.Profile.Capabilities.Ansi;

    /// <summary>The UI on stderr (stdout is for the result only).</summary>
    public static IAnsiConsole CreateConsole()
    {
        var console = AnsiConsole.Create(new AnsiConsoleSettings
        {
            Out = new PromptOutput(new AnsiConsoleOutput(Console.Error)),
            Ansi = AnsiSupport.Detect,
            ColorSystem = ColorSystemSupport.Detect,
            Interactive = InteractionSupport.Detect,
        });

        // Spectre judges Unicode by the writer's encoding (always UTF-8 here), not by what the console shows: a Windows
        // console that could not be switched to UTF-8 gets ASCII rules and borders instead of mojibake.
        if (!ConsoleText.Unicode)
        {
            console.Profile.Capabilities.Unicode = false;
        }

        return console;
    }

    public void Intro(string self, string file, string store)
    {
        console.Write(Line($"[bold]{Markup.Escape(self)} config[/]"));
        var grid = new Grid().AddColumn(new GridColumn().NoWrap().PadRight(2)).AddColumn();
        grid.AddRow("[bold]Enter[/]", "accepts the value shown (edit it first with the arrow keys and Backspace)");
        grid.AddRow("[bold]-[/]", "clears an optional value");
        grid.AddRow(console.Profile.Capabilities.Unicode ? "[bold]↑ ↓[/]" : "[bold]Up Down[/]", "pick a choice");
        grid.AddRow("[bold]Ctrl+C[/]", "stops without saving anything");
        console.Write(grid);
        console.MarkupLine($"[dim]Settings are saved in {Markup.Escape(file)}.[/]");
        console.MarkupLine($"[dim]Tokens are kept apart from them, in {Markup.Escape(store)}.[/]");
    }

    public void Section(string title, int index, int count)
    {
        console.WriteLine();
        console.Write(Line(count > 1 ? $"[bold]{Markup.Escape(title)}[/] [dim]({index} of {count})[/]" : $"[bold]{Markup.Escape(title)}[/]")
            .RuleStyle("blue"));
    }

    /// <summary>A heading line; tables fall back to ASCII on their own, rules don't, so they get an ASCII border here.</summary>
    private Rule Line(string title)
    {
        var rule = new Rule(title).LeftJustified();
        if (!console.Profile.Capabilities.Unicode)
        {
            rule.Border = BoxBorder.Ascii;
        }

        return rule;
    }

    public async Task<string?> AskAsync(ModuleSetting setting, string? current, CancellationToken ct)
    {
        Describe(setting);
        var options = setting.Options ?? [];
        if (options.Count > 0)
        {
            var selected = options.FirstOrDefault(o => o.Equals(current ?? setting.Default, StringComparison.OrdinalIgnoreCase)) ?? options[0];
            var choice = await new SelectionPrompt<string>()
                .AddChoices(options)
                .DefaultValue(selected)
                .HighlightStyle(new Style(Color.Aqua))
                .ShowAsync(console, ct).ConfigureAwait(false);
            console.MarkupLine($"[bold]{Markup.Escape(setting.Label)}:[/] [aqua]{Markup.Escape(choice)}[/]");

            // Picking the default without a saved value keeps the file free of it.
            return string.IsNullOrEmpty(current) && choice == setting.Default ? null : choice;
        }

        var prompt = new TextPrompt<string>($"[bold]{Markup.Escape(setting.Label)}:[/]")
            .AllowEmpty()   // the validator explains why an empty answer doesn't do
            .Validate(value => Validate(setting, value, current));

        if (!string.IsNullOrEmpty(current))
        {
            prompt.DefaultValue(current).EditableDefaultValue(true).HideDefaultValue();
        }

        var line = (await prompt.ShowAsync(console, ct).ConfigureAwait(false)).Trim();
        if (line == "-")
        {
            return null;
        }

        if (line.Length == 0)
        {
            return string.IsNullOrEmpty(current) ? null : current;
        }

        return setting.Kind == "url" ? line.TrimEnd('/') : line;
    }

    public async Task<string?> AskSecretAsync(ModuleSetting setting, string? saved, CancellationToken ct)
    {
        Describe(setting);
        console.MarkupLine(saved is null
            ? "  [dim]Type or paste it; it shows as *.[/]"
            : $"  [dim]{Markup.Escape(saved)}. Enter keeps it; type or paste a new one to replace it.[/]");
        var prompt = new TextPrompt<string>($"[bold]{Markup.Escape(setting.Label)}:[/]").Secret('*').AllowEmpty()
            .Validate(v => string.IsNullOrWhiteSpace(v) && saved is null && setting.Required
                ? ValidationResult.Error($"  [red]{Markup.Escape(setting.Label)} is required. Paste it, or press Ctrl+C to stop.[/]")
                : ValidationResult.Success());

        var value = (await prompt.ShowAsync(console, ct).ConfigureAwait(false)).Trim();
        return value.Length > 0 ? value : null;
    }

    public void Summary(IReadOnlyList<(string Title, List<(string Label, string Value)> Rows)> modules)
    {
        console.WriteLine();
        var table = new Table().Border(TableBorder.Rounded).Title("[bold]Summary[/]")
            .AddColumn("[bold]Setting[/]").AddColumn("[bold]Value[/]");
        foreach (var (title, rows) in modules)
        {
            if (modules.Count > 1)
            {
                table.AddRow($"[blue]{Markup.Escape(title)}[/]", string.Empty);
            }

            foreach (var (label, value) in rows)
            {
                var shown = value.StartsWith("(not set)", StringComparison.Ordinal) || value.EndsWith("(default)", StringComparison.Ordinal)
                    ? $"[dim]{Markup.Escape(value)}[/]"
                    : value.StartsWith("new,", StringComparison.Ordinal) ? $"[green]{Markup.Escape(value)}[/]" : Markup.Escape(value);
                table.AddRow(Markup.Escape(label), shown);
            }
        }

        console.Write(table);
    }

    public Task<bool> ConfirmAsync(string question, CancellationToken ct) =>
        new ConfirmationPrompt($"[bold]{Markup.Escape(question)}[/]").ShowAsync(console, ct);

    public void Note(string text) => console.MarkupLine($"[dim]{Markup.Escape(text)}[/]");

    public void Stopped()
    {
        console.WriteLine();
        console.MarkupLine("[yellow]Stopped. Nothing was saved.[/]");
    }

    private void Describe(ModuleSetting setting)
    {
        console.WriteLine();
        var tag = setting.Required ? "[red](required)[/]" : setting.Default is { } d ? $"[dim](optional, default {Markup.Escape(d)})[/]" : "[dim](optional)[/]";
        console.MarkupLine($"[bold underline]{Markup.Escape(setting.Label)}[/] {tag}");
        if (setting.Help is { Length: > 0 } help)
        {
            foreach (var part in help.Split(" · "))
            {
                console.MarkupLine("  " + Linked(part));
            }
        }

        if (setting.Example is { } example)
        {
            console.MarkupLine($"  [dim]Example:[/] {Markup.Escape(example)}");
        }
    }

    /// <summary>Escapes the text and makes its web addresses clickable (terminals that support links).</summary>
    private static string Linked(string text)
    {
        var result = new System.Text.StringBuilder();
        var last = 0;
        foreach (Match m in Url().Matches(text))
        {
            result.Append(Markup.Escape(text[last..m.Index]));
            var url = m.Value.TrimEnd('.', ',', ')');
            result.Append($"[link={Markup.Escape(url)}][underline]{Markup.Escape(url)}[/][/]");
            last = m.Index + url.Length;
        }

        return result.Append(Markup.Escape(text[last..])).ToString();
    }

    private static ValidationResult Validate(ModuleSetting setting, string value, string? current)
    {
        var line = value.Trim();
        if (line == "-")
        {
            return setting.Required
                ? ValidationResult.Error($"  [red]{Markup.Escape(setting.Label)} is required and can't be cleared.[/]")
                : ValidationResult.Success();
        }

        if (line.Length == 0)
        {
            return setting.Required && string.IsNullOrEmpty(current)
                ? ValidationResult.Error($"  [red]{Markup.Escape(setting.Label)} is required{(setting.Example is { } e ? $", for example {Markup.Escape(e)}" : "")}.[/]")
                : ValidationResult.Success();
        }

        return ConfigPrompt.Check(setting, line) is { } problem
            ? ValidationResult.Error($"  [red]{Markup.Escape(problem)}[/]")
            : ValidationResult.Success();
    }

    [GeneratedRegex(@"https?://[^\s]+")]
    private static partial Regex Url();

    /// <summary>stderr as Spectre sees it (terminal, size), but written through at once so typing shows as it happens.</summary>
    private sealed class PromptOutput(AnsiConsoleOutput stderr) : IAnsiConsoleOutput
    {
        public TextWriter Writer { get; } = new FlushingWriter(stderr.Writer);
        public bool IsTerminal => stderr.IsTerminal;
        public int Width => stderr.Width;
        public int Height => stderr.Height;
        public void SetEncoding(System.Text.Encoding encoding) => stderr.SetEncoding(encoding);
    }
}
