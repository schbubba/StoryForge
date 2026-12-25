import { useState } from 'react';
import { api } from '../api/client';
import {
  EmptyState,
  ErrorNotice,
  LoadingState,
  PermissionDenied,
} from '../components/Feedback';
import { PageHeader } from '../components/PageHeader';
import { SectionNav } from '../components/SectionNav';
import { BrandingPanel } from '../components/reporting/BrandingPanel';
import { DefinitionEditor } from '../components/reporting/DefinitionEditor';
import { ReportGenerationHistory } from '../components/reporting/ReportGenerationHistory';
import { TemplateEditor } from '../components/reporting/TemplateEditor';
import { useOrganization } from '../lib/organizationContext';
import { permissionRequiredText } from '../lib/permissions';
import {
  SessionPermissionsBoundary,
  useSessionPermissions,
} from '../lib/sessionPermissions';
import { useAsyncLoad } from '../lib/useAsyncLoad';

export function ReportingPage() {
  return (
    <SessionPermissionsBoundary>
      <ReportingPageContent />
    </SessionPermissionsBoundary>
  );
}

function ReportingPageContent() {
  const organization = useOrganization();
  const { permissions, can } = useSessionPermissions();
  const canRead = can('reporting.read', 'read');
  const organizationId = organization.activeOrganizationId;
  const [definitionRefresh, setDefinitionRefresh] = useState(0);
  const { data: catalog, error, busy, reload } = useAsyncLoad(
    () => api.reportCatalog(organizationId ?? ''),
    canRead && Boolean(organizationId),
  );

  return (
    <section className="page">
      <PageHeader
        title="Reports"
        description="Organization report definitions, templates, branding and generation history."
      />
      {!canRead ? (
        <PermissionDenied>
          {permissionRequiredText(
            'Viewing reports',
            'reporting.read',
            permissions,
          ) ?? 'Viewing reports needs the reporting.read permission.'}
        </PermissionDenied>
      ) : !organizationId ? (
        <EmptyState>
          Select an active organization to manage report definitions and
          templates.
        </EmptyState>
      ) : (
        <>
          {busy && !catalog && (
            <LoadingState label="Loading report catalog…" />
          )}
          {error && (
            <ErrorNotice
              title="Could not load the report catalog"
              error={error}
              onRetry={reload}
            />
          )}
          {catalog && (
            <>
              <SectionNav
                label="Report sections"
                items={[
                  { id: 'reporting-definitions', label: 'Definitions' },
                  { id: 'reporting-templates', label: 'Templates' },
                  { id: 'reporting-branding', label: 'Branding' },
                  { id: 'reporting-generations', label: 'Generation history' },
                ]}
              />
              <section
                className="card"
                aria-labelledby="reporting-definitions"
              >
                <h2 id="reporting-definitions" tabIndex={-1}>
                  Report definitions
                </h2>
                <p className="muted small">
                  Draft, publish and archive versioned report definitions using
                  catalog-driven data bindings, field controls and report
                  blocks.
                </p>
                <DefinitionEditor
                  organizationId={organizationId}
                  catalog={catalog}
                  refreshToken={definitionRefresh}
                />
              </section>
              <section
                className="card"
                aria-labelledby="reporting-templates"
              >
                <h2 id="reporting-templates" tabIndex={-1}>
                  Report templates
                </h2>
                <p className="muted small">
                  Manage versioned page layout, typography, header and footer
                  settings, logo asset references and allowed blocks.
                </p>
                <TemplateEditor
                  organizationId={organizationId}
                  catalog={catalog}
                  onChanged={() =>
                    setDefinitionRefresh((value) => value + 1)
                  }
                />
              </section>
              <section
                className="card"
                aria-labelledby="reporting-branding"
              >
                <h2 id="reporting-branding" tabIndex={-1}>
                  Report branding
                </h2>
                <p className="muted small">
                  Organization defaults for report colors, header and footer
                  text.
                </p>
                <BrandingPanel organizationId={organizationId} />
              </section>
              <section
                className="card"
                aria-labelledby="reporting-generations"
              >
                <h2 id="reporting-generations" tabIndex={-1}>
                  Generation history
                </h2>
                <p className="muted small">
                  Organization generation jobs, errors, authorized downloads,
                  lineage and version comparison.
                </p>
                <ReportGenerationHistory
                  scope={{ kind: 'organization', organizationId }}
                />
              </section>
            </>
          )}
        </>
      )}
    </section>
  );
}
