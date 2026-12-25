import type { ReportGeneration } from '../../api/client';
import { reportGenerationStateLabels } from '../../lib/reporting';

export function GenerationCompare({
  generations,
  compareA,
  compareB,
  onCompareAChange,
  onCompareBChange,
}: {
  generations: ReportGeneration[];
  compareA: string;
  compareB: string;
  onCompareAChange: (value: string) => void;
  onCompareBChange: (value: string) => void;
}) {
  if (generations.length < 2) {
    return null;
  }
  const jobA = generations.find((job) => job.generationId === compareA);
  const jobB = generations.find((job) => job.generationId === compareB);
  const rows: Array<[string, string, string]> =
    jobA && jobB
      ? [
          [
            'State',
            reportGenerationStateLabels[jobA.state] ?? jobA.state,
            reportGenerationStateLabels[jobB.state] ?? jobB.state,
          ],
          [
            'Report version',
            `${jobA.reportKey} v${jobA.definitionVersion}`,
            `${jobB.reportKey} v${jobB.definitionVersion}`,
          ],
          [
            'Template version',
            `${jobA.templateKey} v${jobA.templateVersion}`,
            `${jobB.templateKey} v${jobB.templateVersion}`,
          ],
          ['Format', jobA.format, jobB.format],
          [
            'Renderer',
            `${jobA.rendererId ?? '—'} ${jobA.rendererVersion ?? ''}`.trim(),
            `${jobB.rendererId ?? '—'} ${jobB.rendererVersion ?? ''}`.trim(),
          ],
          [
            'Output artifact',
            jobA.outputArtifactId
              ? `${jobA.outputArtifactId}@${jobA.outputArtifactVersion}`
              : '—',
            jobB.outputArtifactId
              ? `${jobB.outputArtifactId}@${jobB.outputArtifactVersion}`
              : '—',
          ],
          ['Output SHA-256', jobA.outputSha256 ?? '—', jobB.outputSha256 ?? '—'],
          ['Request kind', jobA.requestKind, jobB.requestKind],
          [
            'Previous generation',
            jobA.previousGenerationId ?? '—',
            jobB.previousGenerationId ?? '—',
          ],
          ['Error code', jobA.errorCode ?? '—', jobB.errorCode ?? '—'],
        ]
      : [];
  const options = generations.map((job) => (
    <option key={job.generationId} value={job.generationId}>
      {job.generationId} · {job.reportKey} v{job.definitionVersion}
    </option>
  ));
  return (
    <section className="card report-version-compare" aria-labelledby="report-version-compare-heading">
      <h3 id="report-version-compare-heading">Compare versions</h3>
      <p className="muted small">
        Compare two generation records for version, format, renderer, output hash,
        and lineage links.
      </p>
      <label className="field">
        <span>Compare baseline</span>
        <select value={compareA} onChange={(event) => onCompareAChange(event.target.value)}>
          <option value="">Select a generation</option>
          {options}
        </select>
      </label>
      <label className="field">
        <span>Compare target</span>
        <select value={compareB} onChange={(event) => onCompareBChange(event.target.value)}>
          <option value="">Select a generation</option>
          {options}
        </select>
      </label>
      {jobA && jobB && (
        <div className="table-wrap" role="region" aria-label="Report version comparison" tabIndex={0}>
          <table className="table">
            <caption>Report generation comparison</caption>
            <thead>
              <tr>
                <th scope="col">Field</th>
                <th scope="col">Baseline</th>
                <th scope="col">Target</th>
              </tr>
            </thead>
            <tbody>
              {rows.map(([label, left, right]) => (
                <tr key={label}>
                  <th scope="row">{label}</th>
                  <td>{left}</td>
                  <td>
                    {right}
                    {left !== right && <span className="badge"> changed</span>}
                  </td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      )}
    </section>
  );
}
