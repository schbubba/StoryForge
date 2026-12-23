import type { Dispatch, SetStateAction } from 'react';
import { Link } from 'react-router-dom';
import type { ProjectSummary } from '../../api/client';
import type { BuilderDraft } from '../../api/workflowBuilderApi';
import { BusyButton } from '../../components/Feedback';
import {
  findModel,
  initialTestInputText,
  skeletonForModel,
} from '../../lib/workflowBuilder';
import type { TestRunState } from './types';

interface BuilderDraftTestSectionProps {
  draft: BuilderDraft;
  canRun: boolean;
  busy: boolean;
  pending: string | null;
  projectId: string;
  setProjectId: Dispatch<SetStateAction<string>>;
  projects: ProjectSummary[];
  testInputs: Record<string, string>;
  setTestInputs: Dispatch<SetStateAction<Record<string, string>>>;
  testErrors: Record<string, string>;
  setTestErrors: Dispatch<SetStateAction<Record<string, string>>>;
  testRun: TestRunState | null;
  startDraftTest: () => Promise<void>;
}

export function BuilderDraftTestSection({
  draft,
  canRun,
  busy,
  pending,
  projectId,
  setProjectId,
  projects,
  testInputs,
  setTestInputs,
  testErrors,
  setTestErrors,
  testRun,
  startDraftTest,
}: BuilderDraftTestSectionProps) {
  return (
    <section className="builder-card" aria-label="Draft test run">
      <h3>Draft test run</h3>
      <p className="muted small">
        Starts a real run of the current draft through the normal
        run pipeline. The test uses a draft version such as{' '}
        <code>{draft.version || '(no version)'}-draft</code> (with a
        numeric suffix when that version is already published), is
        not published, and does not change published versions or
        runs.
      </p>
      {!canRun && (
        <div className="notice notice-warning">
          <p>
            Starting a draft test run needs the workflow.execute
            permission and run scope.
          </p>
        </div>
      )}
      <div className="builder-grid">
        <label className="field" htmlFor="builder-test-project">
          <span>Project</span>
          <select
            id="builder-test-project"
            disabled={busy || !canRun}
            value={projectId}
            onChange={(event) => setProjectId(event.target.value)}
          >
            <option value="">Select an active project</option>
            {projects.map((project) => (
              <option key={project.projectId} value={project.projectId}>
                {project.name} ({project.projectId})
              </option>
            ))}
          </select>
          {projects.length === 0 && (
            <span className="muted small">
              No active projects. <Link to="/projects">Create a project</Link>{' '}
              first.
            </span>
          )}
          {projects.length > 0 && !projectId && (
            <span className="muted small" role="status">
              Select an active project to start a draft test run.
            </span>
          )}
        </label>
      </div>
      {draft.inputs.length === 0 ? (
        <p className="muted small">
          This workflow has no inputs. The run only needs a project.
        </p>
      ) : (
        <div className="builder-test-inputs">
          {draft.inputs.map((input) => {
            const model = findModel(draft.models, input.model);
            const fieldError = testErrors[input.name];
            const fieldId = `builder-test-input-${input.name}`;
            const placeholder =
              model?.kind === 'text'
                ? 'Write test text'
                : JSON.stringify(skeletonForModel(model), null, 2);
            return (
              <div className="field" key={input.name}>
                <label htmlFor={fieldId}>
                  <span className="field-name">
                    {input.name}
                    {input.required && (
                      <strong className="required"> required</strong>
                    )}
                    <span className="muted"> · {input.model}</span>
                  </span>
                  {input.description && (
                    <span className="muted small">
                      {input.description}
                    </span>
                  )}
                </label>
                <textarea
                  id={fieldId}
                  rows={model?.kind === 'text' ? 4 : 5}
                  spellCheck={model?.kind === 'text'}
                  disabled={busy || !canRun}
                  placeholder={placeholder}
                  value={testInputs[input.name] ?? ''}
                  aria-invalid={fieldError ? true : undefined}
                  aria-describedby={
                    fieldError ? `${fieldId}-error` : undefined
                  }
                  onChange={(event) => {
                    setTestInputs((current) => ({
                      ...current,
                      [input.name]: event.target.value,
                    }));
                    if (fieldError) {
                      setTestErrors((current) => {
                        const next = { ...current };
                        delete next[input.name];
                        return next;
                      });
                    }
                  }}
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
          <div className="actions">
            <button
              type="button"
              disabled={busy || !canRun}
              onClick={() =>
                setTestInputs(initialTestInputText(draft))
              }
            >
              Reset test inputs
            </button>
          </div>
        </div>
      )}
      {testRun && (
        <div className="notice notice-success" role="status">
          <p>
            Draft test run {testRun.runId} is {testRun.status}.{' '}
            <Link
              to={`/runs/${encodeURIComponent(testRun.runId)}`}
            >
              Open test run
            </Link>
          </p>
        </div>
      )}
      <div className="actions">
        <BusyButton
          className="primary"
          busy={
            pending === 'Starting draft test run…' ||
            pending === 'Saving…'
          }
          busyLabel={pending ?? 'Working…'}
          disabled={busy || !canRun || !projectId}
          onClick={() => void startDraftTest()}
        >
          Start draft test run
        </BusyButton>
        <span className="muted small">
          Test runs are distinct from published runs and are labeled
          with the -draft version.
        </span>
      </div>
    </section>
  );
}
