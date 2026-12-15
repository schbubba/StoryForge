import type { ButtonHTMLAttributes, ReactNode } from 'react';
import { ApiError } from '../api/client';
import { errorMessage } from '../lib/format';

export interface ErrorState {
  message: string;
  requestId: string | null;
  retry?: () => void;
}

export const errorState = (cause: unknown, retry?: () => void): ErrorState => ({
  message: errorMessage(cause),
  requestId: cause instanceof ApiError ? cause.requestId : null,
  retry,
});

export const messageError = (message: string, requestId: string | null = null): ErrorState => ({
  message,
  requestId,
});

interface ErrorNoticeProps {
  error?: ErrorState | null;
  message?: string | null;
  requestId?: string | null;
  title?: string;
  onRetry?: () => void;
  retryLabel?: string;
  retryBusy?: boolean;
  retryBusyLabel?: string;
  children?: ReactNode;
}

export function ErrorNotice({
  error,
  message,
  requestId,
  title,
  onRetry,
  retryLabel = 'Try again',
  retryBusy = false,
  retryBusyLabel,
  children,
}: ErrorNoticeProps) {
  const text = error?.message || message || null;
  if (!text) {
    return null;
  }

  const id = error ? error.requestId : requestId ?? null;
  const retry = onRetry ?? error?.retry;

  return (
    <div className="notice" role="alert">
      {title && <strong className="notice-title">{title}</strong>}
      <p>{text}</p>
      {id && (
        <p className="notice-meta">
          Request ID: <code>{id}</code>
        </p>
      )}
      {children}
      {retry && (
        <div className="actions">
          <BusyButton
            busy={retryBusy}
            busyLabel={retryBusyLabel ?? 'Working…'}
            onClick={retry}
          >
            {retryLabel}
          </BusyButton>
        </div>
      )}
    </div>
  );
}

interface BusyButtonProps extends ButtonHTMLAttributes<HTMLButtonElement> {
  busy?: boolean;
  busyLabel?: ReactNode;
}

export function BusyButton({
  busy = false,
  busyLabel,
  children,
  disabled,
  type = 'button',
  ...props
}: BusyButtonProps) {
  return (
    <button
      {...props}
      type={type}
      disabled={disabled || busy}
      aria-busy={busy || undefined}
    >
      {busy ? (busyLabel ?? children) : children}
    </button>
  );
}

export function LoadingState({ label = 'Loading…' }: { label?: string }) {
  return (
    <p className="muted loading-state" role="status" aria-live="polite">
      {label}
    </p>
  );
}

export function EmptyState({ children }: { children: ReactNode }) {
  return (
    <div className="empty-state">
      <p className="muted">{children}</p>
    </div>
  );
}

export function PermissionDenied({ children }: { children?: ReactNode }) {
  return (
    <div className="notice notice-warning" role="status">
      <strong className="notice-title">Permission required</strong>
      <p>{children ?? 'Your current session cannot do this action.'}</p>
    </div>
  );
}
