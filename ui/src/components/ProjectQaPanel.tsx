import { useEffect, useRef, useState } from 'react';
import { Link } from 'react-router-dom';
import { api, type QaBlocker, type QaStatus } from '../api/client';
import { hasScope } from '../api/session';
import { artifactBrowserUrl } from '../lib/artifacts';
import { when } from '../lib/format';
import {
  BusyButton,
  EmptyState,
  ErrorNotice,
  LoadingState,
  PermissionDenied,
  errorState,
  type ErrorState,
} from './Feedback';
import { StatusBadge } from './StatusBadge';

function BlockerList({
  projectId,
  blockers,
}: {
  projectId: string;
  blockers: QaBlocker[];
}) {
  if (blockers.length === 0) {
    return null;
  }
  return (
    <ul className="qa-blocker-list">
      {blockers.map((blocker, index) => (
        <li key={`${blocker.code}:${blocker.artifactId}@${blocker.version}:${index}`}>
          <span>{blocker.message}</span> <code>{blocker.code}</code>{' '}
          <Link
            to={artifactBrowserUrl(
              projectId,
              blocker.artifactId,
              blocker.version,
            )}
          >
            Open {blocker.artifactId}@{blocker.version}
          </Link>
        </li>
      ))}
    </ul>
  );
}

function summaryText(summary: QaStatus['summary']) {
  return `${summary.artifactFamilies} artifact famil${
    summary.artifactFamilies === 1 ? 'y' : 'ies'
  }: ${summary.approved} approved, ${summary.rejected} rejected, ${
    summary.pending
  } pending.`;
}

export function ProjectQaPanel({
  projectId,
  scopes,
  refreshToken = 0,
}: {
  projectId: string;
  scopes: string[] | null;
  refreshToken?: number;
}) {
  const [status, setStatus] = useState<QaStatus | null>(null);
  const [loading, setLoading] = useState(true);
  const [loadError, setLoadError] = useState<ErrorState | null>(null);
  const [reloadToken, setReloadToken] = useState(0);
  const [reportBusy, setReportBusy] = useState(false);
  const [reportError, setReportError] = useState<ErrorState | null>(null);
  const [reportSuccess, setReportSuccess] = useState<string | null>(null);
  const alive = useRef(true);
  const submittingReport = useRef(false);
  const scopesLoaded = scopes !== null;
  const canRun = hasScope(scopes, 'run');

  useEffect(() => {
    alive.current = true;
    return () => {
      alive.current = false;
    };
  }, []);

  useEffect(() => {
    let active = true;
    setLoading(true);
    setLoadError(null);
    api
      .getProjectQaStatus(projectId)
      .then((result) => {
        if (active) {
          setStatus(result);
        }
      })
      .catch((cause: unknown) => {
        if (active) {
          setLoadError(
            errorState(cause, () => setReloadToken((value) => value + 1)),
          );
        }
      })
      .finally(() => {
        if (active) {
          setLoading(false);
        }
      });
    return () => {
      active = false;
    };
  }, [projectId, refreshToken, reloadToken]);

  const runReport = async () => {
    if (submittingReport.current || reportBusy || !canRun) {
      return;
    }
    submittingReport.current = true;
    setReportBusy(true);
    setReportError(null);
    setReportSuccess(null);
    try {
      const report = await api.runProjectQaReport(projectId);
      if (!alive.current) {
        return;
      }
      setStatus((current) =>
        current
          ? {
              ...current,
              reports: [
                report,
                ...current.reports.filter(
                  (item) => item.reportId !== report.reportId,
                ),
              ],
            }
          : current,
      );
      setReportSuccess('QA report saved.');
      setReloadToken((value) => value + 1);
    } catch (cause) {
      if (alive.current) {
        setReportError(errorState(cause));
      }
    } finally {
      submittingReport.current = false;
      if (alive.current) {
        setReportBusy(false);
      }
    }
  };

  return (
    <section className="card project-section" aria-labelledby="project-qa">
      <h2 id="project-qa">QA review</h2>
      <p className="muted small">
        QA status, reports and the export gate. QA and artifact review do not
        release runs; run approval steps are decided in{' '}
        <Link to="/approvals">Approvals</Link>.
      </p>
      {loading && status === null && loadError === null && (
        <LoadingState label="Loading QA status…" />
      )}
      {loadError !== null && <ErrorNotice error={loadError} />}
      {status !== null && (
        <div className="project-qa" aria-busy={loading}>
          {status.gate.ready ? (
            <div className="qa-gate qa-gate-ready">
              <h3>Export gate: Ready</h3>
              <p>
                The QA gate has no open blockers. Export is allowed when the
                project has at least one approved artifact.
              </p>
            </div>
          ) : (
            <div className="qa-gate qa-gate-blocked">
              <h3>Export gate: Blocked</h3>
              <p>
                The QA gate is open. Project export is blocked until every
                blocker below is resolved.
              </p>
              <BlockerList
                projectId={projectId}
                blockers={status.gate.blockers}
              />
            </div>
          )}
          <dl className="facts qa-facts">
            <dt>Artifact families</dt>
            <dd>{status.summary.artifactFamilies}</dd>
            <dt>Approved</dt>
            <dd>{status.summary.approved}</dd>
            <dt>Rejected</dt>
            <dd>{status.summary.rejected}</dd>
            <dt>Pending</dt>
            <dd>{status.summary.pending}</dd>
          </dl>
          {(status.latestReview || status.latestCalibration) && (
            <div className="qa-latest">
              <h3>Latest QA review</h3>
              {status.latestReview && (
                <p>
                  <StatusBadge status={status.latestReview.decision} /> by{' '}
                  {status.latestReview.actor} ·{' '}
                  {when(status.latestReview.createdAt)}
                  {status.latestReview.note
                    ? ` · ${status.latestReview.note}`
                    : ''}
                </p>
              )}
              {status.latestCalibration && (
                <p className="muted small">
                  Calibration {status.latestCalibration.value} by{' '}
                  {status.latestCalibration.actor} ·{' '}
                  {when(status.latestCalibration.createdAt)}
                </p>
              )}
            </div>
          )}
          <section className="qa-reports" aria-labelledby="qa-reports-heading">
            <div className="qa-reports-header">
              <h3 id="qa-reports-heading">Reports</h3>
              {scopesLoaded &&
                (canRun ? (
                  <BusyButton
                    busy={reportBusy}
                    busyLabel="Running QA report…"
                    onClick={() => void runReport()}
                  >
                    Run QA report
                  </BusyButton>
                ) : (
                  <PermissionDenied>
                    Running a QA report needs the run scope. This session has:{' '}
                    {scopes?.join(', ') || 'none'}.
                  </PermissionDenied>
                ))}
            </div>
            {reportError !== null && (
              <ErrorNotice title="QA report not created" error={reportError} />
            )}
            {reportSuccess !== null && (
              <p className="notice notice-success" role="status">
                {reportSuccess}
              </p>
            )}
            {status.reports.length === 0 ? (
              <EmptyState>
                No QA reports yet. Run a QA report to save the current gate
                summary.
              </EmptyState>
            ) : (
              <ul className="qa-report-list">
                {status.reports.map((report) => (
                  <li key={report.reportId} className="qa-report">
                    <div className="qa-report-head">
                      <strong>{report.reportId}</strong>{' '}
                      <span className="muted small">
                        {when(report.createdAt)}
                      </span>
                    </div>
                    <p>{summaryText(report.summary)}</p>
                    <BlockerList
                      projectId={projectId}
                      blockers={report.summary.blockers}
                    />
                  </li>
                ))}
              </ul>
            )}
          </section>
        </div>
      )}
    </section>
  );
}
