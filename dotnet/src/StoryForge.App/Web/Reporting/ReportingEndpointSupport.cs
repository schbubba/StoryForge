using System.Text.Json;
using Microsoft.AspNetCore.Http;
using StoryForge.App.Audit;
using StoryForge.App.Web.Workflows;
using StoryForge.Reporting;
using StoryForge.Reporting.Audit;

namespace StoryForge.App.Web.Reporting;

/// <summary>Response envelope for organization branding defaults.</summary>
public sealed record ReportBrandingResponseDto(
    ReportBranding Branding,
    DateTimeOffset? UpdatedAt);

/// <summary>Catalog metadata and generation formats available to a report editor.</summary>
public sealed record ReportCatalogResponseDto(
    ReportCatalog Catalog,
    IReadOnlyList<string> Formats);

/// <summary>Request body for a controlled project template override.</summary>
public sealed record ReportProjectTemplateOverrideRequestDto(
    string TemplateKey,
    int TemplateVersion);

internal static class ReportingEndpointSupport
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = true,
    };

    public static IResult Error(string? code, int statusCode) =>
        Results.Json(ReportingErrorContract.ProblemFor(code), statusCode: statusCode);

    public static IResult OkOrNotFound<T>(T? value)
        where T : class =>
        value is null
            ? Error(ReportingErrorCodes.NotFound, StatusCodes.Status404NotFound)
            : Results.Ok(value);

    public static IResult FromException(Exception exception) => exception switch
    {
        ReportingConflictException conflict => Error(conflict.Code, StatusCodes.Status409Conflict),
        ReportingValidationException validation
            when string.Equals(
                validation.Code,
                ReportingErrorCodes.GenerationForbidden,
                StringComparison.Ordinal) =>
            Error(validation.Code, StatusCodes.Status403Forbidden),
        ReportingValidationException validation => Error(validation.Code, StatusCodes.Status400BadRequest),
        ReportingNotFoundException notFound => Error(notFound.Code, StatusCodes.Status404NotFound),
        ReportingException reporting => Error(reporting.Code, StatusCodes.Status400BadRequest),
        ArgumentException => Error(ReportingErrorCodes.NotFound, StatusCodes.Status404NotFound),
        _ => Error(ReportingErrorCodes.RequestFailed, StatusCodes.Status500InternalServerError),
    };

    public static async Task<(T? Value, IResult? Error)> ReadOptionalJsonAsync<T>(
        HttpContext context)
        where T : class
    {
        if (context.Request.ContentLength is null or 0)
        {
            return (null, null);
        }

        return await ReadJsonAsync<T>(context);
    }

    public static async Task<(T? Value, IResult? Error)> ReadJsonAsync<T>(HttpContext context)
        where T : class
    {
        try
        {
            var value = await JsonSerializer.DeserializeAsync<T>(
                context.Request.Body,
                Json,
                context.RequestAborted);
            return value is null
                ? (null, Error(ReportingErrorCodes.RequestInvalid, StatusCodes.Status400BadRequest))
                : (value, null);
        }
        catch (JsonException)
        {
            return (null, Error(ReportingErrorCodes.RequestInvalid, StatusCodes.Status400BadRequest));
        }
    }

    public static ReportDefinition NormalizeDefinition(
        string organizationId,
        string? reportKey,
        int? version,
        ReportDefinition definition)
    {
        if (!string.IsNullOrWhiteSpace(definition.OrganizationId)
            && !string.Equals(definition.OrganizationId, organizationId, StringComparison.Ordinal))
        {
            throw new ReportingValidationException(
                "Definition organization does not match the route.",
                "report.scope.invalid");
        }

        if (reportKey is not null
            && !string.IsNullOrWhiteSpace(definition.ReportKey)
            && !string.Equals(definition.ReportKey, reportKey, StringComparison.Ordinal))
        {
            throw new ReportingValidationException(
                "Definition key does not match the route.",
                "report.identifier.invalid");
        }

        if (version is not null && definition.Version != 0 && definition.Version != version.Value)
        {
            throw new ReportingValidationException(
                "Definition version does not match the route.",
                "report.version.invalid");
        }

        return definition with
        {
            OrganizationId = organizationId,
            ReportKey = reportKey ?? definition.ReportKey,
            Version = version ?? definition.Version,
            Status = ReportDefinitionStatuses.Draft,
        };
    }

    public static ReportTemplate NormalizeTemplate(
        string organizationId,
        string? templateKey,
        int? version,
        ReportTemplate template)
    {
        if (!string.IsNullOrWhiteSpace(template.OrganizationId)
            && !string.Equals(template.OrganizationId, organizationId, StringComparison.Ordinal))
        {
            throw new ReportingValidationException(
                "Template organization does not match the route.",
                "report.scope.invalid");
        }

        if (templateKey is not null
            && !string.IsNullOrWhiteSpace(template.TemplateKey)
            && !string.Equals(template.TemplateKey, templateKey, StringComparison.Ordinal))
        {
            throw new ReportingValidationException(
                "Template key does not match the route.",
                "report.identifier.invalid");
        }

        if (version is not null && template.Version != 0 && template.Version != version.Value)
        {
            throw new ReportingValidationException(
                "Template version does not match the route.",
                "report.version.invalid");
        }

        return template with
        {
            OrganizationId = organizationId,
            TemplateKey = templateKey ?? template.TemplateKey,
            Version = version ?? template.Version,
            Status = ReportDefinitionStatuses.Draft,
        };
    }

    public static ReportBranding NormalizeBranding(
        string organizationId,
        ReportBranding branding)
    {
        if (!string.IsNullOrWhiteSpace(branding.OrganizationId)
            && !string.Equals(branding.OrganizationId, organizationId, StringComparison.Ordinal))
        {
            throw new ReportingValidationException(
                "Branding organization does not match the route.",
                "report.scope.invalid");
        }

        return branding with { OrganizationId = organizationId };
    }

    public static IReadOnlyList<string> DefinitionChangedFields(
        ReportDefinition? previous,
        ReportDefinition current)
    {
        if (previous is null)
        {
            return ["definition"];
        }

        var fields = new List<string>();
        AddIfChanged(fields, "title", previous.Title, current.Title);
        AddIfChanged(fields, "scope", previous.Scope.Kind, current.Scope.Kind);
        AddIfChanged(fields, "formats", string.Join(',', previous.Formats), string.Join(',', current.Formats));
        AddIfChanged(fields, "parameters", JsonSerializer.Serialize(previous.Parameters, Json), JsonSerializer.Serialize(current.Parameters, Json));
        AddIfChanged(fields, "bindings", JsonSerializer.Serialize(previous.Bindings, Json), JsonSerializer.Serialize(current.Bindings, Json));
        AddIfChanged(fields, "sections", JsonSerializer.Serialize(previous.Sections, Json), JsonSerializer.Serialize(current.Sections, Json));
        AddIfChanged(fields, "template", $"{previous.Template.TemplateKey}@{previous.Template.Version}", $"{current.Template.TemplateKey}@{current.Template.Version}");
        AddIfChanged(fields, "fieldPolicy", previous.FieldPolicy, current.FieldPolicy);
        AddIfChanged(fields, "sensitivity", previous.Sensitivity, current.Sensitivity);
        AddIfChanged(fields, "reviewPolicy", previous.ReviewPolicy, current.ReviewPolicy);
        return fields.Count == 0 ? ["metadata"] : fields;
    }

    public static IReadOnlyList<string> TemplateChangedFields(
        ReportTemplate? previous,
        ReportTemplate current)
    {
        if (previous is null)
        {
            return ["template"];
        }

        var fields = new List<string>();
        AddIfChanged(fields, "title", previous.Title, current.Title);
        AddIfChanged(fields, "page", JsonSerializer.Serialize(previous.Page, Json), JsonSerializer.Serialize(current.Page, Json));
        AddIfChanged(fields, "typography", JsonSerializer.Serialize(previous.Typography, Json), JsonSerializer.Serialize(current.Typography, Json));
        AddIfChanged(fields, "headerText", previous.HeaderText, current.HeaderText);
        AddIfChanged(fields, "footerText", previous.FooterText, current.FooterText);
        AddIfChanged(fields, "logoAssetId", previous.LogoAssetId, current.LogoAssetId);
        AddIfChanged(fields, "allowedBlocks", string.Join(',', previous.AllowedBlocks), string.Join(',', current.AllowedBlocks));
        return fields.Count == 0 ? ["metadata"] : fields;
    }

    public static void RecordPublished(
        HttpContext context,
        AuditTrail? audit,
        string eventType,
        string organizationId,
        string keyName,
        string key,
        int version,
        IReadOnlyList<string> changedFields,
        string targetType)
    {
        if (audit is null)
        {
            return;
        }

        var targetId = $"{key}:{version}";
        var metadata = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            [keyName] = key,
            ["version"] = version,
            ["changedFields"] = changedFields,
            ["outcome"] = "published",
        };
        var normalized = ReportingAuditContract.Validate(new ReportingAuditEvent(
            eventType,
            organizationId,
            "publish",
            targetType,
            targetId,
            metadata));
        AuditEndpointSupport.Record(
            context,
            audit,
            eventType,
            ReportingAuditEvents.Category,
            "publish",
            "success",
            "info",
            targetType,
            targetId,
            normalized);
    }

    public static void RecordArchived(
        HttpContext context,
        AuditTrail? audit,
        string eventType,
        string organizationId,
        string keyName,
        string key,
        int version,
        string targetType)
    {
        if (audit is null)
        {
            return;
        }

        var targetId = $"{key}:{version}";
        var metadata = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            [keyName] = key,
            ["version"] = version,
            ["outcome"] = "archived",
        };
        var normalized = ReportingAuditContract.Validate(new ReportingAuditEvent(
            eventType,
            organizationId,
            "archive",
            targetType,
            targetId,
            metadata));
        AuditEndpointSupport.Record(
            context,
            audit,
            eventType,
            ReportingAuditEvents.Category,
            "archive",
            "success",
            "info",
            targetType,
            targetId,
            normalized);
    }

    private static void AddIfChanged(
        List<string> fields,
        string name,
        string? previous,
        string? current)
    {
        if (!string.Equals(previous, current, StringComparison.Ordinal))
        {
            fields.Add(name);
        }
    }
}
