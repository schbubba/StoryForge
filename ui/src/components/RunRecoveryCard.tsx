import type { RecoveryAction } from '../lib/runs';
import { permissionRequiredText } from '../lib/permissions';
import { useSessionPermissions } from '../lib/sessionPermissions';
import { BusyButton, PermissionDenied } from './Feedback';

interface RunRecoveryCardProps {
  recovery: RecoveryAction;
  busy: boolean;
  onRetryRun: () => void;
  onRetryStep: (stepId: string) => void;
  onResume: () => void;
}

export function RunRecoveryCard({
  recovery,
  busy,
  onRetryRun,
  onRetryStep,
  onResume,
}: RunRecoveryCardProps) {
  const { scopes, permissions, can } = useSessionPermissions();
  const canRun = scopes === null || can('workflow.execute', 'run');
  return (
    <section className="card recovery" aria-labelledby="run-recovery" aria-busy={busy}>
      <h2 id="run-recovery" tabIndex={-1}>
        Recovery
      </h2>
      {!canRun ? (
        <PermissionDenied>
          {permissionRequiredText(
            'Recovery actions',
            'workflow.execute',
            permissions,
          ) ??
            `Recovery actions need the run scope. This session has: ${
              scopes?.join(', ') ?? 'unknown scopes'
            }.`}
        </PermissionDenied>
      ) : (
        <>
          {recovery.kind === 'retry-run' && (
            <div className="actions">
              <BusyButton
                className="primary"
                busy={busy}
                busyLabel="Retrying…"
                onClick={onRetryRun}
              >
                {recovery.label}
              </BusyButton>
            </div>
          )}
          {recovery.kind === 'retry-step' && (
            <div className="actions">
              <BusyButton
                className="primary"
                busy={busy}
                busyLabel="Retrying…"
                onClick={() => onRetryStep(recovery.stepId)}
              >
                {recovery.label}
              </BusyButton>
            </div>
          )}
          {recovery.kind === 'resume' && (
            <div className="actions">
              <BusyButton
                busy={busy}
                busyLabel="Resuming…"
                onClick={onResume}
              >
                {recovery.label}
              </BusyButton>
            </div>
          )}
          <p className="muted small">{recovery.explanation}</p>
        </>
      )}
    </section>
  );
}
