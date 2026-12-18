namespace StoryForge.Core.Diagnostics;

/// <summary>Filters and paging for querying durable diagnostic occurrences.</summary>
public sealed record DiagnosticOccurrenceQuery
{
    public DateTimeOffset? Since { get; init; }

    public DateTimeOffset? Until { get; init; }

    public string? Severity { get; init; }

    public string? Category { get; init; }

    public string? Boundary { get; init; }

    public string? Code { get; init; }

    public string? Operation { get; init; }

    public string? WorkflowId { get; init; }

    public string? WorkflowVersion { get; init; }

    public string? RunId { get; init; }

    public string? StepId { get; init; }

    public int? Attempt { get; init; }

    public string? ProjectId { get; init; }

    public string? ProviderId { get; init; }

    public string? IntegrationId { get; init; }

    public string? ConnectionId { get; init; }

    public string? Fingerprint { get; init; }

    public string? TraceId { get; init; }

    public int Limit { get; init; } = 100;

    public int Offset { get; init; }
}

/// <summary>One page of diagnostic occurrences, plus whether runtime records could not be read.</summary>
public sealed record DiagnosticOccurrencePage
{
    public IReadOnlyList<ErrorOccurrence> Items { get; init; } = [];

    public int Total { get; init; }

    public int Limit { get; init; }

    public int Offset { get; init; }

    public bool RuntimeUnavailable { get; init; }
}

/// <summary>One aggregated fingerprint group over the matching occurrences.</summary>
public sealed record DiagnosticFingerprintSummary
{
    public string Fingerprint { get; init; } = string.Empty;

    public string FingerprintVersion { get; init; } = string.Empty;

    public string Code { get; init; } = string.Empty;

    public string Severity { get; init; } = string.Empty;

    public string Category { get; init; } = string.Empty;

    public string Message { get; init; } = string.Empty;

    public int Count { get; init; }

    public DateTimeOffset FirstSeenAt { get; init; }

    public DateTimeOffset LastSeenAt { get; init; }
}
