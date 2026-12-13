using StoryForge.App;

namespace StoryForge.Tests;

public sealed class TerminalTextTests
{
    [Theory]
    [InlineData("\u001b[31mred\u001b[0m", "[31mred[0m")]
    [InlineData("\u001b]0;title\u0007", "]0;title")]
    [InlineData("a\u0000b\u007fc", "abc")]
    [InlineData("nel\u0085c1\u009b", "nelc1")]
    [InlineData("safe\rSPOOFED", "safe SPOOFED")]
    public void Strips_control_characters_from_untrusted_text(string value, string expected)
    {
        Assert.Equal(expected, TerminalText.Sanitize(value));
    }

    [Fact]
    public void Keeps_newlines_unless_a_single_line_is_asked_for()
    {
        const string Value = "line one\nline two\tend";

        Assert.Equal("line one\nline two end", TerminalText.Sanitize(Value));
        Assert.Equal(
            "line one line two end",
            TerminalText.Sanitize(Value, singleLine: true));
    }

    [Fact]
    public void Keeps_ordinary_text_including_non_ascii()
    {
        Assert.Equal("Café — 3 scenes", TerminalText.Sanitize("Café — 3 scenes"));
    }

    [Fact]
    public void Empty_and_null_become_an_empty_string()
    {
        Assert.Equal(string.Empty, TerminalText.Sanitize(null));
        Assert.Equal(string.Empty, TerminalText.Sanitize(string.Empty));
    }

    [Fact]
    public async Task A_diagnostic_writer_keeps_blank_lines_and_line_endings()
    {
        var inner = new StringWriter();
        var writer = new SanitizingTextWriter(inner);

        await writer.WriteLineAsync("one");
        await writer.WriteLineAsync();
        await writer.WriteAsync("two");

        Assert.Equal(
            $"one{Environment.NewLine}{Environment.NewLine}two",
            inner.ToString());
    }

    [Fact]
    public void A_diagnostic_writer_strips_sequences_written_as_characters()
    {
        var inner = new StringWriter();
        var writer = new SanitizingTextWriter(inner);

        writer.Write("\u001b[2J".ToCharArray(), 0, 4);
        writer.Write('\u001b');
        writer.Write('\u0007');
        writer.Write("ok".AsSpan());

        Assert.Equal("[2Jok", inner.ToString());
    }

    [Fact]
    public void Terminal_stdout_is_sanitized_but_redirected_stdout_is_raw()
    {
        var terminalRaw = new StringWriter();
        var terminal = Application.CreateOutputWriter(terminalRaw, isTerminal: true);
        terminal.Write("\u001b]52;c;AAAA\u0007");

        var redirectedRaw = new StringWriter();
        var redirected = Application.CreateOutputWriter(redirectedRaw, isTerminal: false);
        redirected.Write("\u001b");

        Assert.Equal("]52;c;AAAA", terminalRaw.ToString());
        Assert.Equal("\u001b", redirectedRaw.ToString());
    }

    [Fact]
    public async Task A_command_failure_message_cannot_carry_a_sequence()
    {
        var root = Path.Combine(
            Path.GetTempPath(), $"storyforge-terminal-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        try
        {
            var output = new StringWriter();
            var error = new StringWriter();

            var code = await Application.RunAsync(
                new[]
                {
                    "workflow", "run", "--id", "bad\u001b]0;pwned\u0007id",
                    "--inputs", "missing.json", "--workflows", root,
                    "--project", "project_test",
                },
                output,
                error);

            Assert.Equal(3, code);
            var diagnostics = error.ToString();
            Assert.Contains("was not found", diagnostics, StringComparison.Ordinal);
            Assert.DoesNotContain('\u001b', diagnostics);
            Assert.DoesNotContain('\u0007', diagnostics);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
