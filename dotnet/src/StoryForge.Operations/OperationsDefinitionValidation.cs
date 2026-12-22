using System.Globalization;
using System.Text.RegularExpressions;
using StoryForge.Core.Workflows;

namespace StoryForge.Operations;

/// <summary>
/// Validates operation and record type definitions. Definitions are kept
/// separate from workflow packages, with a closed field, state and relation
/// grammar and explicit size limits.
/// </summary>
public static partial class OperationsDefinitionValidator
{
    public const int MaxFields = 64;
    public const int MaxStates = 32;
    public const int MaxTransitionsPerState = 32;
    public const int MaxRelations = 32;
    public const int MaxEnumValues = 64;
    public const int MaxRequiredRelations = 16;
    public const int MaxLabelLength = 200;
    public const int MaxDescriptionLength = 1000;

    public static readonly IReadOnlySet<string> FieldTypes = new HashSet<string>(
        [
            "text",
            "long_text",
            "number",
            "integer",
            "boolean",
            "date",
            "date_time",
            "enum",
            "reference",
            "list",
        ],
        StringComparer.Ordinal);

    public static readonly IReadOnlySet<string> ReferenceTypes = new HashSet<string>(
        ["party", "record", "user", "operation", "resource"],
        StringComparer.Ordinal);

    public static readonly IReadOnlySet<string> RelationCardinalities = new HashSet<string>(
        ["one", "many", "many_to_one"],
        StringComparer.Ordinal);

    public static readonly IReadOnlySet<string> Sensitivities = new HashSet<string>(
        ["personal", "financial"],
        StringComparer.Ordinal);

    [GeneratedRegex("^[a-z][a-z0-9]*(?:[._-][a-z0-9]+)*$", RegexOptions.CultureInvariant)]
    private static partial Regex TypeKeyPattern();

    [GeneratedRegex("^[a-z][a-z0-9_-]{0,63}$", RegexOptions.CultureInvariant)]
    private static partial Regex StatePattern();

    [GeneratedRegex("^[A-Za-z0-9][A-Za-z0-9_.:-]{0,199}$", RegexOptions.CultureInvariant)]
    private static partial Regex SafeTokenPattern();

    public static bool IsSafeToken(string? value, int maxLength = 128) =>
        !string.IsNullOrWhiteSpace(value)
        && value.Length <= maxLength
        && SafeTokenPattern().IsMatch(value);

    public static bool IsTypeKey(string? value) =>
        !string.IsNullOrWhiteSpace(value)
        && value.Length <= 64
        && TypeKeyPattern().IsMatch(value);

    public static OperationTypeDefinitionDraft NormalizeOperationType(
        OperationTypeDefinitionDraft draft)
    {
        ArgumentNullException.ThrowIfNull(draft);
        var typeKey = RequireTypeKey(draft.TypeKey, "typeKey");
        var label = RequireText(draft.Label, "label", MaxLabelLength);
        var description = OptionalText(draft.Description, "description", MaxDescriptionLength);
        var schema = NormalizeOperationTypeSchema(draft.Schema);
        return new OperationTypeDefinitionDraft(typeKey, label, description, schema);
    }

    public static RecordTypeDefinitionDraft NormalizeRecordType(
        RecordTypeDefinitionDraft draft)
    {
        ArgumentNullException.ThrowIfNull(draft);
        var typeKey = RequireTypeKey(draft.TypeKey, "typeKey");
        var label = RequireText(draft.Label, "label", MaxLabelLength);
        var description = OptionalText(draft.Description, "description", MaxDescriptionLength);
        var schema = NormalizeRecordTypeSchema(draft.Schema);
        return new RecordTypeDefinitionDraft(typeKey, label, description, schema);
    }

    public static OperationTypeDefinitionSchema NormalizeOperationTypeSchema(
        OperationTypeDefinitionSchema schema)
    {
        ArgumentNullException.ThrowIfNull(schema);
        var initial = RequireState(schema.InitialState, "initialState");
        var states = NormalizeStates(schema.States);
        if (!states.Contains(initial, StringComparer.Ordinal))
        {
            throw Invalid("initialState must be one of the declared states.");
        }

        if (!states.Contains(OperationStates.Closed, StringComparer.Ordinal)
            || !states.Contains(OperationStates.Cancelled, StringComparer.Ordinal))
        {
            throw Invalid("An operation type must declare the closed and cancelled states.");
        }

        if (initial is OperationStates.Closed or OperationStates.Cancelled)
        {
            throw Invalid("initialState must not be closed or cancelled.");
        }

        var transitions = NormalizeTransitions(schema.Transitions, states);
        foreach (var terminal in new[] { OperationStates.Closed, OperationStates.Cancelled })
        {
            if (transitions[terminal].Count > 0)
            {
                throw Invalid($"The {terminal} state must be terminal.");
            }
        }

        var fields = NormalizeFields(schema.Fields, allowEmpty: true);
        var requiredRelations = NormalizeTokens(
            schema.RequiredRelations,
            "requiredRelations",
            MaxRequiredRelations,
            allowEmpty: true);
        var template = OptionalSafeToken(schema.DefaultWorkTemplate, "defaultWorkTemplate");
        var numbering = OptionalSafeToken(schema.NumberingPolicy, "numberingPolicy");
        var retention = OptionalSafeToken(schema.RetentionHint, "retentionHint");
        return new OperationTypeDefinitionSchema(
            initial,
            states,
            transitions,
            fields,
            requiredRelations,
            template,
            numbering,
            retention);
    }

    public static RecordTypeDefinitionSchema NormalizeRecordTypeSchema(
        RecordTypeDefinitionSchema schema)
    {
        ArgumentNullException.ThrowIfNull(schema);
        var initial = RequireState(schema.InitialState, "initialState");
        var states = NormalizeStates(schema.States);
        if (!states.Contains(initial, StringComparer.Ordinal))
        {
            throw Invalid("initialState must be one of the declared states.");
        }

        var transitions = NormalizeTransitions(schema.Transitions, states);
        var fields = NormalizeFields(schema.Fields, allowEmpty: false);
        var relationNames = new HashSet<string>(StringComparer.Ordinal);
        var relations = new List<OperationsRelationDefinition>();
        foreach (var relation in schema.Relations ?? [])
        {
            if (relation is null)
            {
                throw Invalid("relations must not contain null entries.");
            }

            var name = RequireFieldOrRelationName(relation.Name, "relation.name");
            if (!relationNames.Add(name))
            {
                throw Invalid($"Relation '{name}' is declared more than once.");
            }

            if (fields.Any(field => string.Equals(field.Name, name, StringComparison.Ordinal)))
            {
                throw Invalid($"Relation '{name}' must not reuse a field name.");
            }

            var target = relation.Target?.Trim() ?? string.Empty;
            if (!ReferenceTypes.Contains(target))
            {
                throw Invalid(
                    $"Relation '{name}' target must be party, record, user, operation or resource.");
            }

            var cardinality = relation.Cardinality?.Trim() ?? string.Empty;
            if (!RelationCardinalities.Contains(cardinality))
            {
                throw Invalid($"Relation '{name}' cardinality must be one, many or many_to_one.");
            }

            string? targetTypeKey = null;
            if (!string.IsNullOrWhiteSpace(relation.TargetTypeKey))
            {
                if (!string.Equals(target, "record", StringComparison.Ordinal))
                {
                    throw Invalid($"Relation '{name}' can only set targetTypeKey for record targets.");
                }

                targetTypeKey = RequireTypeKey(relation.TargetTypeKey, "relation.targetTypeKey");
            }

            relations.Add(new OperationsRelationDefinition(
                name,
                target,
                cardinality,
                relation.Required,
                targetTypeKey));
        }

        if (relations.Count > MaxRelations)
        {
            throw Invalid($"A record type can declare at most {MaxRelations} relations.");
        }

        return new RecordTypeDefinitionSchema(
            initial,
            states,
            transitions,
            fields,
            relations);
    }

    private static IReadOnlyList<string> NormalizeStates(IReadOnlyList<string>? requested)
    {
        if (requested is null || requested.Count == 0)
        {
            throw Invalid("states must contain at least one state.");
        }

        if (requested.Count > MaxStates)
        {
            throw Invalid($"states can contain at most {MaxStates} entries.");
        }

        var states = new List<string>();
        foreach (var value in requested)
        {
            var state = RequireState(value, "states");
            if (states.Contains(state, StringComparer.Ordinal))
            {
                throw Invalid($"State '{state}' is declared more than once.");
            }

            states.Add(state);
        }

        return states;
    }

    private static IReadOnlyDictionary<string, IReadOnlyList<string>> NormalizeTransitions(
        IReadOnlyDictionary<string, IReadOnlyList<string>>? requested,
        IReadOnlyList<string> states)
    {
        var supplied = requested ?? new Dictionary<string, IReadOnlyList<string>>();
        foreach (var (state, targets) in supplied)
        {
            if (!states.Contains(state, StringComparer.Ordinal))
            {
                throw Invalid($"Transition source '{state}' is not a declared state.");
            }

            if (targets is null)
            {
                throw Invalid($"Transitions for '{state}' must be a list.");
            }

            if (targets.Count > MaxTransitionsPerState)
            {
                throw Invalid(
                    $"Transitions for '{state}' can contain at most {MaxTransitionsPerState} entries.");
            }
        }

        var normalized = new SortedDictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
        foreach (var state in states.OrderBy(value => value, StringComparer.Ordinal))
        {
            var targets = new List<string>();
            if (supplied.TryGetValue(state, out var requestedTargets))
            {
                foreach (var targetValue in requestedTargets)
                {
                    var target = RequireState(targetValue, "transitions");
                    if (!states.Contains(target, StringComparer.Ordinal))
                    {
                        throw Invalid($"Transition target '{target}' is not a declared state.");
                    }

                    if (string.Equals(target, state, StringComparison.Ordinal))
                    {
                        throw Invalid($"State '{state}' cannot transition to itself.");
                    }

                    if (!targets.Contains(target, StringComparer.Ordinal))
                    {
                        targets.Add(target);
                    }
                }
            }

            normalized[state] = targets;
        }

        return normalized;
    }

    private static IReadOnlyList<OperationsFieldDefinition> NormalizeFields(
        IReadOnlyList<OperationsFieldDefinition>? requested,
        bool allowEmpty)
    {
        if (requested is null || requested.Count == 0)
        {
            if (!allowEmpty)
            {
                throw Invalid("fields must contain at least one field.");
            }

            return [];
        }

        if (requested.Count > MaxFields)
        {
            throw Invalid($"A definition can declare at most {MaxFields} fields.");
        }

        var fields = new List<OperationsFieldDefinition>();
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var field in requested)
        {
            if (field is null)
            {
                throw Invalid("fields must not contain null entries.");
            }

            var normalized = NormalizeField(field);
            if (!names.Add(normalized.Name))
            {
                throw Invalid($"Field '{normalized.Name}' is declared more than once.");
            }

            fields.Add(normalized);
        }

        return fields;
    }

    private static OperationsFieldDefinition NormalizeField(OperationsFieldDefinition field)
    {
        var name = RequireFieldOrRelationName(field.Name, "field.name");
        if (IsSecretLikeName(name))
        {
            throw Invalid(
                $"Field '{name}' looks like a secret and cannot be stored in operations data.");
        }

        var type = field.Type?.Trim() ?? string.Empty;
        if (!FieldTypes.Contains(type))
        {
            throw Invalid($"Field '{name}' has an unsupported type.");
        }

        var sensitivity = string.IsNullOrWhiteSpace(field.Sensitivity)
            ? null
            : field.Sensitivity.Trim();
        if (sensitivity is not null && !Sensitivities.Contains(sensitivity))
        {
            throw Invalid($"Field '{name}' sensitivity must be personal or financial.");
        }

        if (field.Searchable && type == "list")
        {
            throw Invalid($"Field '{name}' cannot be searchable when its type is list.");
        }

        if (type == "list")
        {
            if (field.Items is null)
            {
                throw Invalid($"List field '{name}' requires items.");
            }

            if (field.EnumValues is not null
                || field.ReferenceType is not null
                || field.ReferenceTypeKey is not null
                || field.MinLength is not null
                || field.MaxLength is not null
                || field.Min is not null
                || field.Max is not null)
            {
                throw Invalid($"List field '{name}' must put type constraints on items.");
            }

            var itemsType = field.Items.Type?.Trim() ?? string.Empty;
            if (!FieldTypes.Contains(itemsType) || itemsType == "list")
            {
                throw Invalid($"List field '{name}' items type must be a scalar type.");
            }

            ValidateTypeSpecific(
                $"Field '{name}' items",
                itemsType,
                field.Items.EnumValues,
                field.Items.ReferenceType,
                field.Items.ReferenceTypeKey,
                null,
                null,
                null,
                null);
            var (itemReferenceType, itemReferenceTypeKey) = NormalizeReferenceType(
                itemsType,
                field.Items.ReferenceType,
                field.Items.ReferenceTypeKey,
                $"Field '{name}' items");
            var normalizedItems = new OperationsFieldItems(
                itemsType,
                NormalizeEnumValues(field.Items.EnumValues, $"Field '{name}' items"),
                itemReferenceType,
                itemReferenceTypeKey);
            return new OperationsFieldDefinition(
                name,
                type,
                field.Required,
                field.Searchable,
                sensitivity,
                Items: normalizedItems);
        }

        if (field.Items is not null)
        {
            throw Invalid($"Field '{name}' only supports items when type is list.");
        }

        var enumValues = NormalizeEnumValues(field.EnumValues, $"Field '{name}'");
        var (referenceType, referenceTypeKey) = NormalizeReferenceType(
            type,
            field.ReferenceType,
            field.ReferenceTypeKey,
            $"Field '{name}'");
        ValidateTypeSpecific(
            $"Field '{name}'",
            type,
            enumValues,
            referenceType,
            referenceTypeKey,
            field.MinLength,
            field.MaxLength,
            field.Min,
            field.Max);
        return new OperationsFieldDefinition(
            name,
            type,
            field.Required,
            field.Searchable,
            sensitivity,
            type is "text" or "long_text" ? field.MinLength : null,
            type is "text" or "long_text" ? field.MaxLength : null,
            type is "number" or "integer" ? field.Min : null,
            type is "number" or "integer" ? field.Max : null,
            enumValues,
            referenceType,
            referenceTypeKey);
    }

    private static void ValidateTypeSpecific(
        string label,
        string type,
        IReadOnlyList<string>? enumValues,
        string? referenceType,
        string? referenceTypeKey,
        int? minLength,
        int? maxLength,
        decimal? min,
        decimal? max)
    {
        switch (type)
        {
            case "text":
            case "long_text":
                if (enumValues is not null || referenceType is not null || referenceTypeKey is not null)
                {
                    throw Invalid($"{label} does not support enum or reference constraints.");
                }

                var limit = type == "long_text" ? 20000 : 4000;
                if (minLength is < 0)
                {
                    throw Invalid($"{label} minLength must not be negative.");
                }

                if (maxLength is < 1 or > 20000 || (type == "text" && maxLength > limit))
                {
                    throw Invalid($"{label} maxLength is outside the allowed range.");
                }

                if (minLength is int minimum && maxLength is int maximum && minimum > maximum)
                {
                    throw Invalid($"{label} minLength must not exceed maxLength.");
                }

                break;
            case "number":
            case "integer":
                if (enumValues is not null || referenceType is not null || referenceTypeKey is not null
                    || minLength is not null || maxLength is not null)
                {
                    throw Invalid($"{label} does not support these constraints.");
                }

                if (min is decimal minimumValue && max is decimal maximumValue
                    && minimumValue > maximumValue)
                {
                    throw Invalid($"{label} min must not exceed max.");
                }

                break;
            case "boolean":
            case "date":
            case "date_time":
                if (enumValues is not null || referenceType is not null || referenceTypeKey is not null
                    || minLength is not null || maxLength is not null || min is not null || max is not null)
                {
                    throw Invalid($"{label} does not support these constraints.");
                }

                break;
            case "enum":
                if (enumValues is null || enumValues.Count == 0)
                {
                    throw Invalid($"{label} requires enumValues.");
                }

                if (referenceType is not null || referenceTypeKey is not null
                    || minLength is not null || maxLength is not null || min is not null || max is not null)
                {
                    throw Invalid($"{label} does not support these constraints.");
                }

                break;
            case "reference":
                if (referenceType is null)
                {
                    throw Invalid($"{label} requires referenceType.");
                }

                if (enumValues is not null || minLength is not null || maxLength is not null
                    || min is not null || max is not null)
                {
                    throw Invalid($"{label} does not support these constraints.");
                }

                break;
            default:
                throw Invalid($"{label} has an unsupported type.");
        }
    }

    /// <summary>
    /// Secrets belong in host configuration or the connection vault, never in
    /// business records. Refuse field names that name a credential.
    /// </summary>
    private static bool IsSecretLikeName(string name)
    {
        var lower = name.ToLowerInvariant();
        return lower.Contains("password", StringComparison.Ordinal)
            || lower.Contains("secret", StringComparison.Ordinal)
            || lower.Contains("token", StringComparison.Ordinal)
            || lower.Contains("credential", StringComparison.Ordinal)
            || lower.Contains("api_key", StringComparison.Ordinal)
            || lower.Contains("apikey", StringComparison.Ordinal)
            || lower.Contains("private_key", StringComparison.Ordinal)
            || lower.Contains("privatekey", StringComparison.Ordinal)
            || lower.Contains("access_key", StringComparison.Ordinal)
            || lower.Contains("accesskey", StringComparison.Ordinal)
            || lower.Contains("connectionstring", StringComparison.Ordinal)
            || lower.Contains("connection_string", StringComparison.Ordinal);
    }

    private static IReadOnlyList<string>? NormalizeEnumValues(
        IReadOnlyList<string>? requested,
        string label)
    {
        if (requested is null)
        {
            return null;
        }

        if (requested.Count is 0 or > MaxEnumValues)
        {
            throw Invalid($"{label} enumValues must contain 1 to {MaxEnumValues} entries.");
        }

        var values = new List<string>();
        foreach (var value in requested)
        {
            if (!IsSafeToken(value, 64))
            {
                throw Invalid($"{label} enumValues must be safe identifiers.");
            }

            if (values.Contains(value!, StringComparer.Ordinal))
            {
                throw Invalid($"{label} enumValues contains a duplicate value.");
            }

            values.Add(value!);
        }

        return values;
    }

    private static (string? ReferenceType, string? ReferenceTypeKey) NormalizeReferenceType(
        string type,
        string? requestedType,
        string? requestedTypeKey,
        string label)
    {
        if (type != "reference")
        {
            if (!string.IsNullOrWhiteSpace(requestedType)
                || !string.IsNullOrWhiteSpace(requestedTypeKey))
            {
                throw Invalid($"{label} referenceType is only valid for reference fields.");
            }

            return (null, null);
        }

        if (string.IsNullOrWhiteSpace(requestedType))
        {
            throw Invalid($"{label} requires referenceType.");
        }

        var referenceType = requestedType.Trim();
        if (!ReferenceTypes.Contains(referenceType))
        {
            throw Invalid($"{label} referenceType must be party, record, user, operation or resource.");
        }

        string? referenceTypeKey = null;
        if (!string.IsNullOrWhiteSpace(requestedTypeKey))
        {
            if (!string.Equals(referenceType, "record", StringComparison.Ordinal))
            {
                throw Invalid($"{label} can only set referenceTypeKey for record references.");
            }

            referenceTypeKey = RequireTypeKey(requestedTypeKey, "referenceTypeKey");
        }

        return (referenceType, referenceTypeKey);
    }

    private static IReadOnlyList<string> NormalizeTokens(
        IReadOnlyList<string>? requested,
        string parameter,
        int maxCount,
        bool allowEmpty)
    {
        if (requested is null || requested.Count == 0)
        {
            if (!allowEmpty)
            {
                throw Invalid($"{parameter} must contain at least one entry.");
            }

            return [];
        }

        if (requested.Count > maxCount)
        {
            throw Invalid($"{parameter} can contain at most {maxCount} entries.");
        }

        var result = new List<string>();
        foreach (var value in requested)
        {
            if (!IsSafeToken(value, 64))
            {
                throw Invalid($"{parameter} entries must be safe identifiers.");
            }

            if (!result.Contains(value!, StringComparer.Ordinal))
            {
                result.Add(value!);
            }
        }

        result.Sort(StringComparer.Ordinal);
        return result;
    }

    private static string RequireTypeKey(string? value, string parameter) =>
        IsTypeKey(value?.Trim())
            ? value!.Trim()
            : throw Invalid(
                $"{parameter} must be a lowercase identifier with letters, digits, dots, underscores or hyphens.");

    private static string RequireState(string? value, string parameter)
    {
        var state = value?.Trim() ?? string.Empty;
        if (!StatePattern().IsMatch(state))
        {
            throw Invalid($"{parameter} must be a lowercase state identifier.");
        }

        return state;
    }

    private static string RequireFieldOrRelationName(string? value, string parameter)
    {
        var name = value?.Trim();
        if (!WorkflowContractRules.IsFieldName(name))
        {
            throw Invalid(
                $"{parameter} must be a valid field identifier with at most 64 characters.");
        }

        return name!;
    }

    private static string RequireText(string? value, string parameter, int maxLength)
    {
        var text = value?.Trim() ?? string.Empty;
        if (text.Length == 0 || text.Length > maxLength)
        {
            throw Invalid($"{parameter} is required and must be at most {maxLength} characters.");
        }

        return text;
    }

    private static string? OptionalText(string? value, string parameter, int maxLength)
    {
        var text = value?.Trim();
        if (string.IsNullOrEmpty(text))
        {
            return null;
        }

        if (text.Length > maxLength)
        {
            throw Invalid($"{parameter} must be at most {maxLength} characters.");
        }

        return text;
    }

    public static string? OptionalSafeToken(string? value, string parameter)
    {
        var text = value?.Trim();
        if (string.IsNullOrEmpty(text))
        {
            return null;
        }

        if (!IsSafeToken(text, 64))
        {
            throw Invalid($"{parameter} must be a safe identifier.");
        }

        return text;
    }

    public static OperationsValidationException Invalid(string message) => new(message);

    public static string NormalizeTimeZone(string? value)
    {
        var zone = value?.Trim();
        if (string.IsNullOrEmpty(zone))
        {
            return "UTC";
        }

        if (zone.Length > 64 || !zone.All(character =>
                char.IsAsciiLetterOrDigit(character)
                || character is '_' or '+' or '-' or '.' or '/'))
        {
            throw Invalid("timeZone must be a bounded IANA time zone name.");
        }

        return zone;
    }

    public static DateTimeOffset? ParseDateOnly(string value)
    {
        if (DateTime.TryParseExact(
                value,
                "yyyy-MM-dd",
                CultureInfo.InvariantCulture,
                DateTimeStyles.None,
                out var date))
        {
            return new DateTimeOffset(date, TimeSpan.Zero);
        }

        return null;
    }
}
