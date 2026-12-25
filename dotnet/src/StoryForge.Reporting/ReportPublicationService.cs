namespace StoryForge.Reporting;

/// <summary>
/// Publication boundary for versioned definitions, templates and branding.
/// Combines domain validation with the catalog, renderer capabilities, stored
/// template versions and organization branding before persistence.
/// </summary>
public sealed class ReportPublicationService
{
    private readonly ReportingStore _store;
    private readonly ReportCatalog _catalog;
    private readonly IReadOnlyList<ReportRendererCapabilities> _renderers;

    public ReportPublicationService(
        ReportingStore store,
        ReportCatalog? catalog = null,
        IReadOnlyList<ReportRendererCapabilities>? renderers = null)
    {
        ArgumentNullException.ThrowIfNull(store);
        _store = store;
        _catalog = catalog ?? ReportCatalogDefaults.Create();
        _renderers = renderers ?? ReportRendererDefaults.Create();
    }

    public ReportCatalog Catalog => _catalog;

    public IReadOnlyList<ReportRendererCapabilities> Renderers => _renderers;

    public ReportDefinitionVersionRecord CreateDefinitionDraft(
        ReportDefinition definition,
        DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(definition);
        if (definition.Version <= 0)
        {
            definition = definition with
            {
                Version = NextDefinitionVersion(
                    definition.OrganizationId,
                    definition.ReportKey),
            };
        }

        ValidateDefinition(definition, requirePublishedTemplate: false);
        return _store.CreateDefinitionDraft(definition, now);
    }

    public ReportDefinitionVersionRecord? UpdateDefinitionDraft(
        ReportDefinition definition,
        DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(definition);
        ValidateDefinition(definition, requirePublishedTemplate: false);
        return _store.UpdateDefinitionDraft(definition, now);
    }

    public ReportDefinitionVersionRecord? PublishDefinition(
        string organizationId,
        string reportKey,
        int version,
        DateTimeOffset now)
    {
        var current = _store.GetDefinitionVersion(organizationId, reportKey, version);
        if (current is null)
        {
            return null;
        }

        if (string.Equals(
                current.Definition.Status,
                ReportDefinitionStatuses.Published,
                StringComparison.Ordinal))
        {
            return current;
        }

        ValidateDefinition(current.Definition, requirePublishedTemplate: true);
        return _store.PublishDefinitionVersion(organizationId, reportKey, version, now);
    }

    public ReportDefinitionVersionRecord? ArchiveDefinition(
        string organizationId,
        string reportKey,
        int version,
        DateTimeOffset now) =>
        _store.ArchiveDefinitionVersion(organizationId, reportKey, version, now);

    public ReportDefinitionVersionRecord? GetDefinitionVersion(
        string organizationId,
        string reportKey,
        int version) =>
        _store.GetDefinitionVersion(organizationId, reportKey, version);

    public IReadOnlyList<ReportDefinitionVersionRecord> ListDefinitionVersions(
        string organizationId,
        string? reportKey = null) =>
        _store.ListDefinitionVersions(organizationId, reportKey);

    public ReportDefinitionVersionRecord? GetLatestDefinition(
        string organizationId,
        string reportKey)
    {
        var versions = _store.ListDefinitionVersions(organizationId, reportKey);
        return versions.Count == 0 ? null : versions[0];
    }

    public ReportTemplateVersionRecord CreateTemplateDraft(
        ReportTemplate template,
        DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(template);
        if (template.Version <= 0)
        {
            template = template with
            {
                Version = NextTemplateVersion(template.OrganizationId, template.TemplateKey),
            };
        }

        ValidateTemplate(template);
        return _store.CreateTemplateDraft(template, now);
    }

    public ReportTemplateVersionRecord? UpdateTemplateDraft(
        ReportTemplate template,
        DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(template);
        ValidateTemplate(template);
        return _store.UpdateTemplateDraft(template, now);
    }

    public ReportTemplateVersionRecord? PublishTemplate(
        string organizationId,
        string templateKey,
        int version,
        DateTimeOffset now)
    {
        var current = _store.GetTemplateVersion(organizationId, templateKey, version);
        if (current is null)
        {
            return null;
        }

        if (string.Equals(
                current.Template.Status,
                ReportDefinitionStatuses.Published,
                StringComparison.Ordinal))
        {
            return current;
        }

        ValidateTemplate(current.Template);
        return _store.PublishTemplateVersion(organizationId, templateKey, version, now);
    }

    public ReportTemplateVersionRecord? ArchiveTemplate(
        string organizationId,
        string templateKey,
        int version,
        DateTimeOffset now) =>
        _store.ArchiveTemplateVersion(organizationId, templateKey, version, now);

    public ReportTemplateVersionRecord? GetTemplateVersion(
        string organizationId,
        string templateKey,
        int version) =>
        _store.GetTemplateVersion(organizationId, templateKey, version);

    public IReadOnlyList<ReportTemplateVersionRecord> ListTemplateVersions(
        string organizationId,
        string? templateKey = null) =>
        _store.ListTemplateVersions(organizationId, templateKey);

    public ReportTemplateVersionRecord? GetLatestTemplate(
        string organizationId,
        string templateKey)
    {
        var versions = _store.ListTemplateVersions(organizationId, templateKey);
        return versions.Count == 0 ? null : versions[0];
    }

    public ReportBrandingRecord? GetBrandingRecord(string organizationId) =>
        _store.GetBranding(organizationId);

    public ReportBranding GetBranding(string organizationId) =>
        _store.GetBranding(organizationId)?.Branding
        ?? ReportBrandingDefaults.Create(
            ReportingIdentifiers.Validate(organizationId, nameof(organizationId)));

    public ReportBrandingRecord SetBranding(
        ReportBranding branding,
        DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(branding);
        ReportBrandingValidator.Validate(branding);
        return _store.SetBranding(branding, now);
    }

    public ReportProjectTemplateOverrideRecord SetProjectTemplateOverride(
        string organizationId,
        string projectId,
        string templateKey,
        int templateVersion,
        DateTimeOffset now)
    {
        var template = _store.GetTemplateVersion(organizationId, templateKey, templateVersion);
        if (template is null
            || !string.Equals(
                template.Template.Status,
                ReportDefinitionStatuses.Published,
                StringComparison.Ordinal))
        {
            throw new ReportingValidationException(
                "Project template overrides must reference a published organization template.",
                "report.project-template.not-found");
        }

        return _store.SetProjectTemplateOverride(
            organizationId,
            projectId,
            templateKey,
            templateVersion,
            now);
    }

    public ReportProjectTemplateOverrideRecord? GetProjectTemplateOverride(
        string organizationId,
        string projectId) =>
        _store.GetProjectTemplateOverride(organizationId, projectId);

    private void ValidateDefinition(
        ReportDefinition definition,
        bool requirePublishedTemplate)
    {
        ReportDefinitionValidator.Validate(definition, _catalog);
        var template = _store.GetTemplateVersion(
                definition.OrganizationId,
                definition.Template.TemplateKey,
                definition.Template.Version)
            ?? throw new ReportingValidationException(
                "The referenced report template version was not found.",
                "report.template.not_found");
        if (requirePublishedTemplate
            && !string.Equals(
                template.Template.Status,
                ReportDefinitionStatuses.Published,
                StringComparison.Ordinal))
        {
            throw new ReportingValidationException(
                "The referenced report template version must be published.",
                "report.template.not-published");
        }

        if (string.Equals(
                template.Template.Status,
                ReportDefinitionStatuses.Archived,
                StringComparison.Ordinal))
        {
            throw new ReportingValidationException(
                "Archived report template versions cannot be used by definitions.",
                "report.template.incompatible");
        }

        ValidateTemplate(template.Template);
        ReportCompatibilityValidator.ValidateTemplate(definition, template.Template);
        ReportCompatibilityValidator.ValidateRenderers(definition, _renderers);
    }

    private void ValidateTemplate(ReportTemplate template)
    {
        ReportingIdentifiers.Validate(template.OrganizationId, "organizationId");
        var branding = _store.GetBranding(template.OrganizationId)?.Branding
            ?? ReportBrandingDefaults.Create(template.OrganizationId);
        ReportTemplateValidator.Validate(template, branding);
        ReportCompatibilityValidator.ValidateTemplateCapabilities(template, _renderers, branding);
    }

    private int NextDefinitionVersion(string organizationId, string reportKey)
    {
        ReportingIdentifiers.Validate(organizationId, nameof(organizationId));
        ReportingIdentifiers.Validate(reportKey, nameof(reportKey));
        var next = _store.ListDefinitionVersions(organizationId, reportKey)
            .Select(record => record.Definition.Version)
            .DefaultIfEmpty(0)
            .Max() + 1;
        if (next > ReportingLimits.MaxVersion)
        {
            throw new ReportingValidationException(
                "The report definition has reached the maximum version.",
                "report.limit.exceeded");
        }

        return next;
    }

    private int NextTemplateVersion(string organizationId, string templateKey)
    {
        ReportingIdentifiers.Validate(organizationId, nameof(organizationId));
        ReportingIdentifiers.Validate(templateKey, nameof(templateKey));
        var next = _store.ListTemplateVersions(organizationId, templateKey)
            .Select(record => record.Template.Version)
            .DefaultIfEmpty(0)
            .Max() + 1;
        if (next > ReportingLimits.MaxVersion)
        {
            throw new ReportingValidationException(
                "The report template has reached the maximum version.",
                "report.limit.exceeded");
        }

        return next;
    }
}
