namespace StoryForge.App.Web.SystemApi;

/// <summary>Host liveness and version. It carries no secret.</summary>
public sealed record HealthDto(string Status, string Version, long UptimeSeconds);

/// <summary>One readiness check.</summary>
public sealed record HealthCheckDto(string Name, string Status, string? Detail);

/// <summary>Host readiness and its component checks.</summary>
public sealed record ReadinessDto(string Status, IReadOnlyList<HealthCheckDto> Checks);

/// <summary>Public readiness status without component details.</summary>
public sealed record ReadinessSummaryDto(string Status);

/// <summary>Product, version, security mode and capabilities.</summary>
public sealed record InfoDto(
    string Product,
    string Version,
    string SecurityMode,
    IReadOnlyList<string> Capabilities);
