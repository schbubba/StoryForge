import type { ReportDefinitionVersion } from '../../api/client';
import { BusyButton } from '../Feedback';
import { StatusBadge } from '../StatusBadge';
import { when } from '../../lib/format';
import type { reportKeyDraft } from '../../lib/reporting';

export function DefinitionVersionsPanel({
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
  groups: ReturnType<typeof reportKeyDraft>;
  activeKey: string;
  selectedRecord: ReportDefinitionVersion | null;
  mode: 'selected' | 'create' | 'newVersion';
  canManage: boolean;
  actionBusy: string | null;
  onSelectKey: (key: string) => void;
  onChoose: (record: ReportDefinitionVersion) => void;
  onPublish: () => void;
  onArchive: () => void;
  onNewVersion: () => void;
}) {
  const status = selectedRecord?.definition.status;
  const selectedMode = mode === 'selected';
  const readOnlyNote = !canManage
    ? 'Your session can view report definitions but cannot edit or publish them.'
    : 'This version is read-only. Create a new draft version to change the report definition.';
  return (
    <section className="card" aria-labelledby="definition-versions-heading">
      <h3 id="definition-versions-heading">Definitions and versions</h3>
      <label className="field">
        <span>Report key</span>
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
        <div className="table-wrap" role="region" aria-label="Definition versions" tabIndex={0}>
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
                  const current =
                    record.definition.version === selectedRecord.definition.version;
                  return (
                    <tr key={record.definition.version} aria-selected={current}>
                      <th scope="row">v{record.definition.version}</th>
                      <td>{record.definition.title}</td>
                      <td>
                        <StatusBadge status={record.definition.status} />
                      </td>
                      <td>{when(record.updatedAt)}</td>
                      <td>
                        <button
                          type="button"
                          disabled={current && selectedMode}
                          onClick={() => onChoose(record)}
                        >
                          View v{record.definition.version}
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
                New draft version from v{selectedRecord.definition.version}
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
              New draft version from v{selectedRecord.definition.version}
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
