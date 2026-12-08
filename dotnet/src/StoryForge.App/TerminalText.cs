using System.Text;

namespace StoryForge.App;

/// <summary>
/// Makes untrusted text safe to print to a terminal: record titles, rating notes
/// and error messages can come from a shared brief, a record or a model reply.
/// </summary>
/// <remarks>
/// Removing the control characters is what defuses an escape sequence. An ANSI
/// colour code loses its ESC and prints as inert brackets, and an OSC title or
/// clipboard command loses both its introducer and its BEL terminator. C1
/// controls (0x80-0x9F) are stripped too, because a terminal may interpret the
/// 8-bit forms of the same sequences. A carriage return always becomes a space:
/// left in place it would move the cursor back and overwrite what was printed.
/// </remarks>
public static class TerminalText
{
    /// <summary>
    /// Drops control characters and folds tabs and carriage returns; with
    /// <paramref name="singleLine"/> a newline also becomes a space so text
    /// cannot break out of a table row.
    /// </summary>
    public static string Sanitize(string? value, bool singleLine = false)
    {
        if (string.IsNullOrEmpty(value))
        {
            return value ?? string.Empty;
        }

        var builder = new StringBuilder(value.Length);
        foreach (var character in value)
        {
            if (character == '\n')
            {
                builder.Append(singleLine ? ' ' : character);
                continue;
            }

            if (character is '\r' or '\t')
            {
                builder.Append(' ');
                continue;
            }

            if (char.IsControl(character))
            {
                continue;
            }

            builder.Append(character);
        }

        return builder.ToString();
    }
}

/// <summary>
/// A diagnostic writer that sanitizes everything written through it, so a command
/// or an engine failure cannot inject a sequence into the operator's terminal.
/// </summary>
public sealed class SanitizingTextWriter : TextWriter
{
    private readonly TextWriter _inner;

    public SanitizingTextWriter(TextWriter inner)
    {
        ArgumentNullException.ThrowIfNull(inner);
        _inner = inner;
    }

    public override Encoding Encoding => _inner.Encoding;

    public override void Write(char value)
    {
        if (value is '\r' or '\t')
        {
            _inner.Write(' ');
            return;
        }

        if (char.IsControl(value) && value != '\n')
        {
            return;
        }

        _inner.Write(value);
    }

    public override void Write(char[] buffer, int index, int count)
    {
        ArgumentNullException.ThrowIfNull(buffer);
        for (var offset = 0; offset < count; offset++)
        {
            Write(buffer[index + offset]);
        }
    }

    public override void Write(string? value) => _inner.Write(TerminalText.Sanitize(value));

    public override void Write(ReadOnlySpan<char> buffer) =>
        _inner.Write(TerminalText.Sanitize(buffer.ToString()));

    public override Task WriteAsync(char value)
    {
        Write(value);
        return Task.CompletedTask;
    }

    public override Task WriteAsync(char[] buffer, int index, int count)
    {
        Write(buffer, index, count);
        return Task.CompletedTask;
    }

    public override Task WriteAsync(string? value) =>
        _inner.WriteAsync(TerminalText.Sanitize(value));

    // The newline overloads delegate whole, so a blank line stays exactly one
    // Environment.NewLine instead of a folded carriage return.
    public override void WriteLine() => _inner.WriteLine();

    public override Task WriteLineAsync() => _inner.WriteLineAsync();

    public override void WriteLine(string? value) =>
        _inner.WriteLine(TerminalText.Sanitize(value));

    public override Task WriteLineAsync(string? value) =>
        _inner.WriteLineAsync(TerminalText.Sanitize(value));

    public override Task WriteLineAsync(char value)
    {
        Write(value);
        return _inner.WriteLineAsync();
    }

    public override Task WriteAsync(
        ReadOnlyMemory<char> buffer,
        CancellationToken cancellationToken = default) =>
        _inner.WriteAsync(
            TerminalText.Sanitize(buffer.ToString()).AsMemory(),
            cancellationToken);
}
