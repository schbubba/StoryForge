namespace StoryForge.Operations;

public sealed partial class OperationsStore
{
    private static string TableFor(string definitionKind) =>
        definitionKind switch
        {
            OperationsDefinitionKinds.OperationType => "operation_type_versions",
            OperationsDefinitionKinds.RecordType => "record_type_versions",
            _ => throw new ArgumentException("Unsupported definition kind."),
        };

    private static bool IsDefinitionState(string state) =>
        state is OperationsDefinitionStates.Draft
            or OperationsDefinitionStates.Published
            or OperationsDefinitionStates.Disabled;

    private static void RequireTypeKey(string? value)
    {
        if (!OperationsDefinitionValidator.IsTypeKey(value))
        {
            throw new ArgumentException("typeKey is not a valid definition type key.", nameof(value));
        }
    }
}
