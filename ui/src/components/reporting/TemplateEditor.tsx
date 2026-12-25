import { useEffect, useState } from 'react';
import {
  api,
  type ReportCatalogResponse,
  type ReportTemplate,
  type ReportTemplateVersion,
} from '../../api/client';
import {
  BusyButton,
  EmptyState,
  ErrorNotice,
  LoadingState,
  PermissionDenied,
  errorState,
  type ErrorState,
} from '../Feedback';
import { ConfirmDialog } from '../ConfirmDialog';
import { permissionRequiredText } from '../../lib/permissions';
import { useSessionPermissions } from '../../lib/sessionPermissions';
import { useAsyncLoad } from '../../lib/useAsyncLoad';
import {
  newReportTemplate,
  reportStatusLabels,
  templateKeyDraft,
} from '../../lib/reporting';
import { TemplateVersionsPanel } from './TemplateVersionsPanel';
import { TemplateCreateForm } from './TemplateCreateForm';
import { TemplateForm } from './TemplateForm';

type Mode = 'selected' | 'create' | 'newVersion';

const identifierPattern = /^[A-Za-z][A-Za-z0-9_-]*(?:\.[A-Za-z0-9_-]+)*$/;

const cloneTemplate = (template: ReportTemplate): ReportTemplate =>
  JSON.parse(JSON.stringify(template)) as ReportTemplate;

export function TemplateEditor({
  organizationId,
  catalog,
  onChanged,
}: {
  organizationId: string;
  catalog: ReportCatalogResponse;
  onChanged?: () => void;
}) {
  const { permissions, can } = useSessionPermissions();
  const canRead = can('reporting.read', 'read');
  const canManage = can('reporting.manage', 'admin');
  const { data, error, busy, reload } = useAsyncLoad(
    () => api.reportTemplates(organizationId),
    canRead,
  );
  const [selectedKey, setSelectedKey] = useState('');
  const [selectedVersion, setSelectedVersion] = useState<number | null>(null);
  const [mode, setMode] = useState<Mode>('selected');
  const [draft, setDraft] = useState<ReportTemplate | null>(null);
  const [fontsText, setFontsText] = useState('');
  const [actionBusy, setActionBusy] = useState<string | null>(null);
  const [actionError, setActionError] = useState<ErrorState | null>(null);
  const [actionStatus, setActionStatus] = useState<string | null>(null);
  const [validation, setValidation] = useState<string | null>(null);
  const [confirm, setConfirm] = useState<'publish' | 'archive' | null>(null);
  const [newKey, setNewKey] = useState('');
  const [newTitle, setNewTitle] = useState('');

  const templates: ReportTemplateVersion[] = data ?? [];
  const groups = templateKeyDraft(templates);
  const activeGroup = groups.find((group) => group.key === selectedKey) ?? groups[0];
  const selectedRecord =
    activeGroup?.versions.find((record) => record.template.version === selectedVersion) ??
    activeGroup?.versions[0];
  const selectedId = selectedRecord
    ? `${selectedRecord.template.templateKey}:${selectedRecord.template.version}:${selectedRecord.updatedAt}`
    : '';
  const readOnly =
    !canManage || (mode === 'selected' && selectedRecord?.template.status !== 'draft');

  useEffect(() => {
    if (mode === 'selected') {
      setDraft(selectedRecord ? cloneTemplate(selectedRecord.template) : null);
    }
  }, [mode, selectedId, selectedRecord]);

  useEffect(() => {
    setFontsText(draft?.typography.fontFamilies.join(', ') ?? '');
  }, [draft?.templateKey, draft?.version, mode]);

  const clearMessages = () => {
    setActionError(null);
    setActionStatus(null);
    setValidation(null);
  };

  const chooseRecord = (record: ReportTemplateVersion) => {
    setMode('selected');
    setSelectedKey(record.template.templateKey);
    setSelectedVersion(record.template.version);
    clearMessages();
  };

  const startCreate = () => {
    setMode('create');
    setItemDefaults();
    setNewKey('');
    setNewTitle('');
  };

  function setItemDefaults() {
    clearMessages();
  }

  const startNewVersion = () => {
    if (!selectedRecord) {
      return;
    }
    const copy = cloneTemplate(selectedRecord.template);
    copy.version = 0;
    copy.status = 'draft';
    setMode('newVersion');
    setDraft(copy);
    clearMessages();
  };

  const createTemplate = async () => {
    const key = newKey.trim();
    const title = newTitle.trim();
    if (!identifierPattern.test(key)) {
      setValidation(
        'Template key must start with a letter and use letters, digits, underscores, hyphens or dots.',
      );
      return;
    }
    if (!title) {
      setValidation('Enter a title for the report template.');
      return;
    }
    const supportedBlocks = catalog.catalog.supportedBlocks;
    if (supportedBlocks.length === 0) {
      setValidation('The catalog does not list any supported block kinds.');
      return;
    }
    setValidation(null);
    setActionBusy('save');
    setActionError(null);
    try {
      const created = await api.createReportTemplate(
        organizationId,
        newReportTemplate({
          organizationId,
          templateKey: key,
          title,
          allowedBlocks: [...supportedBlocks],
        }),
      );
      setActionStatus(
        `Created draft ${created.template.templateKey} v${created.template.version}.`,
      );
      setSelectedKey(created.template.templateKey);
      setSelectedVersion(created.template.version);
      setMode('selected');
      reload();
      onChanged?.();
    } catch (cause) {
      setActionError(errorState(cause, reload));
    } finally {
      setActionBusy(null);
    }
  };

  const saveDraft = async () => {
    if (!draft || !canManage) {
      return;
    }
    if (!draft.title.trim()) {
      setValidation('Enter a title for the report template.');
      return;
    }
    if (draft.allowedBlocks.length === 0) {
      setValidation('Allow at least one block kind.');
      return;
    }
    const families = fontsText
      .split(',')
      .map((family) => family.trim())
      .filter(Boolean);
    if (families.length === 0) {
      setValidation('Enter at least one font family.');
      return;
    }
    setValidation(null);
    setActionBusy('save');
    setActionError(null);
    try {
      const payload: ReportTemplate = {
        ...draft,
        title: draft.title.trim(),
        headerText: draft.headerText?.trim() || null,
        footerText: draft.footerText?.trim() || null,
        logoAssetId: draft.logoAssetId?.trim() || null,
        typography: { ...draft.typography, fontFamilies: families },
      };
      const saved =
        mode === 'newVersion'
          ? await api.createReportTemplateVersion(
              organizationId,
              payload.templateKey,
              payload,
            )
          : await api.updateReportTemplateDraft(
              organizationId,
              payload.templateKey,
              payload.version,
              payload,
            );
      setActionStatus(
        `Saved draft ${saved.template.templateKey} v${saved.template.version}.`,
      );
      setSelectedKey(saved.template.templateKey);
      setSelectedVersion(saved.template.version);
      setMode('selected');
      reload();
      onChanged?.();
    } catch (cause) {
      setActionError(errorState(cause, reload));
    } finally {
      setActionBusy(null);
    }
  };

  const publishOrArchive = async () => {
    if (!selectedRecord || !confirm) {
      return;
    }
    const { templateKey, version } = selectedRecord.template;
    setActionBusy(confirm);
    setActionError(null);
    setActionStatus(null);
    try {
      const updated =
        confirm === 'publish'
          ? await api.publishReportTemplateVersion(organizationId, templateKey, version)
          : await api.archiveReportTemplateVersion(organizationId, templateKey, version);
      setActionStatus(
        `${confirm === 'publish' ? 'Published' : 'Archived'} ${templateKey} v${version} (${reportStatusLabels[updated.template.status]}).`,
      );
      setConfirm(null);
      reload();
      onChanged?.();
    } catch (cause) {
      setConfirm(null);
      setActionError(errorState(cause, reload));
    } finally {
      setActionBusy(null);
    }
  };

  if (!canRead) {
    return (
      <PermissionDenied>
        {permissionRequiredText(
          'Viewing report templates',
          'reporting.read',
          permissions,
        ) ?? 'Viewing report templates needs the reporting.read permission.'}
      </PermissionDenied>
    );
  }

  return (
    <div className="report-template-editor">
      <div className="actions">
        <BusyButton
          busy={busy && templates.length > 0}
          busyLabel="Refreshing…"
          onClick={reload}
        >
          Refresh templates
        </BusyButton>
        {canManage && (
          <BusyButton className="primary" onClick={startCreate}>
            New template
          </BusyButton>
        )}
      </div>
      {busy && templates.length === 0 && (
        <LoadingState label="Loading report templates…" />
      )}
      {error && (
        <ErrorNotice
          title="Could not load report templates"
          error={error}
          onRetry={reload}
        />
      )}
      {actionError && (
        <ErrorNotice
          title="Report template action failed"
          error={actionError}
          onRetry={() => {
            setActionError(null);
            reload();
          }}
          retryLabel="Reload latest"
        />
      )}
      {actionStatus && (
        <p className="notice notice-success" role="status">
          {actionStatus}
        </p>
      )}
      {groups.length > 0 && (
        <TemplateVersionsPanel
          groups={groups}
          activeKey={activeGroup?.key ?? ''}
          selectedRecord={selectedRecord ?? null}
          mode={mode}
          canManage={canManage}
          actionBusy={actionBusy}
          onSelectKey={(key) => {
            const group = groups.find((item) => item.key === key);
            if (group?.versions[0]) {
              chooseRecord(group.versions[0]);
            }
          }}
          onChoose={chooseRecord}
          onPublish={() => setConfirm('publish')}
          onArchive={() => setConfirm('archive')}
          onNewVersion={startNewVersion}
        />
      )}
      {mode === 'create' && (
        <TemplateCreateForm
          newKey={newKey}
          newTitle={newTitle}
          validation={validation}
          busy={actionBusy === 'save'}
          onKeyChange={setNewKey}
          onTitleChange={setNewTitle}
          onCreate={() => void createTemplate()}
          onCancel={() => {
            setMode('selected');
            setValidation(null);
          }}
        />
      )}
      {mode !== 'create' && !draft && groups.length === 0 && !busy && !error && (
        <EmptyState>No report templates yet.</EmptyState>
      )}
      {mode !== 'create' && draft && (
        <TemplateForm
          draft={draft}
          catalog={catalog}
          fontsText={fontsText}
          readOnly={readOnly}
          mode={mode}
          sourceVersion={selectedRecord?.template.version}
          actionBusy={actionBusy}
          validation={validation}
          onChange={setDraft}
          onFontsTextChange={setFontsText}
          onSave={() => void saveDraft()}
          onCancelNewVersion={() => {
            setMode('selected');
            setValidation(null);
          }}
        />
      )}
      <ConfirmDialog
        open={confirm !== null}
        title={confirm === 'publish' ? 'Publish template version' : 'Archive template version'}
        confirmLabel={confirm === 'publish' ? 'Publish' : 'Archive'}
        busy={actionBusy === confirm}
        busyLabel={confirm === 'publish' ? 'Publishing…' : 'Archiving…'}
        danger={confirm === 'archive'}
        onConfirm={() => void publishOrArchive()}
        onCancel={() => setConfirm(null)}
      >
        {confirm === 'publish'
          ? `Publish ${selectedRecord?.template.templateKey} v${selectedRecord?.template.version}? Published templates can be pinned by definitions and selected for projects.`
          : `Archive ${selectedRecord?.template.templateKey} v${selectedRecord?.template.version}? Archived templates cannot be pinned by new definitions or generations.`}
      </ConfirmDialog>
    </div>
  );
}
