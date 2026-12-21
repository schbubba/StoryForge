import { useEffect, useRef, useState } from 'react';
import {
  ApiError,
  api,
  type AgentRevision,
  type WorkflowRunDetail,
} from '../api/client';
import { when } from '../lib/format';
import {
  BusyButton,
  ErrorNotice,
  errorState,
  type ErrorState,
} from './Feedback';

export const hasAgentAttribution = (run: WorkflowRunDetail) =>
  Boolean(run.executingAgentId) ||
  Boolean(run.executingAgentName) ||
  run.executingAgentInstructionRevision != null ||
  Boolean(run.executingAgentInstructionSha256);

export function RunAgentAttribution({
  run,
  canReadHistory,
  fallbackOrganizationId,
}: {
  run: WorkflowRunDetail;
  canReadHistory: boolean;
  fallbackOrganizationId: string | null;
}) {
  const agentId = run.executingAgentId ?? null;
  const revision = run.executingAgentInstructionRevision ?? null;
  const [projectOrganizationId, setProjectOrganizationId] = useState<
    string | null
  >(null);
  const organizationId = projectOrganizationId ?? fallbackOrganizationId;
  const [revisionData, setRevisionData] = useState<AgentRevision | null>(null);
  const [revisionUnavailable, setRevisionUnavailable] = useState(false);
  const [revisionError, setRevisionError] = useState<ErrorState | null>(null);
  const [loading, setLoading] = useState(false);
  const alive = useRef(true);
  const request = useRef(0);

  useEffect(() => {
    alive.current = true;
    return () => {
      alive.current = false;
      request.current += 1;
    };
  }, []);

  useEffect(() => {
    let active = true;
    setProjectOrganizationId(null);
    if (!canReadHistory || !run.projectId || !agentId || revision == null) {
      return () => {
        active = false;
      };
    }
    api
      .getProject(run.projectId)
      .then((result) => {
        if (active) {
          setProjectOrganizationId(result.project.organizationId ?? null);
        }
      })
      .catch(() => {
        if (active) {
          setProjectOrganizationId(null);
        }
      });
    return () => {
      active = false;
    };
  }, [canReadHistory, run.projectId, agentId, revision]);

  useEffect(() => {
    setRevisionData(null);
    setRevisionUnavailable(false);
    setRevisionError(null);
  }, [agentId, revision, organizationId]);

  const loadRevision = async () => {
    if (!organizationId || !agentId || revision == null) {
      return;
    }
    const id = ++request.current;
    setLoading(true);
    setRevisionError(null);
    setRevisionUnavailable(false);
    try {
      const next = await api.agentRevision(organizationId, agentId, revision);
      if (alive.current && id === request.current) {
        setRevisionData(next);
      }
    } catch (cause) {
      if (!alive.current || id !== request.current) {
        return;
      }
      if (cause instanceof ApiError && cause.status === 404) {
        setRevisionData(null);
        setRevisionUnavailable(true);
      } else {
        setRevisionError(errorState(cause, () => void loadRevision()));
      }
    } finally {
      if (alive.current && id === request.current) {
        setLoading(false);
      }
    }
  };

  return (
    <section className="card" aria-labelledby="run-agent">
      <h2 id="run-agent" tabIndex={-1}>
        Executing agent
      </h2>
      <dl className="facts">
        <dt>Agent ID</dt>
        <dd>{run.executingAgentId ? <code>{run.executingAgentId}</code> : '—'}</dd>
        <dt>Display name</dt>
        <dd>{run.executingAgentName ?? '—'}</dd>
        <dt>Instruction revision</dt>
        <dd>{revision != null ? revision : '—'}</dd>
        <dt>Instruction SHA-256</dt>
        <dd>
          {run.executingAgentInstructionSha256 ? (
            <code>{run.executingAgentInstructionSha256}</code>
          ) : (
            '—'
          )}
        </dd>
      </dl>
      {canReadHistory &&
        organizationId &&
        agentId &&
        revision != null && (
          <div className="actions">
            <BusyButton
              busy={loading}
              busyLabel="Loading revision…"
              onClick={() => void loadRevision()}
            >
              View instruction revision
            </BusyButton>
          </div>
        )}
      {revisionError !== null && <ErrorNotice error={revisionError} />}
      {revisionUnavailable && (
        <p className="notice notice-warning" role="status">
          Instruction text for revision {revision} is unavailable. It may have
          been removed by a security or data-retention reset.
        </p>
      )}
      {revisionData !== null && (
        <div className="revision-view">
          <h3>Instruction revision {revisionData.revision}</h3>
          <p className="muted small">
            Historical instructions recorded with this run. Saved{' '}
            {when(revisionData.createdAt)}.
          </p>
          <pre className="agent-instructions">
            {revisionData.instructions}
          </pre>
          <dl className="facts">
            <dt>Revision SHA-256</dt>
            <dd>
              <code>{revisionData.instructionsSha256}</code>
            </dd>
            {revisionData.createdByUserId && (
              <>
                <dt>Saved by</dt>
                <dd>{revisionData.createdByUserId}</dd>
              </>
            )}
          </dl>
        </div>
      )}
    </section>
  );
}
