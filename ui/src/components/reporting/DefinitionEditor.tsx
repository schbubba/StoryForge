import { useEffect, useRef, useState } from 'react';
import {
  api,
  type ReportCatalogResponse,
  type ReportDefinition,
  type ReportDefinitionVersion,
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
  newReportDefinition,
  publishedTemplates,
  reportKeyDraft,
  reportStatusLabels,
} from '../../lib/reporting';
import { DefinitionVersionsPanel } from './DefinitionVersionsPanel';
import { DefinitionCreateForm } from './DefinitionCreateForm';
import { DefinitionForm } from './DefinitionForm';

type Mode = 'selected' | 'create' | 'newVersion';

const identifierPattern = /^[A-Za-z][A-Za-z0-9_-]*(?:\.[A-Za-z0-9_-]+)*$/;

const cloneDefinition = (definition: ReportDefinition): ReportDefinition =>
  JSON.parse(JSON.stringify(definition)) as ReportDefinition;

export function DefinitionEditor({
  organizationId,
  catalog,
  refreshToken = 0,
}: {
  organizationId: string;
  catalog: ReportCatalogResponse;
  refreshToken?: number;
}) {
  const { permissions, can } = useSessionPermissions();
  const canRead = can('reporting.read', 'read');
  const canManage = can('reporting.manage', 'admin');
  const { data, error, busy, reload } = useAsyncLoad(
    () =>
      Promise.all([
        api.reportDefinitions(organizationId),
        api.reportTemplates(organizationId),
      ]).then(([definitions, templates]) => ({ definitions, templates })),
    canRead,
  );
  const [selectedKey, setSelectedKey] = useState('');
  const [selectedVersion, setSelectedVersion] = useState<number | null>(null);
  const [mode, setMode] = useState<Mode>('selected');
  const [draft, setDraft] = useState<ReportDefinition | null>(null);
  const [actionBusy, setActionBusy] = useState<string | null>(null);
  const [actionError, setActionError] = useState<ErrorState | null>(null);
  const [actionStatus, setActionStatus] = useState<string | null>(null);
  const [validation, setValidation] = useState<string | null>(null);
  const mounted = useRef(false);
  const reloadRef = useRef(reload);
  reloadRef.current = reload;
  const [confirm, setConfirm] = useState<'publish' | 'archive' | null>(null);
  const [newKey, setNewKey] = useState('');
  const [newTitle, setNewTitle] = useState('');
  const [newScope, setNewScope] = useState<'organization' | 'project'>('organization');
  const [newTemplateId, setNewTemplateId] = useState('');
  const [newFormat, setNewFormat] = useState(catalog.formats[0] ?? '');

  const definitions: ReportDefinitionVersion[] = data?.definitions ?? [];
  const templates = data?.templates ?? [];
  const groups = reportKeyDraft(definitions);
  const activeGroup = groups.find((group) => group.key === selectedKey) ?? groups[0];
  const selectedRecord =
    activeGroup?.versions.find((record) => record.definition.version === selectedVersion) ??
    activeGroup?.versions[0];
  const selectedId = selectedRecord
    ? `${selectedRecord.definition.reportKey}:${selectedRecord.definition.version}:${selectedRecord.updatedAt}`
    : '';
  const templatesPublished = publishedTemplates(templates);
  const pinnedTemplate = draft
    ? templates.find(
        (record) =>
          record.template.templateKey === draft.template.templateKey &&
          record.template.version === draft.template.version,
      )?.template ?? null
    : null;
  const readOnly =
    !canManage || (mode === 'selected' && selectedRecord?.definition.status !== 'draft');

  useEffect(() => {
    if (mode === 'selected') {
      setDraft(selectedRecord ? cloneDefinition(selectedRecord.definition) : null);
    }
  }, [mode, selectedId, selectedRecord]);

  useEffect(() => {
    if (!mounted.current) {
      mounted.current = true;
      return;
    }
    reloadRef.current();
  }, [refreshToken]);

  const clearMessages = () => {
    setActionError(null);
    setActionStatus(null);
    setValidation(null);
  };

  const chooseRecord = (record: ReportDefinitionVersion) => {
    setMode('selected');
    setSelectedKey(record.definition.reportKey);
    setSelectedVersion(record.definition.version);
    clearMessages();
  };

  const startCreate = () => {
    setMode('create');
    setNewKey('');
    setNewTitle('');
    setNewScope('organization');
    setNewTemplateId(
      templatesPublished[0]
        ? `${templatesPublished[0].template.templateKey}:${templatesPublished[0].template.version}`
        : '',
    );
    setNewFormat(catalog.formats[0] ?? '');
    clearMessages();
  };

  const startNewVersion = () => {
    if (!selectedRecord) {
      return;
    }
    const copy = cloneDefinition(selectedRecord.definition);
    copy.version = 0;
    copy.status = 'draft';
    setMode('newVersion');
    setDraft(copy);
    clearMessages();
  };

  const createDefinition = async () => {
    const key = newKey.trim();
    const title = newTitle.trim();
    if (!identifierPattern.test(key)) {
      setValidation(
        'Report key must start with a letter and use letters, digits, underscores, hyphens or dots.',
      );
      return;
    }
    if (!title) {
      setValidation('Enter a title for the report definition.');
      return;
    }
    const [templateKey, versionText] = newTemplateId.split(':');
    const templateRecord = templatesPublished.find(
      (record) =>
        record.template.templateKey === templateKey &&
        record.template.version === Number(versionText),
    );
    if (!templateRecord) {
      setValidation('Choose a published template version to pin.');
      return;
    }
    if (!newFormat) {
      setValidation('Choose at least one format supported by the catalog.');
      return;
    }
    setValidation(null);
    setActionBusy('save');
    setActionError(null);
    try {
      const created = await api.createReportDefinition(
        organizationId,
        newReportDefinition({
          organizationId,
          reportKey: key,
          title,
          template: templateRecord.template,
          scopeKind: newScope,
          format: newFormat,
        }),
      );
      setActionStatus(
        `Created draft ${created.definition.reportKey} v${created.definition.version}.`,
      );
      setSelectedKey(created.definition.reportKey);
      setSelectedVersion(created.definition.version);
      setMode('selected');
      reload();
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
      setValidation('Enter a title for the report definition.');
      return;
    }
    if (draft.formats.length === 0) {
      setValidation('Choose at least one format supported by the catalog.');
      return;
    }
    if (draft.sections.length === 0) {
      setValidation('Add at least one report block.');
      return;
    }
    setValidation(null);
    setActionBusy('save');
    setActionError(null);
    try {
      const payload: ReportDefinition = {
        ...draft,
        reportKey: draft.reportKey.trim(),
        title: draft.title.trim(),
      };
      const saved =
        mode === 'newVersion'
          ? await api.createReportDefinitionVersion(
              organizationId,
              payload.reportKey,
              payload,
            )
          : await api.updateReportDefinitionDraft(
              organizationId,
              payload.reportKey,
              payload.version,
              payload,
            );
      setActionStatus(
        `Saved draft ${saved.definition.reportKey} v${saved.definition.version}.`,
      );
      setSelectedKey(saved.definition.reportKey);
      setSelectedVersion(saved.definition.version);
      setMode('selected');
      reload();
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
    const { reportKey, version } = selectedRecord.definition;
    setActionBusy(confirm);
    setActionError(null);
    setActionStatus(null);
    try {
      const updated =
        confirm === 'publish'
          ? await api.publishReportDefinitionVersion(organizationId, reportKey, version)
          : await api.archiveReportDefinitionVersion(organizationId, reportKey, version);
      setActionStatus(
        `${confirm === 'publish' ? 'Published' : 'Archived'} ${reportKey} v${version} (${reportStatusLabels[updated.definition.status]}).`,
      );
      setConfirm(null);
      reload();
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
          'Viewing report definitions',
          'reporting.read',
          permissions,
        ) ?? 'Viewing report definitions needs the reporting.read permission.'}
      </PermissionDenied>
    );
  }

  return (
    <div className="report-definition-editor">
      <div className="actions">
        <BusyButton
          busy={busy && definitions.length > 0}
          busyLabel="Refreshing…"
          onClick={reload}
        >
          Refresh definitions
        </BusyButton>
        {canManage && (
          <BusyButton
            className="primary"
            disabled={templatesPublished.length === 0}
            onClick={startCreate}
          >
            New definition
          </BusyButton>
        )}
      </div>
      {canManage && templatesPublished.length === 0 && (
        <p className="notice notice-warning" role="status">
          Publish an organization template before creating a report definition.
        </p>
      )}
      {busy && definitions.length === 0 && (
        <LoadingState label="Loading report definitions…" />
      )}
      {error && (
        <ErrorNotice
          title="Could not load report definitions"
          error={error}
          onRetry={reload}
        />
      )}
      {actionError && (
        <ErrorNotice
          title="Report definition action failed"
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
        <DefinitionVersionsPanel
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
        <DefinitionCreateForm
          templatesPublished={templatesPublished}
          catalog={catalog}
          newKey={newKey}
          newTitle={newTitle}
          newScope={newScope}
          newTemplateId={newTemplateId}
          newFormat={newFormat}
          validation={validation}
          busy={actionBusy === 'save'}
          onKeyChange={setNewKey}
          onTitleChange={setNewTitle}
          onScopeChange={setNewScope}
          onTemplateChange={setNewTemplateId}
          onFormatChange={setNewFormat}
          onCreate={() => void createDefinition()}
          onCancel={() => {
            setMode('selected');
            setValidation(null);
          }}
        />
      )}
      {mode !== 'create' && !draft && groups.length === 0 && !busy && !error && (
        <EmptyState>No report definitions yet.</EmptyState>
      )}
      {mode !== 'create' && draft && (
        <DefinitionForm
          draft={draft}
          catalog={catalog}
          templatesPublished={templatesPublished}
          pinnedTemplate={pinnedTemplate}
          readOnly={readOnly}
          mode={mode}
          sourceVersion={selectedRecord?.definition.version}
          actionBusy={actionBusy}
          validation={validation}
          onChange={setDraft}
          onSave={() => void saveDraft()}
          onCancelNewVersion={() => {
            setMode('selected');
            setValidation(null);
          }}
        />
      )}
      <ConfirmDialog
        open={confirm !== null}
        title={confirm === 'publish' ? 'Publish definition version' : 'Archive definition version'}
        confirmLabel={confirm === 'publish' ? 'Publish' : 'Archive'}
        busy={actionBusy === confirm}
        busyLabel={confirm === 'publish' ? 'Publishing…' : 'Archiving…'}
        danger={confirm === 'archive'}
        onConfirm={() => void publishOrArchive()}
        onCancel={() => setConfirm(null)}
      >
        {confirm === 'publish'
          ? `Publish ${selectedRecord?.definition.reportKey} v${selectedRecord?.definition.version}? Published versions become available to project reporting and generation.`
          : `Archive ${selectedRecord?.definition.reportKey} v${selectedRecord?.definition.version}? Archived versions cannot be used for new generation.`}
      </ConfirmDialog>
    </div>
  );
}
