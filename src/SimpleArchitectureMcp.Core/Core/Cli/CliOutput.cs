using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace SimpleArchitectureMcp.Server.Core.Cli;

/// <summary>The Skill CLI's process exit codes. Part of its public interface.</summary>
public static class CliExit
{
    public const int Ok = 0;
    public const int Internal = 1;
    public const int Usage = 2;
    public const int Unavailable = 3;
    public const int ConfirmationRequired = 4;
    public const int Remote = 5;
    public const int Cancelled = 130;
}

/// <summary>One CLI result: success (<see cref="Result"/>) or failure (<see cref="Code"/> and <see cref="Message"/>).</summary>
public sealed record CliResult(int Exit, string? Command, string? Result, string? Code = null, string? Message = null, string? Preview = null)
{
    public static CliResult Success(string? command, string result) => new(CliExit.Ok, command, result);

    public static CliResult Fail(int exit, string? command, string code, string message, string? preview = null) =>
        new(exit, command, null, code, message, preview);
}

/// <summary>
/// Writes results to stdout as one compact JSON object (default) or as the plain result text (<c>--output markdown</c>).
/// Everything passes the <see cref="SecretRedactor"/> first. The JSON envelope is versioned (<c>v</c>):
/// <code>{"v":1,"ok":true,"command":"jira search","result":"…"}</code>
/// <code>{"v":1,"ok":false,"command":"jira create-issue","error":{"code":"confirmation_required","message":"…"},"preview":"…"}</code>
/// </summary>
public static class CliOutput
{
    public const int Version = 1;

    private static readonly JsonWriterOptions Options = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public static void Write(Stream stdout, TextWriter stderr, CliResult result, bool markdown, SecretRedactor redactor)
    {
        if (markdown)
        {
            var text = result.Exit == CliExit.Ok ? result.Result : result.Preview;
            if (text is not null)
            {
                var bytes = Encoding.UTF8.GetBytes(redactor.Redact(text) + "\n");
                stdout.Write(bytes);
            }

            if (result.Exit != CliExit.Ok)
            {
                stderr.WriteLine($"error ({result.Code}): {result.Message}");
            }

            stdout.Flush();
            return;
        }

        using (var json = new Utf8JsonWriter(stdout, Options))
        {
            json.WriteStartObject();
            json.WriteNumber("v", Version);
            json.WriteBoolean("ok", result.Exit == CliExit.Ok);
            if (result.Command is not null)
            {
                json.WriteString("command", result.Command);
            }

            if (result.Exit == CliExit.Ok)
            {
                json.WriteString("result", redactor.Redact(result.Result ?? string.Empty));
            }
            else
            {
                json.WriteStartObject("error");
                json.WriteString("code", result.Code);
                json.WriteString("message", redactor.Redact(result.Message ?? string.Empty));
                json.WriteEndObject();
                if (result.Preview is not null)
                {
                    json.WriteString("preview", redactor.Redact(result.Preview));
                }
            }

            json.WriteEndObject();
        }

        stdout.WriteByte((byte)'\n');
        stdout.Flush();
    }
}

/// <summary>
/// Replaces configured secrets (tokens, API keys, and Basic credentials built from them) with <c>[redacted]</c>. The
/// services never put secrets in their output; this is the second line of defence for logs and error messages.
/// </summary>
public sealed class SecretRedactor
{
    public const string Mask = "[redacted]";

    private readonly string[] _secrets;

    public SecretRedactor(IEnumerable<string?> secrets) =>
        // Longest first, so a secret that contains another is masked as a whole. Very short values would mask ordinary text.
        _secrets = [.. secrets.Where(s => s is { Length: >= 6 }).Select(s => s!).Distinct(StringComparer.Ordinal).OrderByDescending(s => s.Length)];

    public static SecretRedactor None { get; } = new([]);

    public int Count => _secrets.Length;

    public string Redact(string text)
    {
        foreach (var secret in _secrets)
        {
            if (text.Contains(secret, StringComparison.Ordinal))
            {
                text = text.Replace(secret, Mask, StringComparison.Ordinal);
            }
        }

        return text;
    }

    /// <summary>The values of every <c>secret</c> setting of <paramref name="modules"/> plus <c>McpAuth:ApiKey</c>, and their Basic-auth forms.</summary>
    public static SecretRedactor From(IConfiguration config, IEnumerable<Modules.ModuleDescriptor> modules)
    {
        var secrets = new List<string?> { config["McpAuth:ApiKey"] };
        foreach (var module in modules)
        {
            var email = config[$"{module.Section}:Email"];
            foreach (var setting in module.Settings.Where(s => s.Kind == "secret"))
            {
                var value = config[$"{module.Section}:{setting.Key}"];
                secrets.Add(value);
                if (!string.IsNullOrEmpty(value) && !string.IsNullOrEmpty(email))
                {
                    secrets.Add(Convert.ToBase64String(Encoding.UTF8.GetBytes($"{email}:{value}")));
                }
            }
        }

        return new SecretRedactor(secrets);
    }
}

/// <summary>A line-buffered writer that redacts each line before passing it on (stderr, where logs go).</summary>
public sealed class RedactingWriter(TextWriter inner, Func<SecretRedactor> redactor) : TextWriter
{
    private readonly StringBuilder _line = new();

    public override Encoding Encoding => inner.Encoding;

    public override void Write(char value)
    {
        lock (_line)
        {
            _line.Append(value);
            if (value == '\n')
            {
                FlushLine();
            }
        }
    }

    public override void Write(string? value)
    {
        if (value is null)
        {
            return;
        }

        lock (_line)
        {
            _line.Append(value);
            if (value.Contains('\n'))
            {
                FlushLine();
            }
        }
    }

    public override void Write(char[] buffer, int index, int count) => Write(new string(buffer, index, count));

    public override void Flush()
    {
        lock (_line)
        {
            FlushLine();
            inner.Flush();
        }
    }

    private void FlushLine()
    {
        if (_line.Length == 0)
        {
            return;
        }

        inner.Write(redactor().Redact(_line.ToString()));
        _line.Clear();
        inner.Flush();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            Flush();
        }

        base.Dispose(disposing);
    }
}

/// <summary>
/// Passes every write on at once, for interactive prompts: <see cref="RedactingWriter"/> holds text until the end of the
/// line, so a prompt without a newline and the characters echoed while typing never showed and <c>config</c> looked hung.
/// Prompts never echo a secret (tokens show as <c>*</c>), and the inner writer still redacts what it is given.
/// </summary>
public sealed class FlushingWriter(TextWriter inner) : TextWriter
{
    public override Encoding Encoding => inner.Encoding;

    public override void Write(char value)
    {
        inner.Write(value);
        inner.Flush();
    }

    public override void Write(string? value)
    {
        inner.Write(value);
        inner.Flush();
    }

    public override void Write(char[] buffer, int index, int count) => Write(new string(buffer, index, count));

    public override void Flush() => inner.Flush();
}
