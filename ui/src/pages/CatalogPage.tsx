import { useEffect, useState } from 'react';
import { Link, useNavigate, useSearchParams } from 'react-router-dom';
import {
  api,
  type Diagnostic,
  type ProjectSummary,
  type WorkflowDetail,
  type WorkflowSummary,
} from '../api/client';
import { errorMessage } from '../lib/format';

export function CatalogPage() {
  const navigate = useNavigate();
  const [search] = useSearchParams();
  const [packages, setPackages] = useState<WorkflowSummary[]>([]);
  const [projects, setProjects] = useState<ProjectSummary[]>([]);
  const [projectId, setProjectId] = useState(search.get('project') ?? '');
  const [diagnostics, setDiagnostics] = useState<Diagnostic[]>([]);
  const [selected, setSelected] = useState<WorkflowDetail | null>(null);
  const [inputs, setInputs] = useState<Record<string, string>>({});
  const [error, setError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);

  useEffect(() => {
    api
      .listWorkflows()
      .then((response) => {
        setPackages(response.packages);
        setDiagnostics(response.diagnostics);
      })
      .catch((cause) => setError(errorMessage(cause)));
    api
      .listProjects(false, 200)
      .then((list) => {
        setProjects(list);
        setProjectId((current) =>
          list.some((project) => project.projectId === current) ? current : '',
        );
      })
      .catch((cause) => setError(errorMessage(cause)));
  }, []);

  const open = async (summary: WorkflowSummary) => {
    setError(null);
    setSelected(null);
    setInputs({});
    try {
      setSelected(await api.getWorkflow(summary.id, summary.version));
    } catch (cause) {
      setError(errorMessage(cause));
    }
  };

  const start = async () => {
    if (!selected) {
      return;
    }

    if (!projectId) {
      setError('Select a project before you start a run.');
      return;
    }

    const values: Record<string, unknown> = {};
    for (const input of selected.inputs) {
      const text = inputs[input.name]?.trim();
      if (!text) {
        if (input.required) {
          setError(`Input "${input.name}" is required.`);
          return;
        }
        continue;
      }

      try {
        values[input.name] = JSON.parse(text);
      } catch {
        setError(`Input "${input.name}" is not valid JSON.`);
        return;
      }
    }

    setBusy(true);
    setError(null);
    try {
      const run = await api.startRun({
        workflowId: selected.id,
        version: selected.version,
        inputs: values,
        projectId,
      });
      navigate(`/runs/${run.runId}`);
    } catch (cause) {
      setError(errorMessage(cause));
    } finally {
      setBusy(false);
    }
  };

  return (
    <section className="page">
      <header className="page-header">
        <div>
          <h1>Workflows</h1>
          <p className="muted">Packages this host can run.</p>
        </div>
      </header>

      {error && <p className="error" role="alert">{error}</p>}

      <div className="catalog">
        <ul className="package-list">
          {packages.map((item) => (
            <li key={`${item.id}@${item.version}`}>
              <button
                type="button"
                className={selected?.id === item.id ? 'package-card selected' : 'package-card'}
                onClick={() => void open(item)}
              >
                <span className="package-name">{item.name}</span>
                <span className="muted">
                  {item.id}@{item.version}
                </span>
                <span className="package-description">{item.description}</span>
                {item.metadata.domain && (
                  <span className="tag">{item.metadata.domain}</span>
                )}
              </button>
            </li>
          ))}
          {packages.length === 0 && !error && (
            <li className="muted">No valid workflow packages were found.</li>
          )}
        </ul>

        {selected ? (
          <article className="card package-detail">
            <h2>{selected.name}</h2>
            <p className="muted">
              {selected.id}@{selected.version} · {selected.schema} · {selected.runtimeContract}
            </p>
            <p>{selected.description}</p>

            <label className="field">
              <span>Project</span>
              <select
                value={projectId}
                onChange={(event) => setProjectId(event.target.value)}
              >
                <option value="">Select a project</option>
                {projects.map((project) => (
                  <option key={project.projectId} value={project.projectId}>
                    {project.name}
                  </option>
                ))}
              </select>
            </label>
            {projects.length === 0 && (
              <p className="muted small">
                No active projects. <Link to="/projects">Create one</Link> before you
                start a run.
              </p>
            )}

            <h3>Inputs</h3>
            {selected.inputs.length === 0 ? (
              <p className="muted">This package takes no inputs.</p>
            ) : (
              <div className="inputs">
                {selected.inputs.map((input) => (
                  <label key={input.name} className="field">
                    <span>
                      {input.name}
                      {input.required && <strong className="required"> required</strong>}
                      <span className="muted"> · {input.model}</span>
                    </span>
                    {input.description && (
                      <span className="muted small">{input.description}</span>
                    )}
                    <textarea
                      rows={6}
                      spellCheck={false}
                      placeholder='{"example": "JSON value"}'
                      value={inputs[input.name] ?? ''}
                      onChange={(event) =>
                        setInputs((current) => ({
                          ...current,
                          [input.name]: event.target.value,
                        }))
                      }
                    />
                  </label>
                ))}
              </div>
            )}

            <h3>Final outputs</h3>
            {selected.outputs.length === 0 ? (
              <p className="muted">This package declares no final outputs.</p>
            ) : (
              <ul className="outputs">
                {selected.outputs.map((output) => (
                  <li key={output.name}>
                    <strong>{output.name}</strong>{' '}
                    <span className="muted">
                      {output.model} · from {output.from}
                    </span>
                  </li>
                ))}
              </ul>
            )}

            <button
              type="button"
              className="primary"
              disabled={busy || !projectId}
              onClick={() => void start()}
            >
              {busy ? 'Starting…' : 'Start run'}
            </button>

            <h3>Steps</h3>
            <ol className="step-list">
              {selected.steps.map((step) => (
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
          </article>
        ) : (
          <p className="muted">Select a package to see its inputs and steps.</p>
        )}
      </div>

      {diagnostics.length > 0 && (
        <section className="card">
          <h3>Package diagnostics</h3>
          <ul className="diagnostics">
            {diagnostics.map((diagnostic, index) => (
              <li key={`${diagnostic.code}-${index}`}>
                <code>{diagnostic.code}</code> {diagnostic.message}
                {diagnostic.file && <span className="muted"> ({diagnostic.file})</span>}
              </li>
            ))}
          </ul>
        </section>
      )}
    </section>
  );
}
