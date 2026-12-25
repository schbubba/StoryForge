namespace StoryForge.Reporting;

/// <summary>Validates declarative report definitions against the closed block and catalog grammar.</summary>
public static class ReportDefinitionValidator
{
    public const string InvalidCode = "report.definition.invalid";
    public const string SectionInvalidCode = "report.section.invalid";

    public static ReportDefinition Validate(ReportDefinition definition, ReportCatalog? catalog = null)
    {
        ArgumentNullException.ThrowIfNull(definition);
        var validatedCatalog = catalog is null ? null : ReportCatalogValidator.Validate(catalog);

        if (!string.Equals(
                definition.SchemaVersion,
                ReportingSchemaVersions.Definition,
                StringComparison.Ordinal))
        {
            throw Invalid("schemaVersion is not the approved definition schema version.", "report.version.invalid");
        }

        ReportingIdentifiers.Validate(definition.OrganizationId, "organizationId");
        ReportingIdentifiers.Validate(definition.ReportKey, "reportKey");
        ReportingIdentifiers.ValidateVersion(definition.Version, "version");
        if (!ReportDefinitionStatuses.IsValid(definition.Status))
        {
            throw Invalid("status must be draft, published or archived.", "report.status.invalid");
        }

        ReportValidationHelpers.RequireText(
            definition.Title,
            ReportingLimits.MaxTitleLength,
            "title",
            InvalidCode,
            plain: true);

        if (definition.Scope is null || !ReportScopeKinds.IsValid(definition.Scope.Kind))
        {
            throw Invalid("scope.kind must be project or organization.", "report.scope.invalid");
        }

        if (!ReportFieldPolicies.IsValid(definition.FieldPolicy))
        {
            throw Invalid("fieldPolicy is not approved.", "report.policy.invalid");
        }

        if (!ReportSensitivities.IsValid(definition.Sensitivity))
        {
            throw Invalid("sensitivity is not a reporting sensitivity class.", InvalidCode);
        }

        if (!ReportReviewPolicies.IsValid(definition.ReviewPolicy))
        {
            throw Invalid("reviewPolicy must be none or artifact_review_required.", "report.policy.invalid");
        }

        ValidateFormats(definition.Formats);
        ValidateParameters(definition.Parameters);
        var bindings = ValidateBindings(
            definition.Bindings,
            validatedCatalog);

        if (definition.Template is null)
        {
            throw Invalid("template reference is required.", InvalidCode);
        }

        ReportingIdentifiers.Validate(definition.Template.TemplateKey, "template.templateKey");
        ReportingIdentifiers.ValidateVersion(definition.Template.Version, "template.version");

        if (definition.Sections is null
            || definition.Sections.Count == 0
            || definition.Sections.Count > ReportingLimits.MaxSections)
        {
            throw Invalid(
                $"sections must contain 1 to {ReportingLimits.MaxSections} entries.",
                InvalidCode);
        }

        foreach (var section in definition.Sections)
        {
            ValidateSection(
                section,
                bindings,
                definition.FieldPolicy,
                definition.Sensitivity,
                validatedCatalog);
        }

        return definition;
    }

    private static void ValidateFormats(IReadOnlyList<string>? formats)
    {
        if (formats is null || formats.Count == 0 || formats.Count > ReportFormats.All.Count)
        {
            throw Invalid(
                $"formats must contain 1 to {ReportFormats.All.Count} entries.",
                InvalidCode);
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var format in formats)
        {
            if (!ReportFormats.IsValid(format))
            {
                throw Invalid($"Unsupported report format '{format}'.", "report.format.invalid");
            }

            if (!seen.Add(format))
            {
                throw Invalid($"Format '{format}' is listed more than once.", "report.format.invalid");
            }
        }
    }

    private static void ValidateParameters(IReadOnlyList<ReportParameterDefinition>? parameters)
    {
        if (parameters is null)
        {
            throw Invalid("parameters must be a list.", InvalidCode);
        }

        if (parameters.Count > ReportingLimits.MaxParameters)
        {
            throw Invalid(
                $"parameters can contain at most {ReportingLimits.MaxParameters} entries.",
                InvalidCode);
        }

        var keys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var parameter in parameters)
        {
            if (parameter is null)
            {
                throw Invalid("parameters must not contain null entries.", InvalidCode);
            }

            var key = ReportingIdentifiers.Validate(
                parameter.Key,
                "parameter.key",
                "report.parameter.invalid");
            if (!keys.Add(key))
            {
                throw Invalid($"Parameter '{key}' is declared more than once.", "report.parameter.invalid");
            }

            if (!ReportValueTypes.IsParameterType(parameter.Type))
            {
                throw Invalid(
                    $"Parameter '{key}' has an unsupported type.",
                    "report.parameter.invalid");
            }

            if (parameter.Required && !string.IsNullOrWhiteSpace(parameter.DefaultValue))
            {
                throw Invalid(
                    $"Required parameter '{key}' cannot set a default value.",
                    "report.parameter.invalid");
            }

            ReportValidationHelpers.OptionalText(
                parameter.DefaultValue,
                500,
                $"parameter '{key}' defaultValue",
                "report.parameter.invalid");

            if (parameter.AllowedValues is not null)
            {
                if (parameter.AllowedValues.Count == 0 || parameter.AllowedValues.Count > 64)
                {
                    throw Invalid(
                        $"Parameter '{key}' allowedValues must contain 1 to 64 entries.",
                        "report.parameter.invalid");
                }

                var allowed = new HashSet<string>(StringComparer.Ordinal);
                foreach (var value in parameter.AllowedValues)
                {
                    var safe = ReportValidationHelpers.RequireText(
                        value,
                        200,
                        $"parameter '{key}' allowedValues",
                        "report.parameter.invalid");
                    if (!allowed.Add(safe))
                    {
                        throw Invalid(
                            $"Parameter '{key}' allowedValues contains a duplicate.",
                            "report.parameter.invalid");
                    }
                }
            }

            if (string.Equals(parameter.Type, "enum", StringComparison.Ordinal)
                && (parameter.AllowedValues is null || parameter.AllowedValues.Count == 0))
            {
                throw Invalid(
                    $"Enum parameter '{key}' requires allowedValues.",
                    "report.parameter.invalid");
            }
        }
    }

    private static Dictionary<string, ReportBinding> ValidateBindings(
        IReadOnlyList<ReportBinding>? bindings,
        ReportCatalog? catalog)
    {
        if (bindings is null)
        {
            throw Invalid("bindings must be a list.", InvalidCode);
        }

        if (bindings.Count > ReportingLimits.MaxBindings)
        {
            throw Invalid(
                $"bindings can contain at most {ReportingLimits.MaxBindings} entries.",
                InvalidCode);
        }

        var byId = new Dictionary<string, ReportBinding>(StringComparer.Ordinal);
        foreach (var binding in bindings)
        {
            if (binding is null)
            {
                throw Invalid("bindings must not contain null entries.", InvalidCode);
            }

            var id = ReportingIdentifiers.Validate(binding.Id, "binding.id");
            if (byId.ContainsKey(id))
            {
                throw Invalid($"Binding '{id}' is declared more than once.", InvalidCode);
            }

            var provider = ReportingIdentifiers.Validate(binding.Provider, "binding.provider");
            if (binding.Parameters is null)
            {
                throw Invalid($"Binding '{id}' parameters must be a dictionary.", InvalidCode);
            }

            if (binding.Parameters.Count > 20)
            {
                throw Invalid($"Binding '{id}' has too many parameters.", InvalidCode);
            }

            foreach (var (key, value) in binding.Parameters)
            {
                if (!ReportingIdentifiers.IsValid(key))
                {
                    throw Invalid(
                        $"Binding '{id}' parameter names must be safe identifiers.",
                        InvalidCode);
                }

                ReportValidationHelpers.OptionalText(
                    value,
                    500,
                    $"binding '{id}' parameter '{key}'",
                    InvalidCode);
            }

            if (catalog is not null)
            {
                _ = catalog.FindDataset(provider)
                    ?? throw Invalid(
                        $"Binding '{id}' references unknown provider '{provider}'.",
                        "report.binding.not_found");
            }

            byId[id] = binding;
        }

        return byId;
    }

    private static void ValidateSection(
        ReportSectionDefinition? section,
        IReadOnlyDictionary<string, ReportBinding> bindings,
        string fieldPolicy,
        string definitionSensitivity,
        ReportCatalog? catalog)
    {
        if (section is null)
        {
            throw Invalid("sections must not contain null entries.", SectionInvalidCode);
        }

        if (!ReportBlockKinds.IsKnown(section.Kind))
        {
            throw Invalid($"Unsupported block kind '{section.Kind}'.", "report.block.unknown");
        }

        if (catalog is not null && !catalog.SupportedBlocks.Contains(section.Kind))
        {
            throw Invalid($"Block kind '{section.Kind}' is not supported by the catalog.", "report.block.unknown");
        }

        switch (section.Kind)
        {
            case ReportBlockKinds.Heading:
                ReportValidationHelpers.RequireText(
                    section.Text,
                    500,
                    "heading section text",
                    SectionInvalidCode,
                    plain: true);
                break;
            case ReportBlockKinds.Paragraph:
                ReportValidationHelpers.RequireText(
                    section.Text,
                    ReportingLimits.MaxTextLength,
                    "paragraph section text",
                    SectionInvalidCode,
                    plain: true);
                break;
            case ReportBlockKinds.KeyValue:
                var keyValueBinding = RequireBinding(section, bindings);
                ValidateTitle(section.Title);
                ValidateFieldList(
                    section.Columns,
                    "keyValue columns",
                    keyValueBinding,
                    fieldPolicy,
                    definitionSensitivity,
                    catalog);
                break;
            case ReportBlockKinds.Metrics:
                var metricsBinding = RequireBinding(section, bindings);
                ValidateTitle(section.Title);
                ValidateMetricList(
                    section.Metrics,
                    "metrics",
                    metricsBinding,
                    fieldPolicy,
                    definitionSensitivity,
                    catalog);
                break;
            case ReportBlockKinds.Table:
                var tableBinding = RequireBinding(section, bindings);
                ValidateTitle(section.Title);
                ValidateFieldList(
                    section.Columns,
                    "table columns",
                    tableBinding,
                    fieldPolicy,
                    definitionSensitivity,
                    catalog);
                break;
            case ReportBlockKinds.Image:
                ReportingIdentifiers.Validate(section.Asset, "section.asset");
                ReportValidationHelpers.RequireText(
                    section.AltText,
                    200,
                    "image section altText",
                    SectionInvalidCode,
                    plain: true);
                break;
            case ReportBlockKinds.PageBreak:
                break;
            case ReportBlockKinds.Lineage:
                ValidateTitle(section.Title);
                break;
            case ReportBlockKinds.Chart:
                var chartBinding = RequireBinding(section, bindings);
                ValidateTitle(section.Title);
                ValidateMetricList(
                    section.Metrics,
                    "chart metrics",
                    chartBinding,
                    fieldPolicy,
                    definitionSensitivity,
                    catalog);
                if (!ReportChartKinds.IsValid(section.ChartKind))
                {
                    throw Invalid("chartKind must be bar or line.", SectionInvalidCode);
                }

                break;
            default:
                throw Invalid($"Unsupported block kind '{section.Kind}'.", "report.block.unknown");
        }
    }

    private static ReportBinding RequireBinding(
        ReportSectionDefinition section,
        IReadOnlyDictionary<string, ReportBinding> bindings)
    {
        var bindingId = ReportingIdentifiers.Validate(section.BindingId, "section.bindingId");
        if (!bindings.TryGetValue(bindingId, out var binding))
        {
            throw Invalid(
                $"Section references unknown binding '{bindingId}'.",
                "report.binding.not_found");
        }

        return binding;
    }

    private static void ValidateTitle(string? title)
    {
        ReportValidationHelpers.OptionalText(
            title,
            ReportingLimits.MaxTitleLength,
            "section title",
            SectionInvalidCode,
            plain: true);
    }

    private static void ValidateFieldList(
        IReadOnlyList<string>? fields,
        string label,
        ReportBinding binding,
        string fieldPolicy,
        string definitionSensitivity,
        ReportCatalog? catalog)
    {
        var names = ValidateIdentifierList(fields, label, ReportingLimits.MaxTableColumns);
        if (catalog is null)
        {
            return;
        }

        var dataset = catalog.FindDataset(binding.Provider)
            ?? throw Invalid(
                $"Binding '{binding.Id}' references unknown provider '{binding.Provider}'.",
                "report.binding.not_found");
        foreach (var name in names)
        {
            var field = dataset.Fields.FirstOrDefault(item =>
                string.Equals(item.Name, name, StringComparison.Ordinal))
                ?? throw Invalid(
                    $"{label} references unknown field '{name}'.",
                    "report.field.not_found");
            EnsureFieldAllowed(field, name, fieldPolicy, definitionSensitivity);
        }
    }

    private static void ValidateMetricList(
        IReadOnlyList<string>? fields,
        string label,
        ReportBinding binding,
        string fieldPolicy,
        string definitionSensitivity,
        ReportCatalog? catalog)
    {
        var names = ValidateIdentifierList(fields, label, ReportingLimits.MaxMetrics);
        if (catalog is null)
        {
            return;
        }

        var dataset = catalog.FindDataset(binding.Provider)
            ?? throw Invalid(
                $"Binding '{binding.Id}' references unknown provider '{binding.Provider}'.",
                "report.binding.not_found");
        foreach (var name in names)
        {
            var field = dataset.Fields.FirstOrDefault(item =>
                string.Equals(item.Name, name, StringComparison.Ordinal))
                ?? throw Invalid(
                    $"{label} references unknown field '{name}'.",
                    "report.field.not_found");
            EnsureFieldAllowed(field, name, fieldPolicy, definitionSensitivity);
        }
    }

    private static void EnsureFieldAllowed(
        ReportFieldDescriptor field,
        string name,
        string fieldPolicy,
        string definitionSensitivity)
    {
        if (!field.Reportable)
        {
            throw Invalid(
                $"Field '{name}' is not reportable.",
                "report.field.not_allowed");
        }

        if (field.Sensitivity == ReportSensitivities.Restricted
            || (field.Sensitivity == ReportSensitivities.Confidential
                && string.Equals(
                    fieldPolicy,
                    ReportFieldPolicies.ProviderDefault,
                    StringComparison.Ordinal)))
        {
            throw Invalid(
                $"Field '{name}' is not allowed by the approved field policy.",
                "report.field.not_allowed");
        }

        if (SensitivityRank(field.Sensitivity) > SensitivityRank(definitionSensitivity))
        {
            throw Invalid(
                $"Definition sensitivity cannot lower field '{name}' classification.",
                "report.field.not_allowed");
        }
    }

    private static int SensitivityRank(string sensitivity) => sensitivity switch
    {
        ReportSensitivities.Public => 0,
        ReportSensitivities.Internal => 1,
        ReportSensitivities.Confidential => 2,
        ReportSensitivities.Restricted => 3,
        _ => 3,
    };

    private static IReadOnlyList<string> ValidateIdentifierList(
        IReadOnlyList<string>? values,
        string label,
        int maxCount)
    {
        if (values is null || values.Count == 0 || values.Count > maxCount)
        {
            throw Invalid(
                $"{label} must contain 1 to {maxCount} entries.",
                SectionInvalidCode);
        }

        var result = new List<string>(values.Count);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var value in values)
        {
            var name = ReportingIdentifiers.Validate(value, label, SectionInvalidCode);
            if (!seen.Add(name))
            {
                throw Invalid($"{label} contains duplicate '{name}'.", SectionInvalidCode);
            }

            result.Add(name);
        }

        return result;
    }

    private static ReportingValidationException Invalid(string message, string code) =>
        new(message, code);
}
