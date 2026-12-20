import type { BuilderDraft } from '../../api/workflowBuilderApi';
import type {
  WorkflowConfiguration,
  WorkflowStep,
} from '../../lib/workflowBuilder';

interface ConfigurationControlProps {
  definition: WorkflowConfiguration;
  value: string;
  idPrefix: string;
  draft: BuilderDraft;
  step: WorkflowStep;
  stepIndex: number;
  disabled: boolean;
  onChange: (value: string) => void;
}

export function ConfigurationControl({
  definition,
  value,
  idPrefix,
  draft,
  step,
  stepIndex,
  disabled,
  onChange,
}: ConfigurationControlProps) {
  const id = `${idPrefix}-config-${definition.name}`;
  const help = (
    <>
      {definition.description}
      {definition.default !== null && definition.default !== undefined && (
        <span className="muted small">
          {' '}
          Default: <code>{definition.default}</code>.
        </span>
      )}
      {definition.minimum !== null && definition.minimum !== undefined && (
        <span className="muted small"> Minimum: {definition.minimum}.</span>
      )}
      {definition.maximum !== null && definition.maximum !== undefined && (
        <span className="muted small"> Maximum: {definition.maximum}.</span>
      )}
    </>
  );

  if (definition.type === 'boolean') {
    return (
      <label className="field" htmlFor={id}>
        <span>
          {definition.name}
          {definition.required && <strong className="required"> required</strong>}
        </span>
        <select
          id={id}
          disabled={disabled}
          value={value}
          onChange={(event) => onChange(event.target.value)}
        >
          <option value="">
            {definition.default
              ? `Use default (${definition.default})`
              : definition.required
                ? 'Choose a value'
                : 'Not set'}
          </option>
          <option value="true">true</option>
          <option value="false">false</option>
        </select>
        <span className="muted small">{help}</span>
      </label>
    );
  }

  if (definition.type === 'integer' || definition.type === 'number') {
    return (
      <label className="field" htmlFor={id}>
        <span>
          {definition.name}
          {definition.required && <strong className="required"> required</strong>}
        </span>
        <input
          id={id}
          type="number"
          step={definition.type === 'integer' ? '1' : 'any'}
          min={definition.minimum ?? undefined}
          max={definition.maximum ?? undefined}
          disabled={disabled}
          placeholder={definition.default ?? undefined}
          value={value}
          onChange={(event) => onChange(event.target.value)}
        />
        <span className="muted small">{help}</span>
      </label>
    );
  }

  if (definition.name === 'format') {
    return (
      <label className="field" htmlFor={id}>
        <span>
          {definition.name}
          {definition.required && <strong className="required"> required</strong>}
        </span>
        <select
          id={id}
          disabled={disabled}
          value={value}
          onChange={(event) => onChange(event.target.value)}
        >
          <option value="">
            {definition.default
              ? `Use default (${definition.default})`
              : definition.required
                ? 'Choose a value'
                : 'Not set'}
          </option>
          <option value="text">text</option>
          <option value="json">json</option>
        </select>
        <span className="muted small">{help}</span>
      </label>
    );
  }

  if (definition.name === 'retryStep' || definition.name === 'reviseStep') {
    const stepOptions = draft.steps.filter(
      (candidate, index) =>
        candidate.id !== step.id && index !== stepIndex,
    );
    return (
      <label className="field" htmlFor={id}>
        <span>
          {definition.name}
          {definition.required && <strong className="required"> required</strong>}
        </span>
        <select
          id={id}
          disabled={disabled}
          value={value}
          onChange={(event) => onChange(event.target.value)}
        >
          <option value="">Not set</option>
          {stepOptions.map((candidate) => (
            <option key={candidate.id} value={candidate.id}>
              {candidate.id} — {candidate.description || candidate.type}
            </option>
          ))}
          {value && !stepOptions.some((candidate) => candidate.id === value) && (
            <option value={value}>{value} (unavailable)</option>
          )}
        </select>
        <span className="muted small">{help}</span>
      </label>
    );
  }

  if (definition.name === 'model') {
    return (
      <label className="field" htmlFor={id}>
        <span>
          {definition.name}
          {definition.required && <strong className="required"> required</strong>}
        </span>
        <select
          id={id}
          disabled={disabled}
          value={value}
          onChange={(event) => onChange(event.target.value)}
        >
          <option value="">Choose a model</option>
          {draft.models.map((model) => (
            <option key={model.path} value={model.path}>
              {model.id} — {model.kind} ({model.path})
            </option>
          ))}
          {value &&
            !draft.models.some((model) => model.path === value) && (
              <option value={value}>{value} (unavailable)</option>
            )}
        </select>
        <span className="muted small">
          {help} Include this model in the workflow package; the configuration
          references its file path.
        </span>
      </label>
    );
  }

  const longText =
    definition.name === 'template' ||
    definition.name === 'instruction' ||
    definition.name === 'rubric' ||
    definition.name === 'conditions' ||
    value.includes('\n') ||
    value.length > 80;

  if (definition.type === 'string' && longText) {
    return (
      <label className="field builder-config-wide" htmlFor={id}>
        <span>
          {definition.name}
          {definition.required && <strong className="required"> required</strong>}
        </span>
        <textarea
          id={id}
          rows={definition.name === 'template' ? 5 : 3}
          spellCheck={definition.name !== 'template'}
          disabled={disabled}
          placeholder={definition.default ?? undefined}
          value={value}
          onChange={(event) => onChange(event.target.value)}
        />
        <span className="muted small">{help}</span>
      </label>
    );
  }

  if (definition.type === 'array' || definition.type === 'object') {
    return (
      <label className="field builder-config-wide" htmlFor={id}>
        <span>
          {definition.name}
          {definition.required && <strong className="required"> required</strong>}
        </span>
        <textarea
          id={id}
          rows={4}
          spellCheck={false}
          disabled={disabled}
          placeholder="JSON value"
          value={value}
          onChange={(event) => onChange(event.target.value)}
        />
        <span className="muted small">{help}</span>
      </label>
    );
  }

  return (
    <label className="field" htmlFor={id}>
      <span>
        {definition.name}
        {definition.required && <strong className="required"> required</strong>}
      </span>
      <input
        id={id}
        disabled={disabled}
        placeholder={definition.default ?? undefined}
        value={value}
        onChange={(event) => onChange(event.target.value)}
      />
      <span className="muted small">{help}</span>
    </label>
  );
}
