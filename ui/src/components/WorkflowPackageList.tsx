import type { WorkflowDetail, WorkflowSummary } from '../api/client';
import { BusyButton, EmptyState } from './Feedback';
import { WorkflowPackageScopeLabel } from './WorkflowPackageScopeLabel';
import { WorkflowPackageTags } from './WorkflowPackageTags';

interface WorkflowPackageListProps {
  packages: WorkflowSummary[];
  selected: WorkflowDetail | null;
  openingId: string | null;
  showEmptyState: boolean;
  onOpen: (item: WorkflowSummary) => void;
}

export function WorkflowPackageList({
  packages,
  selected,
  openingId,
  showEmptyState,
  onOpen,
}: WorkflowPackageListProps) {
  return (
    <ul className="package-list">
      {packages.map((item) => {
        const key = `${item.id}@${item.version}`;
        const opening = openingId === key;
        return (
          <li key={key}>
            <BusyButton
              className={
                selected?.id === item.id ? 'package-card selected' : 'package-card'
              }
              busy={opening}
              disabled={openingId !== null}
              onClick={() => void onOpen(item)}
            >
              <span className="package-name">{item.name}</span>
              <span className="muted">
                {item.id}@{item.version}
              </span>
              <span className="package-scope-row">
                <WorkflowPackageScopeLabel scope={item.scope} />
              </span>
              <span className="package-description">{item.description}</span>
              <WorkflowPackageTags
                category={item.category}
                subcategory={item.subcategory}
                fallbackLabel={item.metadata.domain}
              />
              {opening && <span className="muted small">Loading details…</span>}
            </BusyButton>
          </li>
        );
      })}
      {packages.length === 0 && showEmptyState && (
        <li>
          <EmptyState>No valid workflow packages were found.</EmptyState>
        </li>
      )}
    </ul>
  );
}
