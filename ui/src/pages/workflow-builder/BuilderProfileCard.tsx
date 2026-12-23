import type { BuilderDraft } from '../../api/workflowBuilderApi';
import { KeyValueEditor } from '../../components/WorkflowBuilderControls';

interface BuilderProfileCardProps {
  draft: BuilderDraft;
  disabled: boolean;
  applyDraft: (next: BuilderDraft) => void;
}

export function BuilderProfileCard({
  draft,
  disabled,
  applyDraft,
}: BuilderProfileCardProps) {
  return (
    <section className="builder-card" aria-label="Workflow profile">
      <h3>Workflow profile</h3>
      <div className="builder-grid">
        <label className="field" htmlFor="builder-wf-id">
          <span>Workflow id</span>
          <input
            id="builder-wf-id"
            disabled={disabled}
            value={draft.id}
            onChange={(event) =>
              applyDraft({ ...draft, id: event.target.value })
            }
          />
          <span className="muted small">
            Lowercase slug used in runs and package folders.
          </span>
        </label>
        <label className="field" htmlFor="builder-wf-name">
          <span>Workflow name</span>
          <input
            id="builder-wf-name"
            disabled={disabled}
            value={draft.name}
            onChange={(event) =>
              applyDraft({ ...draft, name: event.target.value })
            }
          />
        </label>
        <label className="field" htmlFor="builder-wf-version">
          <span>Version</span>
          <input
            id="builder-wf-version"
            disabled={disabled}
            value={draft.version}
            onChange={(event) =>
              applyDraft({ ...draft, version: event.target.value })
            }
          />
          <span className="muted small">
            Use semantic versioning such as 1.0.0. Use a new version
            to publish changes without overwriting an existing
            version.
          </span>
        </label>
        <label className="field" htmlFor="builder-wf-schema">
          <span>Workflow schema</span>
          <select
            id="builder-wf-schema"
            disabled={disabled}
            value={draft.schema}
            onChange={(event) =>
              applyDraft({ ...draft, schema: event.target.value })
            }
          >
            <option value="storyforge.workflow/v2">
              storyforge.workflow/v2 (models, inputs, outputs)
            </option>
            <option value="storyforge.workflow/v1">
              storyforge.workflow/v1 (models and steps; no workflow inputs or outputs)
            </option>
          </select>
          <span className="muted small">
            v2 supports workflow inputs and final outputs. v1 allows models
            and steps but rejects workflow inputs and final outputs.
          </span>
        </label>
        <label className="field" htmlFor="builder-wf-category">
          <span>Category</span>
          <input
            id="builder-wf-category"
            disabled={disabled}
            value={draft.category ?? ''}
            onChange={(event) =>
              applyDraft({
                ...draft,
                category: event.target.value || null,
              })
            }
          />
        </label>
        <label className="field" htmlFor="builder-wf-subcategory">
          <span>Subcategory</span>
          <input
            id="builder-wf-subcategory"
            disabled={disabled}
            value={draft.subcategory ?? ''}
            onChange={(event) =>
              applyDraft({
                ...draft,
                subcategory: event.target.value || null,
              })
            }
          />
        </label>
        <label
          className="field builder-config-wide"
          htmlFor="builder-wf-description"
        >
          <span>Description</span>
          <textarea
            id="builder-wf-description"
            rows={3}
            disabled={disabled}
            value={draft.description}
            onChange={(event) =>
              applyDraft({
                ...draft,
                description: event.target.value,
              })
            }
          />
        </label>
      </div>
      {draft.schema === 'storyforge.workflow/v1' &&
        (draft.inputs.length > 0 || draft.outputs.length > 0) && (
          <div className="notice notice-warning" role="status">
            <p>
              Schema v1 does not allow workflow inputs or final outputs.
              Remove them or change the schema to storyforge.workflow/v2
              before validating.
            </p>
          </div>
        )}
      <details className="builder-advanced">
        <summary>Workflow metadata</summary>
        <KeyValueEditor
          label="Workflow metadata"
          entries={draft.metadata ?? {}}
          disabled={disabled}
          addLabel="Add metadata entry"
          onChange={(entries) =>
            applyDraft({ ...draft, metadata: entries })
          }
        />
      </details>
    </section>
  );
}
