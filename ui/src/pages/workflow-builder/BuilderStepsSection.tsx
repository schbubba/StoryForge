import type {
  BuilderDiagnostic,
  BuilderDraft,
} from '../../api/workflowBuilderApi';
import { EmptyState } from '../../components/Feedback';
import { WorkflowBuilderStepEditor } from '../../components/WorkflowBuilderStepEditor';
import type { WorkflowContracts } from '../../lib/workflowBuilder';
import { addStep, moveItem, removeStep } from './draftOperations';

interface BuilderStepsSectionProps {
  draft: BuilderDraft;
  contracts: WorkflowContracts | null;
  diagnostics: BuilderDiagnostic[];
  disabled: boolean;
  applyDraft: (next: BuilderDraft) => void;
}

export function BuilderStepsSection({
  draft,
  contracts,
  diagnostics,
  disabled,
  applyDraft,
}: BuilderStepsSectionProps) {
  return (
    <section className="builder-section" aria-label="Steps">
      <div className="builder-section-head">
        <h3>Steps</h3>
        <button
          type="button"
          disabled={disabled || !contracts}
          onClick={() => {
            const next = addStep(draft, contracts);
            if (next) {
              applyDraft(next);
            }
          }}
        >
          Add step
        </button>
      </div>
      <p className="muted small">
        Steps run in dependency order. Each step uses a declared
        step type contract with typed ports and configuration.
      </p>
      {draft.steps.length === 0 && (
        <EmptyState>
          No steps yet. Select Add step to start with a step type.
        </EmptyState>
      )}
      {draft.steps.map((_, index) => (
        <WorkflowBuilderStepEditor
          key={`${draft.draftId}-step-${index}`}
          draft={draft}
          stepIndex={index}
          contracts={contracts}
          diagnostics={diagnostics}
          disabled={disabled}
          onChange={applyDraft}
          onMoveUp={() =>
            applyDraft({
              ...draft,
              steps: moveItem(draft.steps, index, index - 1),
            })
          }
          onMoveDown={() =>
            applyDraft({
              ...draft,
              steps: moveItem(draft.steps, index, index + 1),
            })
          }
          onRemove={() =>
            applyDraft(removeStep(draft, index))
          }
        />
      ))}
    </section>
  );
}
