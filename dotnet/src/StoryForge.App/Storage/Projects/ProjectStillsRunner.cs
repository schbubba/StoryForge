using System.Globalization;
using InferencePlatform.Contracts;
using InferencePlatform.Contracts.Models;
using StoryForge.Core.Artifacts;
using StoryForge.ShortDrama.Shots;
using StoryForge.ShortDrama.Artifacts;

namespace StoryForge.App.Storage.Projects;

/// <summary>The durable outcome of one shot's still generation.</summary>
public sealed record StillRunOutcome(
    string ShotId,
    string Status,
    MediaRunOutcome? Run = null,
    string? Error = null);

/// <summary>Every requested shot's outcome, including failures.</summary>
public sealed record StillsRunResult(IReadOnlyList<StillRunOutcome> Shots)
{
    public int FailedCount => Shots.Count(shot => shot.Status == "failed");
}

/// <summary>
/// Generates stills one shot at a time through the media contract. Engine
/// selection and image generation stay in the Python service; this class only
/// builds requests, records outcomes and continues after a failed shot.
/// </summary>
public sealed class ProjectStillsRunner
{
    private readonly IInferenceServiceClient _client;
    private readonly string _projectDirectory;
    private readonly TimeProvider _clock;
    private readonly ProjectMediaRunner? _mediaRunner;

    public ProjectStillsRunner(
        IInferenceServiceClient client,
        string projectDirectory,
        TimeProvider clock,
        ProjectMediaRunner? mediaRunner = null)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentException.ThrowIfNullOrWhiteSpace(projectDirectory);
        ArgumentNullException.ThrowIfNull(clock);

        _client = client;
        _projectDirectory = projectDirectory;
        _clock = clock;
        _mediaRunner = mediaRunner;
    }

    /// <summary>Generates every shot, or one selected shot.</summary>
    /// <exception cref="InvalidDataException">The selected shot is not in the plan.</exception>
    public async Task<StillsRunResult> RunAsync(
        ShotPlan plan,
        ProjectStyleBible style,
        RecordedShotPlan recorded,
        string? episodeId,
        string? shotId,
        bool allShots,
        string? engine,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(style);
        ArgumentNullException.ThrowIfNull(recorded);

        if (!allShots && string.IsNullOrWhiteSpace(shotId))
        {
            throw new InvalidDataException(
                "Select one shot or all shots before generating stills.");
        }

        var selected = plan.Shots;
        if (!string.IsNullOrWhiteSpace(shotId))
        {
            selected = plan.Shots
                .Where(shot => string.Equals(shot.Id, shotId.Trim(), StringComparison.Ordinal))
                .ToArray();
            if (selected.Count == 0)
            {
                throw new InvalidDataException(
                    $"Shot '{shotId}' is not part of the stored shot plan.");
            }
        }

        var (width, height) = Dimensions(style);
        var runner = _mediaRunner
            ?? new ProjectMediaRunner(_client, _projectDirectory, _clock);
        var outcomes = new List<StillRunOutcome>(selected.Count);

        foreach (var shot in selected)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!recorded.Shots.TryGetValue(shot.Id, out var shotRef))
            {
                outcomes.Add(new StillRunOutcome(
                    shot.Id, "failed", Error: "The shot has no recorded graph node."));
                continue;
            }

            MediaRunOutcome run;
            try
            {
                var request = Request(shot, shotRef, style, engine, width, height);
                run = await runner
                    .RunAsync(request, episodeId, cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception)
            {
                outcomes.Add(new StillRunOutcome(
                    shot.Id, "failed", Error: exception.Message));
                continue;
            }

            outcomes.Add(run.Status == MediaResultStatus.Succeeded && run.Error is null
                ? new StillRunOutcome(shot.Id, "generated", run)
                : new StillRunOutcome(
                    shot.Id,
                    "failed",
                    run,
                    run.Error ?? run.Result.Error?.Message ?? "Media generation failed."));
        }

        return new StillsRunResult(outcomes);
    }

    private static MediaGenerationRequest Request(
        Shot shot,
        ArtifactRef shotRef,
        ProjectStyleBible style,
        string? engine,
        int width,
        int height)
    {
        var parameters = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["shot_id"] = shot.Id,
            ["scene_id"] = shot.SceneId,
            ["framing"] = shot.Framing,
            ["camera_move"] = shot.CameraMove,
            ["target_seconds"] = shot.TargetSeconds.ToString(
                "0.###", CultureInfo.InvariantCulture),
            ["style_bible_hash"] = style.Hash(),
            ["visual_style"] = style.VisualStyle,
            ["palette"] = style.Palette,
            ["era"] = style.Era,
            ["aspect_ratio"] = style.AspectRatio,
        };

        // Reference images stay in the shot list. The media contract has no image
        // input, so sending them as parameters would reach no reader.
        return new MediaGenerationRequest
        {
            Modality = MediaModality.Image,
            Prompt = shot.Prompt,
            Inputs = new[]
            {
                new MediaGenerationInput
                {
                    ArtifactId = shotRef.ArtifactId,
                    Version = shotRef.Version,
                    ArtifactType = ArtifactTypes.Shot,
                    ContentHash = ArtifactContentHash.OfText(shot.CanonicalText()),
                },
            },
            Engine = string.IsNullOrWhiteSpace(engine) ? "fake-image" : engine.Trim(),
            Seed = (int)(shot.Seed % int.MaxValue),
            Width = width,
            Height = height,
            Parameters = parameters,
        };
    }

    private static (int Width, int Height) Dimensions(ProjectStyleBible style)
    {
        var (aspectWidth, aspectHeight) = style.AspectRatioParts();
        var width = aspectWidth >= aspectHeight
            ? 1024
            : Math.Max(2, 1024 * aspectWidth / aspectHeight);
        var height = aspectWidth >= aspectHeight
            ? Math.Max(2, 1024 * aspectHeight / aspectWidth)
            : 1024;

        // H.264 and most image tools expect even dimensions.
        width -= width % 2;
        height -= height % 2;
        return (width, height);
    }
}
