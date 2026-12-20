import type { BuilderDraft } from '../../api/workflowBuilderApi';
import type { WorkflowContracts } from '../../lib/workflowBuilder';

interface BuilderCapabilitiesCardProps {
  draft: BuilderDraft;
  contracts: WorkflowContracts | null;
  disabled: boolean;
  applyDraft: (next: BuilderDraft) => void;
  hasUnknownCapability: boolean;
}

export function BuilderCapabilitiesCard({
  draft,
  contracts,
  disabled,
  applyDraft,
  hasUnknownCapability,
}: BuilderCapabilitiesCardProps) {
  return (
    <section className="builder-card" aria-label="Required capabilities">
      <h3>Required capabilities</h3>
      <p className="muted small">
        Capabilities declare what the host runtime must provide.
        Choosing a step type adds its capabilities automatically.
        Credentials and provider secrets never belong in a workflow.
      </p>
      <div className="builder-capabilities">
        {(contracts?.capabilities ?? []).map((capability) => {
          const key = `${capability.id}@${capability.version}`;
          const checked = draft.requiredCapabilities.includes(key);
          return (
            <label
              key={key}
              className="checkbox-field builder-dependency"
              htmlFor={`builder-cap-${key}`}
            >
              <input
                id={`builder-cap-${key}`}
                type="checkbox"
                disabled={disabled}
                checked={checked}
                onChange={(event) =>
                  applyDraft({
                    ...draft,
                    requiredCapabilities: event.target.checked
                      ? [...new Set([...draft.requiredCapabilities, key])]
                      : draft.requiredCapabilities.filter(
                          (item) => item !== key,
                        ),
                  })
                }
              />
              <span>
                <strong>{key}</strong>{' '}
                <span className="muted small">
                  {capability.description}
                </span>
              </span>
            </label>
          );
        })}
      </div>
      {hasUnknownCapability && (
        <div className="notice notice-warning">
          <p>
            This workflow requires capabilities that this host does
            not list:
          </p>
          <ul className="builder-diagnostics">
            {draft.requiredCapabilities
              .filter(
                (capability) =>
                  !contracts?.capabilities.some(
                    (known) =>
                      `${known.id}@${known.version}` === capability,
                  ),
              )
              .map((capability) => (
                <li key={capability}>
                  <code>{capability}</code>{' '}
                  <button
                    type="button"
                    className="link-button"
                    disabled={disabled}
                    onClick={() =>
                      applyDraft({
                        ...draft,
                        requiredCapabilities:
                          draft.requiredCapabilities.filter(
                            (item) => item !== capability,
                          ),
                      })
                    }
                  >
                    Remove
                  </button>
                </li>
              ))}
          </ul>
        </div>
      )}
    </section>
  );
}
