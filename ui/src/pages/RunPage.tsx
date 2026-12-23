import { useEffect, useRef, useState } from 'react';
import { useLocation, useParams } from 'react-router-dom';
import {
  api,
  isActive,
  type WorkflowRunArtifact,
  type WorkflowRunAttempt,
  type WorkflowRunDetail,
} from '../api/client';
import { ConfirmDialog } from '../components/ConfirmDialog';
import {
  BusyButton,
  ErrorNotice,
  LoadingState,
  errorState,
  type ErrorState,
} from '../components/Feedback';
import { PageHeader } from '../components/PageHeader';
import {
  RunAgentAttribution,
  hasAgentAttribution,
} from '../components/RunAgentAttribution';
import { RunApprovalCard } from '../components/RunApprovalCard';
import { RunDecisionsCard } from '../components/RunDecisionsCard';
import { RunDeliverables } from '../components/RunDeliverables';
import { RunEventsCard } from '../components/RunEventsCard';
import { RunHistory } from '../components/RunHistory';
import { RunRecoveryCard } from '../components/RunRecoveryCard';
import { RunSummaryCard } from '../components/RunSummaryCard';
import { SectionNav } from '../components/SectionNav';
import { StatusBadge } from '../components/StatusBadge';
import { oneLine, when } from '../lib/format';
import { RelatedOperations } from './operations/shared';
import { attemptsFromSteps, recoveryFor } from '../lib/runs';
import {
  SessionPermissionsBoundary,
  useSessionPermissions,
} from '../lib/sessionPermissions';

export function RunPage() {
  const { runId = '' } = useParams();
  return (
    <SessionPermissionsBoundary>
      <RunPageContent key={runId} runId={runId} />
    </SessionPermissionsBoundary>
  );
}

function RunPageContent({ runId }: { runId: string }) {
  const location = useLocation();
  const hash = location.hash;
  const [run, setRun] = useState<WorkflowRunDetail | null>(null);
  const [attempts, setAttempts] = useState<WorkflowRunAttempt[] | null>(null);
  const [artifacts, setArtifacts] = useState<WorkflowRunArtifact[]>([]);
  const [loadError, setLoadError] = useState<ErrorState | null>(null);
  const [historyError, setHistoryError] = useState<ErrorState | null>(null);
  const [actionError, setActionError] = useState<ErrorState | null>(null);
  const [busy, setBusy] = useState(false);
  const [retrying, setRetrying] = useState(false);
  const [confirmCancel, setConfirmCancel] = useState(false);
  const { identity, scopes, can } = useSessionPermissions();
  const refreshRequest = useRef(0);
  const actionRequest = useRef(0);
  const alive = useRef(true);

  useEffect(() => {
    alive.current = true;
    return () => {
      alive.current = false;
      refreshRequest.current += 1;
      actionRequest.current += 1;
    };
  }, []);

  const load = async (manual = false) => {
    if (!runId || !alive.current) {
      return;
    }
    const request = ++refreshRequest.current;
    if (manual) {
      setRetrying(true);
    }
    try {
      const next = await api.getRun(runId);
      if (!alive.current || request !== refreshRequest.current) {
        return;
      }
      setRun(next);
      setLoadError(null);

      const [stepsResult, artifactsResult] = await Promise.allSettled([
        api.getRunSteps(runId),
        api.getRunArtifacts(runId),
      ]);
      if (!alive.current || request !== refreshRequest.current) {
        return;
      }
      if (stepsResult.status === 'fulfilled') {
        setAttempts(stepsResult.value.steps ?? []);
      }
      if (artifactsResult.status === 'fulfilled') {
        setArtifacts(
          Array.isArray(artifactsResult.value) ? artifactsResult.value : [],
        );
      }
      if (
        stepsResult.status === 'rejected' ||
        artifactsResult.status === 'rejected'
      ) {
        const reason =
          stepsResult.status === 'rejected'
            ? stepsResult.reason
            : artifactsResult.status === 'rejected'
              ? artifactsResult.reason
              : null;
        setHistoryError(errorState(reason, () => void load(true)));
      } else {
        setHistoryError(null);
      }
    } catch (cause) {
      if (alive.current && request === refreshRequest.current) {
        setLoadError(errorState(cause, () => void load(true)));
      }
    } finally {
      if (alive.current && request === refreshRequest.current) {
        setRetrying(false);
      }
    }
  };

  useEffect(() => {
    if (!runId) {
      return;
    }
    void load(false);
    if (!run || isActive(run.status)) {
      const timer = setInterval(() => void load(false), 2000);
      return () => clearInterval(timer);
    }
    return undefined;
  }, [runId, run?.status]);

  const canApprove =
    scopes === null || can('approval.review', 'approve');
  const canRun = scopes === null || can('workflow.execute', 'run');
  const canReadAgentHistory =
    scopes === null || can('organization.agents.read', 'read');
  const history = attempts ?? (run ? attemptsFromSteps(run.steps) : []);
  const recovery = run ? recoveryFor(run, history) : null;
  const sections = run
    ? [
        { id: 'run-summary', label: 'Run details' },
        ...(hasAgentAttribution(run)
          ? [{ id: 'run-agent', label: 'Agent' }]
          : []),
        ...(run.pendingStepId && canApprove
          ? [{ id: 'run-approval', label: 'Approval' }]
          : []),
        ...(recovery ? [{ id: 'run-recovery', label: 'Recovery' }] : []),
        { id: 'run-deliverables', label: 'Deliverables' },
        { id: 'run-history', label: 'Steps and attempts' },
        ...(run.approvals.length > 0
          ? [{ id: 'run-decisions', label: 'Decisions' }]
          : []),
        { id: 'run-events', label: 'Events' },
      ]
    : [];

  useEffect(() => {
    if (!hash) {
      return;
    }
    let target: string;
    try {
      target = decodeURIComponent(hash.slice(1));
    } catch {
      return;
    }
    if (!target.startsWith('step-')) {
      return;
    }
    const element = document.getElementById(target);
    if (element && typeof element.scrollIntoView === 'function') {
      element.scrollIntoView({ block: 'center' });
    }
  }, [hash, history.length, run?.runId]);

  const perform = async (
    action: () => Promise<WorkflowRunDetail>,
    after?: () => void,
  ): Promise<boolean> => {
    if (!runId || !alive.current) {
      return false;
    }
    const request = ++actionRequest.current;
    setBusy(true);
    setActionError(null);
    try {
      const next = await action();
      if (!alive.current || request !== actionRequest.current) {
        return false;
      }
      setRun(next);
      setConfirmCancel(false);
      after?.();
      void load(false);
      return true;
    } catch (cause) {
      if (alive.current && request === actionRequest.current) {
        setActionError(errorState(cause));
        setConfirmCancel(false);
        // A refused state change can mean the run moved on; refresh it.
        void load(false);
      }
      return false;
    } finally {
      if (alive.current && request === actionRequest.current) {
        setBusy(false);
      }
    }
  };

  const decide = async (
    decision: 'approved' | 'rejected',
    note: string,
  ): Promise<boolean> => {
    if (!runId || !run?.pendingStepId) {
      return false;
    }
    const pendingStepId = run.pendingStepId;
    return perform(() =>
      api.decide(runId, pendingStepId, {
        decision,
        note: note.trim() || undefined,
      }),
    );
  };

  if (!run && loadError === null) {
    return (
      <section className="page">
        <PageHeader title="Run" back={{ to: '/runs', label: 'Runs' }} />
        <LoadingState label="Loading run…" />
      </section>
    );
  }

  if (!run) {
    return (
      <section className="page">
        <PageHeader title="Run not loaded" back={{ to: '/runs', label: 'Runs' }} />
        <ErrorNotice
          error={loadError}
          retryBusy={retrying}
          retryBusyLabel="Retrying…"
        />
      </section>
    );
  }

  return (
    <section className="page">
      <PageHeader
        back={{ to: '/runs', label: 'Runs' }}
        title={<span className="mono">{run.runId}</span>}
        description={
          <>
            {run.workflowId}@{run.workflowVersion} · started {when(run.createdAt)}{' '}
            · last changed {when(run.updatedAt)}
          </>
        }
        actions={
          <>
            <StatusBadge status={run.status} />
            {isActive(run.status) && canRun && (
              <BusyButton
                className="danger"
                busy={busy}
                onClick={() => setConfirmCancel(true)}
              >
                Cancel run
              </BusyButton>
            )}
          </>
        }
      />

      {actionError !== null && <ErrorNotice error={actionError} />}
      {loadError !== null && (
        <ErrorNotice
          error={loadError}
          retryBusy={retrying}
          retryBusyLabel="Retrying…"
        />
      )}
      {run.error && <ErrorNotice title="Run error" message={oneLine(run.error)} />}

      <ConfirmDialog
        open={confirmCancel}
        title="Cancel this run?"
        confirmLabel="Yes, cancel run"
        busyLabel="Cancelling…"
        danger
        busy={busy}
        onConfirm={() => void perform(() => api.cancelRun(runId))}
        onCancel={() => setConfirmCancel(false)}
      >
        The run will stop. Its current step may not finish.
      </ConfirmDialog>

      <RelatedOperations targetType="run" targetId={runId} />

      <SectionNav label="Run sections" items={sections} />

      <RunSummaryCard run={run} />

      {hasAgentAttribution(run) && (
        <RunAgentAttribution
          run={run}
          canReadHistory={canReadAgentHistory}
          fallbackOrganizationId={identity?.activeOrganizationId ?? null}
        />
      )}

      {run.pendingStepId && (
        <RunApprovalCard run={run} busy={busy} onDecide={decide} />
      )}

      {recovery && (
        <RunRecoveryCard
          recovery={recovery}
          busy={busy}
          onRetryRun={() => void perform(() => api.retryRun(runId))}
          onRetryStep={(stepId) =>
            void perform(() => api.retryStep(runId, stepId))
          }
          onResume={() => void perform(() => api.resumeRun(runId))}
        />
      )}

      <RunDeliverables run={run} artifacts={artifacts} />

      {historyError !== null && (
        <ErrorNotice
          error={historyError}
          retryBusy={retrying}
          retryBusyLabel="Retrying…"
        />
      )}
      <RunHistory attempts={history} artifacts={artifacts} />

      <RunDecisionsCard approvals={run.approvals} />
      <RunEventsCard runId={runId} runStatus={run.status} />
    </section>
  );
}
