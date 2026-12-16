import { Fragment } from 'react';
import type { WorkflowDetail } from '../api/client';

type ReferencePart = 'metadata' | 'outputs' | 'models' | 'steps';

interface WorkflowPackageReferenceProps {
  workflow: WorkflowDetail;
  parts: readonly ReferencePart[];
}

export function WorkflowPackageReference({
  workflow,
  parts,
}: WorkflowPackageReferenceProps) {
  return (
    <>
      {parts.includes('metadata') && Object.keys(workflow.metadata).length > 0 && (
        <dl className="facts">
          {Object.entries(workflow.metadata).map(([key, value]) => (
            <Fragment key={key}>
              <dt>{key}</dt>
              <dd>{value}</dd>
            </Fragment>
          ))}
        </dl>
      )}

      {parts.includes('outputs') && (
        <>
          <h3>Final outputs</h3>
          {workflow.outputs.length === 0 ? (
            <p className="muted">This package declares no final outputs.</p>
          ) : (
            <ul className="outputs">
              {workflow.outputs.map((output) => (
                <li key={output.name}>
                  <strong>{output.name}</strong>{' '}
                  <span className="muted">
                    {output.model} · from {output.from}
                  </span>
                </li>
              ))}
            </ul>
          )}
        </>
      )}

      {parts.includes('models') && (
        <>
          <h3>Models</h3>
          {workflow.models.length === 0 ? (
            <p className="muted">This package declares no data models.</p>
          ) : (
            <ul className="model-list">
              {workflow.models.map((model) => (
                <li key={model.path}>
                  <strong>{model.name}</strong>{' '}
                  <span className="muted">
                    {model.path} · {model.kind} · {model.version}
                  </span>
                  <p className="muted small">{model.description}</p>
                  {model.fields.length > 0 && (
                    <p className="muted small">
                      Fields:{' '}
                      {model.fields
                        .map(
                          (field) =>
                            `${field.name} (${field.type}${field.required ? ', required' : ''})`,
                        )
                        .join(', ')}
                    </p>
                  )}
                </li>
              ))}
            </ul>
          )}
        </>
      )}

      {parts.includes('steps') && (
        <>
          <h3>Steps</h3>
          <ol className="step-list">
            {workflow.steps.map((step) => (
              <li key={step.id}>
                <strong>{step.id}</strong>{' '}
                <span className="muted">
                  {step.type}@{step.version}
                </span>
                {step.dependsOn.length > 0 && (
                  <span className="muted small">
                    {' '}
                    after {step.dependsOn.join(', ')}
                  </span>
                )}
              </li>
            ))}
          </ol>
        </>
      )}
    </>
  );
}
