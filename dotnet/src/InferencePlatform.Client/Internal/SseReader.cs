namespace InferencePlatform.Client.Internal;

/// <summary>One dispatched Server-Sent Event frame.</summary>
internal sealed record SseFrame(string? EventName, string Data);

/// <summary>
/// Reads Server-Sent Events according to the event-stream format the service
/// emits: <c>event: &lt;type&gt;</c>, one or more <c>data:</c> lines, a blank
/// line terminating the frame, and <c>:</c> comment lines used as keep-alives.
/// </summary>
/// <remarks>
/// <c>id</c>, <c>retry</c> and unknown fields are ignored: this contract does
/// not use them, and reconnecting a generation that may have consumed engine
/// capacity is an orchestration decision, not a transport one.
/// </remarks>
internal sealed class SseReader(TextReader reader)
{
    /// <summary>Returns the next frame, or <see langword="null"/> at end of stream.</summary>
    public async Task<SseFrame?> ReadFrameAsync(CancellationToken cancellationToken)
    {
        string? eventName = null;
        var data = new System.Text.StringBuilder();
        var hasData = false;

        while (true)
        {
            var line = await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false);
            if (line is null)
            {
                return hasData ? new SseFrame(eventName, data.ToString()) : null;
            }

            if (line.Length == 0)
            {
                if (hasData)
                {
                    return new SseFrame(eventName, data.ToString());
                }

                // An empty block with no data (for example two blank lines in a
                // row) is not a frame; keep reading rather than ending the stream.
                eventName = null;
                continue;
            }

            if (line[0] == ':')
            {
                continue;
            }

            var colon = line.IndexOf(':');
            var field = colon < 0 ? line : line[..colon];
            var value = colon < 0 ? string.Empty : line[(colon + 1)..];
            if (value.StartsWith(' '))
            {
                value = value[1..];
            }

            switch (field)
            {
                case "event":
                    eventName = value;
                    break;
                case "data":
                    if (hasData)
                    {
                        data.Append('\n');
                    }

                    data.Append(value);
                    hasData = true;
                    break;
                default:
                    // 'id', 'retry', and unknown fields are outside this contract.
                    break;
            }
        }
    }
}
