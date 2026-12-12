namespace StoryForge.ShortDrama.Timeline;

/// <summary>Render settings that affect the timeline's frame count and loudness.</summary>
public sealed record TimelineOptions
{
    /// <summary>Frames per second; assembly is deterministic at a fixed rate.</summary>
    public int Fps { get; init; } = 30;

    /// <summary>Output width in pixels.</summary>
    public int Width { get; init; } = 1280;

    /// <summary>Output height in pixels.</summary>
    public int Height { get; init; } = 720;

    /// <summary>Integrated loudness the program is normalized to.</summary>
    public double LoudnessLufs { get; init; } = -16.0;

    /// <summary>Silence before the first line of a scene.</summary>
    public double DialogueLeadInSeconds { get; init; } = 0.25;

    /// <summary>Silence between consecutive lines.</summary>
    public double DialogueGapSeconds { get; init; } = 0.15;

    /// <summary>Validates the render settings.</summary>
    /// <exception cref="InvalidDataException">A setting is outside its usable range.</exception>
    public void Validate()
    {
        if (Fps is < 1 or > 120)
        {
            throw new InvalidDataException($"Frame rate must be 1 to 120; it is {Fps}.");
        }

        if (Width is < 16 or > 7680 || Height is < 16 or > 4320
            || Width % 2 != 0 || Height % 2 != 0)
        {
            throw new InvalidDataException(
                $"Output size must be even and between 16 and 7680 by 16 and 4320; "
                + $"it is {Width}x{Height}.");
        }

        if (LoudnessLufs is < -40 or > -5)
        {
            throw new InvalidDataException(
                $"Program loudness must be -40 to -5 LUFS; it is {LoudnessLufs}.");
        }

        if (DialogueLeadInSeconds is < 0 or > 5)
        {
            throw new InvalidDataException(
                $"Dialogue lead-in must be 0 to 5 seconds; it is {DialogueLeadInSeconds}.");
        }

        if (DialogueGapSeconds is < 0 or > 5)
        {
            throw new InvalidDataException(
                $"Dialogue gap must be 0 to 5 seconds; it is {DialogueGapSeconds}.");
        }
    }
}
