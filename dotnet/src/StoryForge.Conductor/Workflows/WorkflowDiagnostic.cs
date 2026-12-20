namespace StoryForge.Conductor.Workflows;

/// <summary>One reason a workflow package cannot be discovered or used.</summary>
public sealed record WorkflowDiagnostic(
    string Code,
    string Message,
    string? File = null,
    string? Package = null);

/// <summary>Stable diagnostic codes reported by package loading and validation.</summary>
public static class WorkflowDiagnosticCodes
{
    public const string DiscoveryFailed = "package.discovery-failed";
    public const string ManifestMissing = "package.manifest-missing";
    public const string InvalidYaml = "package.invalid-yaml";
    public const string InvalidPackage = "package.invalid";
    public const string DuplicatePackage = "package.duplicate";
    public const string ScopeCollision = "package.scope-collision";
    public const string FileNotAllowed = "package.file-not-allowed";
    public const string ModelMissing = "model.missing";
    public const string ModelInvalid = "model.invalid";
    public const string ModelDuplicate = "model.duplicate";
    public const string StepInvalid = "step.invalid";
    public const string StepDuplicate = "step.duplicate";
    public const string StepTypeUnsupported = "step.type-unsupported";
    public const string StepPortUnknown = "step.port-unknown";
    public const string StepPortMissing = "step.port-missing";
    public const string StepPortType = "step.port-type";
    public const string StepModelMissing = "step.model-missing";
    public const string StepConnectionMissing = "step.connection-missing";
    public const string StepConnectionModel = "step.connection-model";
    public const string StepConnectionDependency = "step.connection-dependency";
    public const string StepServiceInvalid = "step.service-invalid";
    public const string StepConfigMissing = "step.config-missing";
    public const string StepConfigUnknown = "step.config-unknown";
    public const string StepConfigType = "step.config-type";
    public const string StepDependencyMissing = "step.dependency-missing";
    public const string StepDependencyCycle = "step.dependency-cycle";
    public const string CapabilityMissing = "package.capability-missing";
    public const string CapabilityUnsupported = "package.capability-unsupported";
    public const string MetadataInvalid = "metadata.invalid";
    public const string FieldInvalid = "model.field-invalid";
    public const string FieldReference = "model.field-reference";
    public const string ConstraintInvalid = "model.constraint-invalid";
}
