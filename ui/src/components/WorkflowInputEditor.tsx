import type { ReactNode } from 'react';
import {
  fieldControl,
  isFormModel,
  type InputDraft,
  type WorkflowInput,
  type WorkflowModel,
} from '../lib/workflowInputs';

interface WorkflowInputEditorProps {
  input: WorkflowInput;
  model: WorkflowModel | undefined;
  draft: InputDraft;
  errors: Record<string, string>;
  uploadAction?: ReactNode;
  disabled?: boolean;
  onDraftChange: (draft: InputDraft) => void;
  onErrorClear: () => void;
  onSwitchToJson: () => void;
  onSwitchToForm: () => void;
}

function fieldErrorFor(
  errors: Record<string, string>,
  fieldName: string,
): string | undefined {
  if (errors[fieldName]) {
    return errors[fieldName];
  }
  const prefix = Object.keys(errors).find(
    (key) =>
      key.startsWith(`${fieldName}.`) || key.startsWith(`${fieldName}[`),
  );
  return prefix ? errors[prefix] : undefined;
}

export function WorkflowInputEditor({
  input,
  model,
  draft,
  errors,
  uploadAction,
  disabled = false,
  onDraftChange,
  onErrorClear,
  onSwitchToJson,
  onSwitchToForm,
}: WorkflowInputEditorProps) {
  const inputId = `workflow-input-${input.name}`;
  const inputError = errors[''];
  const jsonErrors = Object.entries(errors).filter(([key]) => key !== '');
  const hasJsonError = Boolean(inputError) || jsonErrors.length > 0;
  const canUseForm = isFormModel(model);

  const header = (
    <div className="input-heading">
      <div>
        <strong className="input-name">
          {input.name}
          {input.required && <strong className="required"> required</strong>}
          <span className="muted"> · {input.model}</span>
        </strong>
        {input.description && (
          <span className="muted small input-description">
            {input.description}
          </span>
        )}
      </div>
      <div className="actions">
        {draft.mode === 'form' && canUseForm && (
          <button type="button" onClick={onSwitchToJson} disabled={disabled}>
            Edit as JSON
          </button>
        )}
        {draft.mode === 'json' && canUseForm && (
          <button type="button" onClick={onSwitchToForm} disabled={disabled}>
            Use model form
          </button>
        )}
        {uploadAction}
      </div>
    </div>
  );

  if (draft.mode === 'form' && model) {
    return (
      <div className="field input-field">
        {header}
        {inputError && (
          <p id={`${inputId}-error`} className="field-error" role="alert">
            {inputError}
          </p>
        )}
        <div
          className="model-fields"
          role="group"
          aria-describedby={inputError ? `${inputId}-error` : undefined}
        >
          {model.fields.map((field) => {
            const control = fieldControl(field);
            const fieldId = `${inputId}-${field.name}`;
            const fieldError = fieldErrorFor(errors, field.name);
            const value = draft.values[field.name] ?? '';
            const update = (next: string) => {
              onDraftChange({
                ...draft,
                values: { ...draft.values, [field.name]: next },
              });
              onErrorClear();
            };
            const label = (
              <>
                <span className="field-name">
                  {field.name}
                  {field.required && (
                    <strong className="required"> required</strong>
                  )}
                </span>
                {field.description && (
                  <span className="muted small">{field.description}</span>
                )}
              </>
            );
            if (control === 'boolean') {
              return (
                <div className="subfield" key={field.name}>
                  <label className="checkbox-field" htmlFor={fieldId}>
                    <input
                      id={fieldId}
                      type="checkbox"
                      disabled={disabled}
                      checked={value === 'true'}
                      aria-invalid={fieldError ? true : undefined}
                      aria-describedby={fieldError ? `${fieldId}-error` : undefined}
                      onChange={(event) =>
                        update(event.target.checked ? 'true' : 'false')
                      }
                    />
                    {label}
                  </label>
                  {fieldError && (
                    <p
                      id={`${fieldId}-error`}
                      className="field-error"
                      role="alert"
                    >
                      {fieldError}
                    </p>
                  )}
                </div>
              );
            }
            if (control === 'string-list') {
              return (
                <div className="subfield" key={field.name}>
                  <label htmlFor={fieldId}>{label}</label>
                  <textarea
                    id={fieldId}
                    rows={3}
                    disabled={disabled}
                    placeholder="One item per line"
                    value={value}
                    aria-invalid={fieldError ? true : undefined}
                    aria-describedby={fieldError ? `${fieldId}-error` : undefined}
                    onChange={(event) => update(event.target.value)}
                  />
                  {fieldError && (
                    <p
                      id={`${fieldId}-error`}
                      className="field-error"
                      role="alert"
                    >
                      {fieldError}
                    </p>
                  )}
                </div>
              );
            }
            if (control === 'integer' || control === 'number') {
              return (
                <div className="subfield" key={field.name}>
                  <label htmlFor={fieldId}>{label}</label>
                  <input
                    id={fieldId}
                    type="number"
                    step={control === 'integer' ? '1' : 'any'}
                    min={field.constraints.minimum}
                    max={field.constraints.maximum}
                    disabled={disabled}
                    value={value}
                    aria-invalid={fieldError ? true : undefined}
                    aria-describedby={fieldError ? `${fieldId}-error` : undefined}
                    onChange={(event) => update(event.target.value)}
                  />
                  {fieldError && (
                    <p
                      id={`${fieldId}-error`}
                      className="field-error"
                      role="alert"
                    >
                      {fieldError}
                    </p>
                  )}
                </div>
              );
            }
            if (control === 'json') {
              const placeholder =
                field.type === 'array'
                  ? '["example"]'
                  : field.type === 'object' || field.type === 'reference'
                    ? '{"example": "value"}'
                    : 'JSON value';
              return (
                <div className="subfield" key={field.name}>
                  <label htmlFor={fieldId}>{label}</label>
                  <textarea
                    id={fieldId}
                    rows={4}
                    spellCheck={false}
                    disabled={disabled}
                    placeholder={placeholder}
                    value={value}
                    aria-invalid={fieldError ? true : undefined}
                    aria-describedby={fieldError ? `${fieldId}-error` : undefined}
                    onChange={(event) => update(event.target.value)}
                  />
                  {fieldError && (
                    <p
                      id={`${fieldId}-error`}
                      className="field-error"
                      role="alert"
                    >
                      {fieldError}
                    </p>
                  )}
                </div>
              );
            }
            return (
              <div className="subfield" key={field.name}>
                <label htmlFor={fieldId}>{label}</label>
                <textarea
                  id={fieldId}
                  rows={2}
                  disabled={disabled}
                  value={value}
                  aria-invalid={fieldError ? true : undefined}
                  aria-describedby={fieldError ? `${fieldId}-error` : undefined}
                  onChange={(event) => update(event.target.value)}
                />
                {fieldError && (
                  <p
                    id={`${fieldId}-error`}
                    className="field-error"
                    role="alert"
                  >
                    {fieldError}
                  </p>
                )}
              </div>
            );
          })}
        </div>
      </div>
    );
  }

  const isText = draft.mode === 'text';
  const rawValue = draft.mode === 'text' ? draft.text : draft.mode === 'json' ? draft.text : '';
  const placeholder = isText
    ? 'Write or paste text'
    : model?.kind === 'binary'
      ? '{"uploadArtifactId": "<artifact id>"}'
      : '{"example": "JSON value"}';
  return (
    <div className="field input-field">
      {header}
      {inputError && (
        <p id={`${inputId}-error`} className="field-error" role="alert">
          {inputError}
        </p>
      )}
      {jsonErrors.length > 0 && (
        <ul id={`${inputId}-field-errors`} className="field-error-list">
          {jsonErrors.map(([key, message]) => (
            <li key={key}>
              <strong>{key}</strong>: {message}
            </li>
          ))}
        </ul>
      )}
      <label htmlFor={inputId}>
        <span className="field-name">
          {isText ? `${input.name} text` : `${input.name} JSON value`}
        </span>
      </label>
      <textarea
        id={inputId}
        rows={isText ? 6 : 7}
        spellCheck={isText}
        disabled={disabled}
        placeholder={placeholder}
        value={rawValue}
        aria-invalid={hasJsonError ? true : undefined}
        aria-describedby={
          hasJsonError
            ? [
                inputError ? `${inputId}-error` : null,
                jsonErrors.length > 0 ? `${inputId}-field-errors` : null,
              ]
                .filter(Boolean)
                .join(' ')
            : undefined
        }
        onChange={(event) => {
          const text = event.target.value;
          onDraftChange(
            draft.mode === 'text'
              ? { mode: 'text', text }
              : { mode: 'json', text },
          );
          onErrorClear();
        }}
      />
    </div>
  );
}
