import type {
  BuilderDiagnostic,
  BuilderDraft,
} from '../../api/workflowBuilderApi';
import { EmptyState } from '../../components/Feedback';
import { WorkflowBuilderModelEditor } from '../../components/WorkflowBuilderModelEditor';
import { addModel } from './draftOperations';

interface BuilderModelsSectionProps {
  draft: BuilderDraft;
  diagnostics: BuilderDiagnostic[];
  disabled: boolean;
  applyDraft: (next: BuilderDraft) => void;
}

export function BuilderModelsSection({
  draft,
  diagnostics,
  disabled,
  applyDraft,
}: BuilderModelsSectionProps) {
  return (
    <section className="builder-section" aria-label="Models">
      <div className="builder-section-head">
        <h3>Models</h3>
        <button
          type="button"
          disabled={disabled}
          onClick={() => applyDraft(addModel(draft))}
        >
          Add model
        </button>
      </div>
      <p className="muted small">
        Models describe the shape of inputs, step ports and outputs.
        They become model YAML files in the package.
      </p>
      {draft.models.length === 0 && (
        <EmptyState>
          No models yet. Add a model to describe data that enters or
          leaves a step.
        </EmptyState>
      )}
      {draft.models.map((_, index) => (
        <WorkflowBuilderModelEditor
          key={`${draft.draftId}-model-${index}`}
          draft={draft}
          modelIndex={index}
          diagnostics={diagnostics}
          disabled={disabled}
          onChange={applyDraft}
          onRemove={() =>
            applyDraft({
              ...draft,
              models: draft.models.filter(
                (__, itemIndex) => itemIndex !== index,
              ),
            })
          }
        />
      ))}
    </section>
  );
}
