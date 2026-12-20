import type { WorkflowSummary } from '../api/client';

export type WorkflowScope = WorkflowSummary['scope'];

export function workflowScopeLabel(scope: WorkflowScope) {
  return scope === 'organization' ? 'Organization' : 'Installation';
}

export function WorkflowPackageScopeLabel({ scope }: { scope: WorkflowScope }) {
  const label = workflowScopeLabel(scope);
  return (
    <span
      className={`scope-label scope-${scope}`}
      title={
        scope === 'organization'
          ? 'Owned by the active organization'
          : 'Shared installation package'
      }
    >
      {label}
    </span>
  );
}
