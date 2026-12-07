using SimpleArchitectureMcp.Server.Core.Cli;
using SimpleArchitectureMcp.Server.Core.Security;

namespace SimpleArchitectureMcp.Tests.Core;

public sealed class PromptOutputTests
{
    [Fact]
    public void Stderr_holds_a_line_until_it_ends()
    {
        var screen = new StringWriter();
        var stderr = new RedactingWriter(screen, () => SecretRedactor.None);

        stderr.Write("Base URL: ");

        Assert.Equal("", screen.ToString());   // why config looked hung: the prompt and typed keys waited for a newline
    }

    [Fact]
    public void A_prompt_writer_shows_a_prompt_and_each_typed_key_at_once()
    {
        var screen = new StringWriter();
        var prompt = new FlushingWriter(new RedactingWriter(screen, () => SecretRedactor.None));

        prompt.Write("Base URL: ");
        prompt.Write('h');
        prompt.Write("ttps");

        Assert.Equal("Base URL: https", screen.ToString());
    }
}
