import { useEffect, useRef, useState } from 'react';
import { Link } from 'react-router-dom';
import { calendarApi, type PlatformCalendarEntry } from '../../api/calendarApi';
import { operationsApi } from '../../api/operationsApi';
import { ConfirmDialog } from '../../components/ConfirmDialog';
import {
  ErrorNotice,
  errorState,
  type ErrorState,
} from '../../components/Feedback';
import { formatEntryWhen } from '../../lib/calendarDates';
import {
  DIRECT_OWNER_ACTIONS,
  OWNER_LINK_ACTIONS,
  SUCCESS_MESSAGES,
  actionLabel,
  categoryLabel,
  sourceLabel,
  statusLabel,
} from './calendarDisplay';

function directActionContextAvailable(
  entry: PlatformCalendarEntry,
  action: string,
): boolean {
  const source = entry.source;
  switch (action) {
    case 'fulfill_commitment':
    case 'cancel_commitment':
      return Boolean(source.operationId && source.sourceId);
    case 'complete_work_item':
    case 'cancel_work_item':
      return Boolean(source.sourceId);
    case 'confirm_reservation':
    case 'cancel_reservation':
    case 'fulfill_reservation':
    case 'mark_no_show':
      return Boolean(source.reservationSetId);
    case 'retry_trigger':
      return Boolean(source.sourceId);
    default:
      return false;
  }
}

interface CalendarDetailPanelProps {
  entry: PlatformCalendarEntry | null;
  displayTimeZone: string;
  canWrite: boolean;
  onClose: () => void;
  onEdit: (entry: PlatformCalendarEntry) => void;
  onActionDone: (message: string) => void;
  onRefresh?: () => void;
}

export function CalendarDetailPanel({
  entry,
  displayTimeZone,
  canWrite,
  onClose,
  onEdit,
  onActionDone,
  onRefresh,
}: CalendarDetailPanelProps) {
  const [busyAction, setBusyAction] = useState<string | null>(null);
  const [actionError, setActionError] = useState<ErrorState | null>(null);
  const [notice, setNotice] = useState<string | null>(null);
  const [confirmCancel, setConfirmCancel] = useState(false);
  const [cancelling, setCancelling] = useState(false);
  const entryId = entry?.entryId ?? null;
  const previousEntryId = useRef<string | null>(entryId);

  useEffect(() => {
    if (entryId !== null && entryId !== previousEntryId.current) {
      setBusyAction(null);
      setActionError(null);
      setNotice(null);
      setConfirmCancel(false);
      setCancelling(false);
    }
    previousEntryId.current = entryId;
  }, [entryId]);

  if (!entry) {
    return (
      <aside
        className="card calendar-detail"
        id="calendar-detail-panel"
        aria-label="Entry details"
      >
        <div className="calendar-detail-header">
          <h2>Entry details</h2>
          <button type="button" onClick={onClose}>
            Close
          </button>
        </div>
        <p className="muted">
          This entry is no longer in the current range. Refresh or select
          another entry.
        </p>
        {actionError && <ErrorNotice error={actionError} />}
      </aside>
    );
  }

  const busy = entry.visibility === 'busy';
  const operational = entry.entryType !== 'native_event';
  const title = busy ? 'Busy' : entry.title;
  const source = sourceLabel(entry.entryType);
  const status = statusLabel(entry.status);
  const deepLink =
    entry.deepLink &&
    entry.deepLink.startsWith('/') &&
    !entry.deepLink.startsWith('//')
      ? entry.deepLink
      : null;
  const canEditNative =
    canWrite &&
    !busy &&
    entry.entryType === 'native_event' &&
    entry.editableInCalendar &&
    entry.allowedActions.includes('edit_in_calendar');
  const operationalActions = (entry.allowedActions ?? []).filter(
    (action) => action !== 'edit_in_calendar',
  );

  async function executeDirectAction(action: string) {
    if (!entry || busy) {
      return;
    }
    setBusyAction(action);
    setActionError(null);
    setNotice(null);
    try {
      const sourceInfo = entry.source;
      switch (action) {
        case 'fulfill_commitment':
          await operationsApi.fulfillCommitment(
            sourceInfo.operationId!,
            sourceInfo.sourceId,
          );
          break;
        case 'cancel_commitment':
          await operationsApi.cancelCommitment(
            sourceInfo.operationId!,
            sourceInfo.sourceId,
          );
          break;
        case 'complete_work_item':
          await operationsApi.completeWorkItem(
            sourceInfo.sourceId,
            entry.sourceVersion,
          );
          break;
        case 'cancel_work_item':
          await operationsApi.cancelWorkItem(sourceInfo.sourceId, {
            ...(entry.sourceVersion != null
              ? { expectedVersion: entry.sourceVersion }
              : {}),
          });
          break;
        case 'confirm_reservation':
          await operationsApi.confirmReservation(sourceInfo.reservationSetId!);
          break;
        case 'cancel_reservation':
          await operationsApi.cancelReservation(sourceInfo.reservationSetId!);
          break;
        case 'fulfill_reservation':
          await operationsApi.fulfillReservation(sourceInfo.reservationSetId!);
          break;
        case 'mark_no_show':
          await operationsApi.markReservationNoShow(
            sourceInfo.reservationSetId!,
          );
          break;
        case 'retry_trigger':
          await operationsApi.retryTrigger(sourceInfo.sourceId);
          break;
        default:
          return;
      }
      const message = SUCCESS_MESSAGES[action] ?? 'Action complete.';
      setNotice(message);
      onActionDone(message);
    } catch (cause) {
      setActionError(errorState(cause));
      onRefresh?.();
    } finally {
      setBusyAction(null);
    }
  }

  async function handleCancelEvent() {
    if (!entry || busy) {
      return;
    }
    setCancelling(true);
    setActionError(null);
    try {
      await calendarApi.cancelEvent(entry.source.sourceId);
      const message = 'Event cancelled.';
      setNotice(message);
      onActionDone(message);
    } catch (cause) {
      setActionError(errorState(cause));
      onRefresh?.();
    } finally {
      setCancelling(false);
      setConfirmCancel(false);
    }
  }

  return (
    <>
      <aside
        className="card calendar-detail"
        id="calendar-detail-panel"
        aria-label="Entry details"
      >
        <div className="calendar-detail-header">
          <h2>{title}</h2>
          <button
            type="button"
            onClick={onClose}
            aria-label="Close entry details"
          >
            Close
          </button>
        </div>
        <div className="calendar-detail-meta">
          <p>
            <span className="badge calendar-source-badge">{source}</span>{' '}
            <span className={`badge calendar-status-badge status-${entry.status}`}>
              {status}
            </span>{' '}
            <span className="badge">{categoryLabel(entry.category)}</span>
            {busy && <span className="badge">Private · Busy</span>}
          </p>
          <p>{formatEntryWhen(entry, displayTimeZone)}</p>
          <p className="small muted">Event time zone: {entry.timeZone}</p>
          {entry.timeZone !== displayTimeZone && (
            <p className="small muted">
              In event time zone: {formatEntryWhen(entry, entry.timeZone)}
            </p>
          )}
        </div>
        {busy && (
          <p className="notice notice-warning">
            Private event. Only a Busy block is visible to other readers.
          </p>
        )}
        {!busy && operational && (
          <p className="notice">
            Operational entry. Changes use the owning Operations record and
            the actions the server allows.
          </p>
        )}
        {notice && <p className="notice">{notice}</p>}
        {actionError && <ErrorNotice error={actionError} />}
        {!busy && (
          <div className="actions calendar-detail-actions">
            {canEditNative && (
              <button type="button" onClick={() => onEdit(entry)}>
                Edit event
              </button>
            )}
            {canEditNative && (
              <button
                type="button"
                className="danger"
                onClick={() => setConfirmCancel(true)}
              >
                Cancel event
              </button>
            )}
            {operational &&
              (entry.allowedActions ?? []).map((rawAction) => {
                const action = rawAction as string;
                if (DIRECT_OWNER_ACTIONS.has(action)) {
                  if (!directActionContextAvailable(entry, action)) {
                    return null;
                  }
                  const label = actionLabel(action);
                  const actionBusy = busyAction === action;
                  return (
                    <button
                      key={action}
                      type="button"
                      disabled={busyAction !== null}
                      aria-busy={actionBusy || undefined}
                      onClick={() => executeDirectAction(action)}
                    >
                      {actionBusy ? `${label}…` : label}
                    </button>
                  );
                }
                if (OWNER_LINK_ACTIONS.has(action) && deepLink) {
                  return (
                    <Link
                      key={action}
                      className="calendar-owner-link"
                      to={deepLink}
                    >
                      {actionLabel(action)}
                    </Link>
                  );
                }
                return null;
              })}
          </div>
        )}
        {!busy && operational && operationalActions.length === 0 && (
          <p className="small muted">No actions are available for this entry.</p>
        )}
      </aside>
      <ConfirmDialog
        open={confirmCancel}
        title={
          entry.entryType === 'native_event'
            ? 'Cancel this event?'
            : 'Cancel this entry?'
        }
        confirmLabel="Cancel event"
        cancelLabel="Keep event"
        busyLabel="Cancelling…"
        danger
        busy={cancelling}
        onConfirm={handleCancelEvent}
        onCancel={() => setConfirmCancel(false)}
      >
        <p>
          The event is marked cancelled and removed from the calendar. For a
          recurring series, use Edit event to cancel one occurrence. External
          calendar subscribers see the cancellation on their next sync.
        </p>
      </ConfirmDialog>
    </>
  );
}
