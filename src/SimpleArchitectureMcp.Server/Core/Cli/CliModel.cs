using System.Globalization;
using System.Text;
using SimpleArchitectureMcp.Server.Core.Security;

namespace SimpleArchitectureMcp.Server.Core.Cli;

/// <summary>Kinds of command-line options.</summary>
public enum CliKind
{
    /// <summary>A single string.</summary>
    Text,

    /// <summary>A whole number.</summary>
    Int,

    /// <summary><c>--name</c> (true), <c>--name=false</c> or <c>--no-name</c>.</summary>
    Bool,

    /// <summary>Repeatable: <c>--label a --label b</c>.</summary>
    List,

    /// <summary>
    /// Long text (a page body, a description, a JSON model): <c>--name "text"</c>, <c>--name -</c> (stdin) or
    /// <c>--name-file path</c> (a UTF-8 file).
    /// </summary>
    LongText,
}

/// <summary>One option of a command. <paramref name="Name"/> is kebab-case without the leading dashes.</summary>
public sealed record CliOption(string Name, CliKind Kind, string Help, bool Required = false, string? Default = null,
    IReadOnlyList<string>? Choices = null);

/// <summary>A wrong command line. Exit code 2.</summary>
public sealed class CliUsageException(string message) : Exception(message);

/// <summary>
/// One Skill CLI command. It calls the same service method as the MCP tool <paramref name="Tool"/>, and is available
/// exactly when that tool would be listed (module configured, remote app present).
/// </summary>
/// <param name="Service">The remote side, for error messages ("Jira did not answer in time").</param>
/// <param name="IsWrite">Null for read-only commands; otherwise whether this invocation changes the remote system
/// (e.g. <c>transition-issue</c> only writes when <c>--transition</c> is given). Writes need <c>--confirm</c>.</param>
/// <param name="Preview">What an unconfirmed write would do; default: the command and its arguments.</param>
public sealed record CliCommand(
    string Domain,
    string Name,
    string Tool,
    string Service,
    string Summary,
    IReadOnlyList<CliOption> Options,
    Func<IServiceProvider, CliInvocation, CancellationToken, Task<string>> Run,
    Func<CliInvocation, bool>? IsWrite = null,
    Func<IServiceProvider, CliInvocation, CancellationToken, Task<string>>? Preview = null)
{
    public string FullName => $"{Domain} {Name}";
}

/// <summary>The parsed options of one command line.</summary>
public sealed class CliInvocation
{
    /// <summary>Largest text read from a file or stdin (a Confluence page in Markdown is far smaller).</summary>
    internal const long MaxTextBytes = 5 * 1024 * 1024;

    private readonly Dictionary<string, List<string>> _values;
    private readonly Dictionary<string, string> _files;
    private readonly Func<TextReader> _stdin;

    private CliInvocation(CliCommand command, Dictionary<string, List<string>> values, Dictionary<string, string> files, Func<TextReader> stdin)
    {
        Command = command;
        _values = values;
        _files = files;
        _stdin = stdin;
    }

    public CliCommand Command { get; }

    /// <summary>The options that were given, in the form they were given (for previews). Long text shows its length.</summary>
    public IEnumerable<(string Name, string Value)> Given()
    {
        foreach (var option in Command.Options)
        {
            if (_files.TryGetValue(option.Name, out var file))
            {
                yield return (option.Name + "-file", file);
            }
            else if (_values.TryGetValue(option.Name, out var list))
            {
                yield return (option.Name, option.Kind == CliKind.LongText && list[0] != "-"
                    ? $"({list[0].Length} characters)"
                    : option.Kind == CliKind.LongText ? "(stdin)" : string.Join(", ", list));
            }
        }
    }

    public string? Text(string name) => _values.TryGetValue(name, out var v) ? v[^1] : Find(name).Default;

    public string RequiredText(string name) => Text(name) ?? throw new CliUsageException($"--{name} is required.");

    public int Int(string name) => IntOrNull(name) ?? throw new CliUsageException($"--{name} is required.");

    public int? IntOrNull(string name)
    {
        var text = Text(name);
        if (text is null)
        {
            return null;
        }

        return int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n)
            ? n
            : throw new CliUsageException($"--{name} must be a whole number, not '{text}'.");
    }

    public long? LongOrNull(string name)
    {
        var text = Text(name);
        if (text is null)
        {
            return null;
        }

        return long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n)
            ? n
            : throw new CliUsageException($"--{name} must be a whole number, not '{text}'.");
    }

    public bool Bool(string name)
    {
        var text = Text(name);
        return text switch
        {
            null => false,
            _ when text.Equals("true", StringComparison.OrdinalIgnoreCase) || text == "1" || text.Equals("yes", StringComparison.OrdinalIgnoreCase) => true,
            _ when text.Equals("false", StringComparison.OrdinalIgnoreCase) || text == "0" || text.Equals("no", StringComparison.OrdinalIgnoreCase) => false,
            _ => throw new CliUsageException($"--{name} must be true or false, not '{text}'."),
        };
    }

    public string[]? List(string name) => _values.TryGetValue(name, out var v) ? [.. v] : null;

    /// <summary>Long text: the value itself, stdin for <c>-</c>, or the content of <c>--name-file</c>.</summary>
    public async Task<string?> LongTextAsync(string name, CancellationToken ct)
    {
        if (_files.TryGetValue(name, out var path))
        {
            var file = LocalFiles.ValidateUpload(path, MaxTextBytes, Size, $"--{name}-file");
            return await File.ReadAllTextAsync(file.FullName, Encoding.UTF8, ct).ConfigureAwait(false);
        }

        if (!_values.TryGetValue(name, out var values))
        {
            return null;
        }

        if (values[^1] != "-")
        {
            return values[^1];
        }

        var reader = _stdin();
        var buffer = new char[8192];
        var text = new StringBuilder();
        int read;
        while ((read = await reader.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
        {
            text.Append(buffer, 0, read);
            if (text.Length > MaxTextBytes)
            {
                throw new CliUsageException($"--{name} from stdin is larger than {MaxTextBytes / 1024 / 1024} MB.");
            }
        }

        return text.ToString();
    }

    public async Task<string> RequiredLongTextAsync(string name, CancellationToken ct) =>
        await LongTextAsync(name, ct).ConfigureAwait(false) ?? throw new CliUsageException($"--{name} or --{name}-file is required.");

    private static string Size(long bytes) => bytes >= 1024 * 1024 ? $"{bytes / 1024.0 / 1024:0.#} MB" : $"{bytes / 1024.0:0.#} KB";

    private CliOption Find(string name) => Command.Options.FirstOrDefault(o => o.Name == name)
        ?? throw new InvalidOperationException($"Command {Command.FullName} has no option --{name}.");

    /// <summary>
    /// Parses <c>--name value</c>, <c>--name=value</c>, bool flags (<c>--x</c>, <c>--x=false</c>, <c>--no-x</c>),
    /// repeated list options and <c>--name-file</c> for long text. Positional arguments and unknown options are errors,
    /// so a typo never silently changes what a write does.
    /// </summary>
    public static CliInvocation Parse(CliCommand command, IReadOnlyList<string> args, Func<TextReader> stdin)
    {
        var values = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        var files = new Dictionary<string, string>(StringComparer.Ordinal);
        for (var i = 0; i < args.Count; i++)
        {
            var arg = args[i];
            if (!arg.StartsWith("--", StringComparison.Ordinal) || arg.Length == 2)
            {
                throw new CliUsageException($"Unexpected argument '{arg}'. Options are written --name value; see '{command.FullName} --help'.");
            }

            var eq = arg.IndexOf('=', StringComparison.Ordinal);
            var name = (eq < 0 ? arg[2..] : arg[2..eq]).ToLowerInvariant();
            string? inline = eq < 0 ? null : arg[(eq + 1)..];

            var option = command.Options.FirstOrDefault(o => o.Name == name);
            var isFile = false;
            if (option is null && name.EndsWith("-file", StringComparison.Ordinal))
            {
                option = command.Options.FirstOrDefault(o => o.Kind == CliKind.LongText && o.Name == name[..^5]);
                isFile = option is not null;
            }

            if (option is null && name.StartsWith("no-", StringComparison.Ordinal) && inline is null)
            {
                option = command.Options.FirstOrDefault(o => o.Kind == CliKind.Bool && o.Name == name[3..]);
                if (option is not null)
                {
                    values[option.Name] = ["false"];
                    continue;
                }
            }

            if (option is null)
            {
                throw new CliUsageException($"Unknown option --{name} for '{command.FullName}'. Valid: {string.Join(", ", command.Options.Select(Describe))}.");
            }

            string value;
            if (inline is not null)
            {
                value = inline;
            }
            else if (option.Kind == CliKind.Bool)
            {
                value = "true";
            }
            else if (i + 1 < args.Count && (!args[i + 1].StartsWith("--", StringComparison.Ordinal) || args[i + 1] == "--"))
            {
                value = args[++i];
            }
            else
            {
                throw new CliUsageException($"--{name} needs a value.");
            }

            if (isFile)
            {
                files[option.Name] = value;
                values.Remove(option.Name);
                continue;
            }

            if (option.Choices is { } choices && !choices.Contains(value, StringComparer.OrdinalIgnoreCase))
            {
                throw new CliUsageException($"--{name} must be one of {string.Join(", ", choices)}, not '{value}'.");
            }

            if (option.Kind == CliKind.LongText)
            {
                files.Remove(option.Name);
            }

            if (option.Kind == CliKind.List && values.TryGetValue(option.Name, out var list))
            {
                list.Add(value);
            }
            else
            {
                values[option.Name] = [value];
            }
        }

        foreach (var option in command.Options.Where(o => o.Required))
        {
            if (!values.ContainsKey(option.Name) && !files.ContainsKey(option.Name))
            {
                throw new CliUsageException(option.Kind == CliKind.LongText
                    ? $"--{option.Name} or --{option.Name}-file is required for '{command.FullName}'."
                    : $"--{option.Name} is required for '{command.FullName}'.");
            }
        }

        return new CliInvocation(command, values, files, stdin);
    }

    private static string Describe(CliOption o) => o.Kind == CliKind.LongText ? $"--{o.Name}[-file]" : "--" + o.Name;
}
