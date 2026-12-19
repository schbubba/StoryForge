import { Link } from 'react-router-dom';
import type { ArtifactDecision } from '../api/client';
import { ArtifactDecisionPanel } from './ArtifactDecisionPanel';
import { ArtifactRatingPanel } from './ArtifactRatingPanel';
import { ArtifactRevisionPanel } from './ArtifactRevisionPanel';

interface ArtifactReviewPanelProps {
  projectId: string;
  artifactId: string;
  version: number;
  decision: ArtifactDecision | null;
  onDecisionRecorded: (decision: ArtifactDecision) => void;
  onDecisionConflict?: () => void;
  onOpenVersion: (version: number) => void;
  onRevisionChanged: () => void;
  onArtifactsChanged?: () => void;
}

export function ArtifactReviewPanel({
  projectId,
  artifactId,
  version,
  decision,
  onDecisionRecorded,
  onDecisionConflict,
  onOpenVersion,
  onRevisionChanged,
  onArtifactsChanged,
}: ArtifactReviewPanelProps) {
  return (
    <section
      className="artifact-review"
      aria-labelledby="artifact-review-heading"
    >
      <h4 id="artifact-review-heading">Review, ratings and revisions</h4>
      <p className="muted small">
        Artifact review actions are separate from run approvals. They do not
        release a run; use <Link to="/approvals">Approvals</Link> for run
        approval steps.
      </p>
      <ArtifactDecisionPanel
        projectId={projectId}
        artifactId={artifactId}
        version={version}
        decision={decision}
        onRecorded={onDecisionRecorded}
        onConflict={onDecisionConflict}
      />
      <ArtifactRatingPanel
        projectId={projectId}
        artifactId={artifactId}
        version={version}
      />
      <ArtifactRevisionPanel
        projectId={projectId}
        artifactId={artifactId}
        currentVersion={version}
        onOpenVersion={onOpenVersion}
        onRevisionChanged={onRevisionChanged}
        onArtifactsChanged={onArtifactsChanged}
      />
    </section>
  );
}
