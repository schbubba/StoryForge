import { useEffect, useRef, useState } from 'react';
import {
  ApiError,
  api,
  type ArtifactLink,
  type ArtifactVersionDetail,
  type ArtifactVersionSummary,
} from '../api/client';
import {
  DIFF_LIMIT_BYTES,
  artifactContentUrl,
  artifactPreviewKind,
  formatArtifactText,
  isTextArtifact,
} from '../lib/artifacts';
import {
  LineDiffTooLargeError,
  diffLines,
  type LineDiffResult,
} from '../lib/lineDiff';
import {
  BusyButton,
  ErrorNotice,
  LoadingState,
  errorState,
  type ErrorState,
} from './Feedback';

interface ArtifactDiffProps {
  projectId: string;
  detail: ArtifactVersionDetail;
  versions?: ArtifactVersionSummary[];
  loadContent?: (link: string) => Promise<string>;
  compareVersion?: number | null;
  autoCompare?: boolean;
  onCompareVersionChange?: (version: number | null) => void;
}

interface Baseline {
  key: string;
  artifactId: string;
  version: number;
  label: string;
  mediaType?: string;
  byteLength?: number;
}

function baselineCandidates(
  detail: ArtifactVersionDetail,
  versions: ArtifactVersionSummary[],
): Baseline[] {
  const candidates = new Map<string, Baseline>();
  for (const version of versions) {
    if (
      version.artifactId === detail.artifactId &&
      version.version === detail.version
    ) {
      continue;
    }
    candidates.set(`${version.artifactId}@${version.version}`, {
      key: `${version.artifactId}@${version.version}`,
      artifactId: version.artifactId,
      version: version.version,
      label:
        version.artifactId === detail.artifactId
          ? `Version ${version.version}`
          : `${version.artifactId}@${version.version}`,
      mediaType: version.mediaType,
      byteLength: version.byteLength,
    });
  }
  for (const parent of detail.parents as ArtifactLink[]) {
    const key = `${parent.artifactId}@${parent.version}`;
    if (
      parent.artifactId === detail.artifactId &&
      parent.version === detail.version
    ) {
      continue;
    }
    if (!candidates.has(key)) {
      candidates.set(key, {
        key,
        artifactId: parent.artifactId,
        version: parent.version,
        label:
          parent.artifactId === detail.artifactId
            ? `Version ${parent.version}`
            : `${parent.artifactId}@${parent.version} (${parent.role})`,
      });
    }
  }
  return [...candidates.values()].sort((left, right) => {
    if (left.artifactId === right.artifactId) {
      return right.version - left.version;
    }
    return left.key.localeCompare(right.key);
  });
}

function defaultBaselineKey(
  detail: ArtifactVersionDetail,
  candidates: Baseline[],
  preferred?: number | null,
) {
  if (preferred != null) {
    const preferredKey = `${detail.artifactId}@${preferred}`;
    if (candidates.some((candidate) => candidate.key === preferredKey)) {
      return preferredKey;
    }
  }
  const sameFamilyLower = candidates
    .filter(
      (candidate) =>
        candidate.artifactId === detail.artifactId &&
        candidate.version < detail.version,
    )
    .sort((left, right) => right.version - left.version)[0];
  if (sameFamilyLower) {
    return sameFamilyLower.key;
  }
  const parent = detail.parents[0];
  if (parent) {
    const parentKey = `${parent.artifactId}@${parent.version}`;
    if (candidates.some((candidate) => candidate.key === parentKey)) {
      return parentKey;
    }
  }
  const sameFamily = candidates.find(
    (candidate) => candidate.artifactId === detail.artifactId,
  );
  return sameFamily?.key ?? candidates[0]?.key ?? null;
}

export function ArtifactDiff({
  projectId,
  detail,
  versions = [],
  loadContent,
  compareVersion = null,
  autoCompare = false,
  onCompareVersionChange,
}: ArtifactDiffProps) {
  const candidates = baselineCandidates(detail, versions);
  const [baselineKey, setBaselineKey] = useState<string | null>(() =>
    defaultBaselineKey(detail, candidates, compareVersion),
  );
  const [diff, setDiff] = useState<LineDiffResult | null>(null);
  const [diffMessage, setDiffMessage] = useState<string | null>(null);
  const [diffError, setDiffError] = useState<ErrorState | null>(null);
  const [diffBusy, setDiffBusy] = useState(false);
  const active = useRef(true);
  const request = useRef(0);
  const autoRun = useRef<string | null>(null);

  const baseline =
    candidates.find((candidate) => candidate.key === baselineKey) ?? null;
  const readContent = loadContent ?? api.artifactContent;

  const resetComparison = () => {
    request.current += 1;
    autoRun.current = null;
    setDiff(null);
    setDiffMessage(null);
    setDiffError(null);
    setDiffBusy(false);
  };

  useEffect(() => {
    active.current = true;
    return () => {
      active.current = false;
      request.current += 1;
    };
  }, []);

  useEffect(() => {
    if (compareVersion == null) {
      autoRun.current = null;
      return;
    }
    const key = `${detail.artifactId}@${compareVersion}`;
    if (
      key === baselineKey ||
      !candidates.some((candidate) => candidate.key === key)
    ) {
      return;
    }
    resetComparison();
    setBaselineKey(key);
  }, [compareVersion, detail.artifactId, versions]);

  const runDiff = async () => {
    if (!baseline || !detail.contentLink) {
      setDiffBusy(false);
      return;
    }
    const currentRequest = ++request.current;
    autoRun.current = `${detail.version}:${baseline.key}`;
    setDiff(null);
    setDiffMessage(null);
    setDiffError(null);
    setDiffBusy(false);

    if (
      !isTextArtifact(detail.mediaType) ||
      (baseline.mediaType !== undefined && !isTextArtifact(baseline.mediaType))
    ) {
      setDiffMessage(
        'Line diff is available for text and JSON versions. Download the versions to compare them another way.',
      );
      return;
    }
    if (
      detail.byteLength > DIFF_LIMIT_BYTES ||
      (baseline.byteLength !== undefined && baseline.byteLength > DIFF_LIMIT_BYTES)
    ) {
      setDiffMessage(
        'This comparison is too large to show line by line. Download the versions to compare them.',
      );
      return;
    }

    setDiffBusy(true);
    try {
      const baselineLink = artifactContentUrl(
        projectId,
        baseline.artifactId,
        baseline.version,
        baseline.artifactId === detail.artifactId
          ? detail.artifactType
          : undefined,
      );
      const baselineKind = artifactPreviewKind(
        baseline.mediaType ?? detail.mediaType,
      );
      const currentKind = artifactPreviewKind(detail.mediaType);
      const [beforeResult, afterResult] = await Promise.allSettled([
        readContent(baselineLink),
        readContent(detail.contentLink),
      ]);
      if (!active.current || currentRequest !== request.current) {
        return;
      }
      if (beforeResult.status === 'rejected') {
        if (
          beforeResult.reason instanceof ApiError &&
          beforeResult.reason.status === 404
        ) {
          setDiffMessage(
            baseline.artifactId === detail.artifactId &&
              baseline.version < detail.version
              ? `The previous version (version ${baseline.version}) is missing, so this comparison cannot be shown.`
              : `Version ${baseline.version} is missing, so this comparison cannot be shown.`,
          );
        } else {
          setDiffError(errorState(beforeResult.reason, () => void runDiff()));
        }
        return;
      }
      if (afterResult.status === 'rejected') {
        setDiffError(errorState(afterResult.reason, () => void runDiff()));
        return;
      }
      const before = formatArtifactText(
        beforeResult.value,
        baselineKind === 'json' ? 'json' : 'text',
      );
      const after = formatArtifactText(
        afterResult.value,
        currentKind === 'json' ? 'json' : 'text',
      );
      const result = diffLines(before.text, after.text);
      setDiff(result);
    } catch (cause) {
      if (!active.current || currentRequest !== request.current) {
        return;
      }
      if (cause instanceof LineDiffTooLargeError) {
        setDiffMessage(
          'This comparison is too large to show line by line. Download the versions to compare them.',
        );
      } else {
        setDiffError(errorState(cause, () => void runDiff()));
      }
    } finally {
      if (active.current && currentRequest === request.current) {
        setDiffBusy(false);
      }
    }
  };

  useEffect(() => {
    if (!autoCompare || !baseline) {
      return;
    }
    const key = `${detail.version}:${baseline.key}`;
    if (autoRun.current === key) {
      return;
    }
    void runDiff();
  }, [autoCompare, baselineKey, compareVersion]);

  if (candidates.length === 0) {
    return (
      <section className="artifact-diff" aria-label="Version comparison">
        <h4>Version comparison</h4>
        <p className="muted">
          No previous version is available to compare.
        </p>
      </section>
    );
  }

  return (
    <section className="artifact-diff" aria-label="Version comparison">
      <h4>Version comparison</h4>
      <div className="artifact-diff-controls">
        <label className="field">
          <span>Compare with</span>
          <select
            value={baselineKey ?? ''}
            onChange={(event) => {
              const next = event.target.value || null;
              resetComparison();
              setBaselineKey(next);
              onCompareVersionChange?.(
                next?.startsWith(`${detail.artifactId}@`)
                  ? Number(next.split('@')[1])
                  : null,
              );
            }}
          >
            {candidates.map((candidate) => (
              <option key={candidate.key} value={candidate.key}>
                {candidate.label}
              </option>
            ))}
          </select>
        </label>
        <BusyButton
          busy={diffBusy}
          busyLabel="Comparing…"
          onClick={() => void runDiff()}
        >
          Compare versions
        </BusyButton>
      </div>
      {diffBusy && <LoadingState label="Comparing versions…" />}
      {diffError !== null && <ErrorNotice error={diffError} />}
      {diffMessage !== null && (
        <p className="notice notice-warning" role="status">
          {diffMessage}
        </p>
      )}
      {diff && (
        <div className="artifact-diff-result">
          <p className="muted small">
            Comparing {baseline?.artifactId}@{baseline?.version} with{' '}
            {detail.artifactId}@{detail.version} · {diff.added} addition
            {diff.added === 1 ? '' : 's'}, {diff.removed} removal
            {diff.removed === 1 ? '' : 's'}.
          </p>
          {diff.added === 0 && diff.removed === 0 ? (
            <p className="muted">No line changes between these versions.</p>
          ) : (
            <ol className="line-diff" aria-label="Line diff">
              {diff.lines.map((line, index) => (
                <li
                  key={`${index}-${line.kind}`}
                  className={`diff-line diff-${line.kind}`}
                >
                  <span className="diff-sign" aria-hidden="true">
                    {line.kind === 'added' ? '+' : line.kind === 'removed' ? '-' : ' '}
                  </span>
                  <code>{line.text || ' '}</code>
                </li>
              ))}
            </ol>
          )}
        </div>
      )}
    </section>
  );
}
