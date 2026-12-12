using InferencePlatform.Contracts.Models;

namespace StoryForge.ShortDrama.Episodes;

/// <summary>
/// Optional provider and model selection for one inference request. Both values
/// are passed through to the service; when neither is set the service selects.
/// A locality requirement is sent as selection criteria and is deliberately
/// neutral unless a caller asks for it.
/// </summary>
public sealed record InferenceTarget(
    string? ProviderId = null,
    string? ModelId = null,
    Locality? RequiredLocality = null,
    Locality? PreferredLocality = null,
    SelectionObjective? Objective = null)
{
    public bool IsSpecified =>
        !string.IsNullOrWhiteSpace(ProviderId)
        || !string.IsNullOrWhiteSpace(ModelId)
        || RequiredLocality is not null
        || PreferredLocality is not null
        || Objective is not null and not SelectionObjective.Balanced;

    /// <summary>
    /// Criteria for a locality request, or null when the target has no locality
    /// constraint. A model pin cannot carry selection criteria, so combining one
    /// with a locality requirement is rejected instead of being ignored.
    /// </summary>
    public ModelSelectionCriteria? SelectionCriteria
    {
        get
        {
            var wantsPolicy = Objective is not null
                && Objective is not SelectionObjective.Balanced;
            if (RequiredLocality is null && PreferredLocality is null && !wantsPolicy)
            {
                return null;
            }

            // An explicit model is a manual override; it wins over a policy.
            if (!string.IsNullOrWhiteSpace(ModelId))
            {
                if (RequiredLocality is not null || PreferredLocality is not null)
                {
                    throw new ArgumentException(
                        "A locality requirement cannot be combined with a model pin; "
                        + "pin a provider or let the service select a model.");
                }

                return null;
            }

            return new ModelSelectionCriteria
            {
                Objective = Objective ?? SelectionObjective.Balanced,
                RequiredLocality = RequiredLocality,
                PreferredLocality = PreferredLocality,
                PreferredProviders = string.IsNullOrWhiteSpace(ProviderId)
                    ? Array.Empty<string>()
                    : new[] { ProviderId },
            };
        }
    }
}
