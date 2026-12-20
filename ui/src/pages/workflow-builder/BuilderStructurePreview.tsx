import type { BuilderDraft } from '../../api/workflowBuilderApi';
import type { executionOrder } from '../../lib/workflowBuilder';

type ExecutionOrder = ReturnType<typeof executionOrder>;

interface BuilderStructurePreviewProps {
  draft: BuilderDraft;
  order: ExecutionOrder;
}

export function BuilderStructurePreview({
  draft,
  order,
}: BuilderStructurePreviewProps) {
  return (
    <section className="builder-card" aria-label="Structure preview">
      <h3>Structure and execution order</h3>
      <p className="muted small">
        Steps run one at a time in dependency order. Steps with no
        dependency between them keep their listed order. Conditional
        steps run only when their condition is true; otherwise they
        are skipped.
      </p>
      {order.cycleIds.length > 0 && (
        <div className="notice notice-warning">
          <p>
            Dependency cycle detected among:{' '}
            {order.cycleIds.join(', ')}. Change dependencies before
            you publish.
          </p>
        </div>
      )}
      {draft.steps.length === 0 ? (
        <p className="muted small">No steps to preview.</p>
      ) : (
        <ol className="builder-order-list">
          {order.items.map((item) => (
            <li key={item.step.id || `step-${item.position ?? 0}`}>
              <div className="builder-order-head">
                <strong>
                  {item.position !== null
                    ? `${item.position}. ${item.step.id}`
                    : `${item.step.id} (cycle)`}
                </strong>
                <span className="muted small">
                  {item.step.type}@{item.step.version}
                </span>
              </div>
              {item.step.description && (
                <p>{item.step.description}</p>
              )}
              <p className="muted small">
                {item.step.dependsOn.length > 0
                  ? `Runs after: ${item.step.dependsOn.join(', ')}.`
                  : 'No dependencies.'}
                {item.step.when
                  ? ` Condition: ${item.step.when}; skipped when false.`
                  : ''}
              </p>
            </li>
          ))}
        </ol>
      )}
      <div className="builder-outputs-preview">
        <h4>Final outputs</h4>
        {draft.outputs.length === 0 ? (
          <p className="muted small">No final outputs declared.</p>
        ) : (
          <ul className="builder-order-outputs">
            {draft.outputs.map((output) => (
              <li key={output.name}>
                <code>{output.name}</code> reads{' '}
                <code>{output.from || '(not set)'}</code> · model{' '}
                <code>{output.model || '(not set)'}</code>
              </li>
            ))}
          </ul>
        )}
      </div>
    </section>
  );
}
