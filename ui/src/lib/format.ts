import { ApiError, type Readiness, type ReadinessSummary } from '../api/client';
import { currentSessionScopes } from '../api/session';
import { certificateApiMessage, isCertificateFailure } from './certificate';

const SCOPE_ERROR = 'The credential lacks this scope.';
const CSRF_ERROR = 'A valid CSRF token is required.';

export const errorMessage = (error: unknown) => {
  if (typeof error === 'string') {
    return error;
  }
  if (error instanceof ApiError) {
    if (error.status === 403 && error.message === SCOPE_ERROR) {
      const scopes = currentSessionScopes();
      return scopes && scopes.length > 0
        ? `Your session cannot do this action. Current scopes: ${scopes.join(', ')}. Sign in as the owner or pair a device with the needed scope.`
        : 'Your session cannot do this action because it lacks the needed scope. Sign in as the owner or pair a device with the needed scope.';
    }
    if (error.status === 403 && error.message === CSRF_ERROR) {
      return 'The host could not verify this change because the security token was missing or expired. Reload the page and sign in again.';
    }
    return error.message;
  }
  if (isCertificateFailure(error)) {
    return certificateApiMessage;
  }
  if (error instanceof TypeError) {
    return 'Cannot reach the host. Check that it is running and try again.';
  }
  return error instanceof Error ? error.message : 'Request failed.';
};

const STATUS_401 = 'Request failed with status 401.';

/** Maps auth failures to actionable copy; non-401 errors use the shared formatter. */
export const authFailureMessage = (cause: unknown, wrongCredentials: string) => {
  if (!(cause instanceof ApiError)) {
    return isCertificateFailure(cause) ? certificateApiMessage : 'Cannot reach the host.';
  }
  if (cause.status === 401) {
    return !cause.message || cause.message === STATUS_401
      ? wrongCredentials
      : cause.message;
  }
  return errorMessage(cause);
};

export const readinessSummaryText = (summary: ReadinessSummary) =>
  summary.status === 'ready' ? 'Ready' : 'Degraded';

export const readinessText = (readiness: Readiness) => {
  if (readiness.status === 'ready') {
    return 'Ready';
  }
  const degraded = readiness.checks
    .filter((check) => check.status !== 'ok')
    .map((check) => check.name)
    .join(', ');
  return degraded ? `Degraded: ${degraded}` : 'Degraded';
};

export const when = (value: string) => new Date(value).toLocaleString();

/** A compact file size for upload labels and errors. */
export const formatBytes = (value: number) => {
  if (value < 1024) {
    return `${value} B`;
  }
  if (value < 1024 * 1024) {
    return `${(value / 1024).toFixed(1)} KiB`;
  }
  return `${(value / (1024 * 1024)).toFixed(1)} MiB`;
};

/** A file name without any directory part, safe to show in the UI. */
export const baseName = (value: string) => {
  const name = value.split(/[\\/]/).pop();
  return name && name.trim() ? name : 'file';
};

/** A runtime failure can be a multi-line body. Keep the first line and a bound. */
export const oneLine = (value: string, max = 240) => {
  const line = value.split(/\r?\n/)[0].trim();
  return line.length > max ? `${line.slice(0, max)}…` : line;
};
