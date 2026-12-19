import type { Ref } from 'react';
import type { ArtifactVersionSummary } from '../api/client';
import { ArtifactDetail, type ArtifactSelection } from './ArtifactDetail';

interface ArtifactDetailPaneProps {
  detailRef?: Ref<HTMLElement>;
  projectId: string;
  selectedArtifact: string;
  selectedVersion: number;
  versions: ArtifactVersionSummary[];
  compareVersion: number | null;
  actor: string | null;
  scopes: string[] | null;
  permissions?: string[] | null;
  onSelect: (selection: ArtifactSelection) => void;
  onCompareVersionChange: (version: number | null) => void;
  onReviewChanged: () => void;
}

export function ArtifactDetailPane({
  detailRef,
  projectId,
  selectedArtifact,
  selectedVersion,
  versions,
  compareVersion,
  actor,
  scopes,
  permissions = null,
  onSelect,
  onCompareVersionChange,
  onReviewChanged,
}: ArtifactDetailPaneProps) {
  const hasSelection =
    Boolean(selectedArtifact) &&
    Number.isFinite(selectedVersion) &&
    selectedVersion > 0;

  return (
    <div className="artifacts-detail-pane">
      {hasSelection ? (
        <section
          ref={detailRef}
          className="card artifact-browser-detail"
          role="region"
          aria-label="Artifact detail"
          tabIndex={-1}
        >
          <ArtifactDetail
            key={`${projectId}:${selectedArtifact}:${selectedVersion}`}
            projectId={projectId}
            selected={{
              projectId,
              artifactId: selectedArtifact,
              version: selectedVersion,
            }}
            onSelect={onSelect}
            versions={versions}
            compareVersion={compareVersion}
            autoCompare={compareVersion !== null}
            onCompareVersionChange={onCompareVersionChange}
            actor={actor}
            scopes={scopes}
            permissions={permissions}
            onReviewChanged={onReviewChanged}
          />
        </section>
      ) : (
        <section className="card artifact-browser-placeholder">
          <p className="muted">
            Select an artifact version to inspect its lineage, preview
            supported content and compare versions.
          </p>
        </section>
      )}
    </div>
  );
}
