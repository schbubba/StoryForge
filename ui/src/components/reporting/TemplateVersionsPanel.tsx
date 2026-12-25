import type { ReportTemplateVersion } from '../../api/client';
import { BusyButton } from '../Feedback';
import { StatusBadge } from '../StatusBadge';
import { when } from '../../lib/format';
import type { templateKeyDraft } from '../../lib/reporting';

export function TemplateVersionsPanel({
  groups,
  activeKey,
  selectedRecord,
  mode,
  canManage,
  actionBusy,
  onSelectKey,
  onChoose,
  onPublish,
  onArchive,
  onNewVersion,
}: {
  groups: ReturnType<typeof templateKeyDraft>;
  activeKey: string;
  selectedRecord: ReportTemplateVersion | null;
  mode: 'selected' | 'create' | 'newVersion';
  canManage: boolean;
  actionBusy: string | null;
  onSelectKey: (key: string) => void;
  onChoose: (record: ReportTemplateVersion) => void;
  onPublish: () => void;
  onArchive: () => void;
  onNewVersion: () => void;
}) {
  const status = selectedRecord?.template.status;
  const selectedMode = mode === 'selected';
  const readOnlyNote = !canManage
    ? 'Your session can view report templates but cannot edit or publish them.'
    : 'This version is read-only. Create a new draft version to change the report template.';
  return (
    <section className="card" aria-labelledby="template-versions-heading">
      <h3 id="template-versions-heading">Templates and versions</h3>
      <label className="field">
        <span>Template key</span>
        <select value={activeKey} onChange={(event) => onSelectKey(event.target.value)}>
          {groups.map((group) => (
            <option key={group.key} value={group.key}>
              {group.key} ({group.versions.length} version
              {group.versions.length === 1 ? '' : 's'})
            </option>
          ))}
        </select>
      </label>
      {selectedRecord && (
        <div className="table-wrap" role="region" aria-label="Template versions" tabIndex={0}>
          <table className="table">
            <caption>Versions for {activeKey}</caption>
            <thead>
              <tr>
                <th scope="col">Version</th>
                <th scope="col">Title</th>
                <th scope="col">Status</th>
                <th scope="col">Updated</th>
                <th scope="col">Select</th>
              </tr>
            </thead>
            <tbody>
              {groups
                .find((group) => group.key === activeKey)
                ?.versions.map((record) => {
                  const current = record.template.version === selectedRecord.template.version;
                  return (
                    <tr key={record.template.version} aria-selected={current}>
                      <th scope="row">v{record.template.version}</th>
                      <td>{record.template.title}</td>
                      <td>
                        <StatusBadge status={record.template.status} />
                      </td>
                      <td>{when(record.updatedAt)}</td>
                      <td>
                        <button
                          type="button"
                          disabled={current && selectedMode}
                          onClick={() => onChoose(record)}
                        >
                          View v{record.template.version}
                        </button>
                      </td>
                    </tr>
                  );
                })}
            </tbody>
          </table>
        </div>
      )}
      {selectedRecord && selectedMode && (
        <div className="actions">
          {canManage && status === 'draft' && (
            <>
              <BusyButton
                busy={actionBusy === 'publish'}
                busyLabel="Publishing…"
                onClick={onPublish}
              >
                Publish version
              </BusyButton>
              <BusyButton
                busy={actionBusy === 'archive'}
                busyLabel="Archiving…"
                onClick={onArchive}
              >
                Archive version
              </BusyButton>
            </>
          )}
          {canManage && status === 'published' && (
            <>
              <BusyButton onClick={onNewVersion}>
                New draft version from v{selectedRecord.template.version}
              </BusyButton>
              <BusyButton
                busy={actionBusy === 'archive'}
                busyLabel="Archiving…"
                onClick={onArchive}
              >
                Archive version
              </BusyButton>
            </>
          )}
          {canManage && status === 'archived' && (
            <BusyButton onClick={onNewVersion}>
              New draft version from v{selectedRecord.template.version}
            </BusyButton>
          )}
        </div>
      )}
      {selectedRecord && selectedMode && (!canManage || status !== 'draft') && (
        <p className="muted small">{readOnlyNote}</p>
      )}
    </section>
  );
}
