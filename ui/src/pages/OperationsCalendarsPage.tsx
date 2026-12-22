import { useState, type FormEvent } from 'react';
import {
  operationsApi,
  type Calendar,
  type CalendarWriteRequest,
} from '../api/operationsApi';
import {
  EmptyState,
  ErrorNotice,
  LoadingState,
  PermissionDenied,
} from '../components/Feedback';
import { PageHeader } from '../components/PageHeader';
import { permissionRequiredText } from '../lib/permissions';
import {
  SessionPermissionsBoundary,
  useSessionPermissions,
} from '../lib/sessionPermissions';
import { useAsyncLoad } from '../lib/useAsyncLoad';
import { OperationsNav, formatDateTime } from './operations/shared';

export function OperationsCalendarsPage() {
  return (
    <SessionPermissionsBoundary>
      <OperationsCalendarsContent />
    </SessionPermissionsBoundary>
  );
}

function parseJsonArray<T>(text: string, label: string): T[] {
  const value: unknown = JSON.parse(text);
  if (!Array.isArray(value)) {
    throw new Error(`${label} must be a JSON array.`);
  }
  return value as T[];
}

function errorText(cause: unknown, fallback: string): string {
  return cause instanceof Error ? cause.message : fallback;
}

const defaultWeeklyWindows = JSON.stringify(
  [
    { dayOfWeek: 'mon', start: '09:00', end: '17:00' },
    { dayOfWeek: 'tue', start: '09:00', end: '17:00' },
    { dayOfWeek: 'wed', start: '09:00', end: '17:00' },
    { dayOfWeek: 'thu', start: '09:00', end: '17:00' },
    { dayOfWeek: 'fri', start: '09:00', end: '17:00' },
  ],
  null,
  2,
);

function OperationsCalendarsContent() {
  const { can, permissions } = useSessionPermissions();
  const canRead = can('operations.read');
  const canManage = can('operations.resources.manage');
  const canManageRisk = can('operations.rules.manage');

  const load = () =>
    Promise.all([
      operationsApi.organizationTimeZone(),
      operationsApi.calendars(),
      operationsApi.riskPolicy(),
    ]).then(([timeZone, calendars, riskPolicy]) => ({
      timeZone,
      calendars: calendars.items,
      riskPolicy,
    }));
  const { data, error, busy, reload } = useAsyncLoad(load, canRead);

  const [timeZoneText, setTimeZoneText] = useState('');
  const [timeZoneBusy, setTimeZoneBusy] = useState(false);
  const [timeZoneError, setTimeZoneError] = useState<string | null>(null);
  const [timeZoneNotice, setTimeZoneNotice] = useState<string | null>(null);

  const [editingCalendarId, setEditingCalendarId] = useState<string | null>(null);
  const [name, setName] = useState('');
  const [description, setDescription] = useState('');
  const [calendarTimeZone, setCalendarTimeZone] = useState('UTC');
  const [weeklyWindows, setWeeklyWindows] = useState(defaultWeeklyWindows);
  const [dateOverrides, setDateOverrides] = useState('[]');
  const [datedExceptions, setDatedExceptions] = useState('[]');
  const [closures, setClosures] = useState('[]');
  const [calendarBusy, setCalendarBusy] = useState(false);
  const [calendarError, setCalendarError] = useState<string | null>(null);

  const [policyOperationType, setPolicyOperationType] = useState('');
  const [policyLeadSeconds, setPolicyLeadSeconds] = useState('3600');
  const [policyRequireIncomplete, setPolicyRequireIncomplete] = useState(false);
  const [policyBusy, setPolicyBusy] = useState(false);
  const [policyError, setPolicyError] = useState<string | null>(null);
  const [policyNotice, setPolicyNotice] = useState<string | null>(null);

  if (!canRead) {
    return (
      <>
        <PageHeader title="Calendars and time zone" />
        <PermissionDenied>
          {permissionRequiredText(
            'Viewing calendars',
            'operations.read',
            permissions,
          ) ?? 'Calendars need the operations.read permission.'}
        </PermissionDenied>
      </>
    );
  }

  const resetCalendarForm = () => {
    setEditingCalendarId(null);
    setName('');
    setDescription('');
    setCalendarTimeZone('UTC');
    setWeeklyWindows(defaultWeeklyWindows);
    setDateOverrides('[]');
    setDatedExceptions('[]');
    setClosures('[]');
  };

  const startEdit = (calendar: Calendar) => {
    setEditingCalendarId(calendar.calendarId);
    setName(calendar.name);
    setDescription(calendar.description ?? '');
    setCalendarTimeZone(calendar.timeZone);
    setWeeklyWindows(JSON.stringify(calendar.weeklyWindows, null, 2));
    setDateOverrides(JSON.stringify(calendar.dateOverrides, null, 2));
    setDatedExceptions(JSON.stringify(calendar.datedExceptions, null, 2));
    setClosures(JSON.stringify(calendar.closures, null, 2));
  };

  const applyTimeZone = async (event: FormEvent) => {
    event.preventDefault();
    setTimeZoneError(null);
    setTimeZoneNotice(null);
    setTimeZoneBusy(true);
    try {
      await operationsApi.updateOrganizationTimeZone(timeZoneText.trim() || data?.timeZone.timeZone || 'UTC');
      setTimeZoneNotice('Organization time zone updated.');
      reload();
    } catch (cause) {
      setTimeZoneError(errorText(cause, 'Could not update the time zone.'));
    } finally {
      setTimeZoneBusy(false);
    }
  };

  const saveCalendar = async (event: FormEvent) => {
    event.preventDefault();
    setCalendarError(null);
    setCalendarBusy(true);
    try {
      const body: CalendarWriteRequest = {
        name: name.trim(),
        description: description.trim() || null,
        timeZone: calendarTimeZone.trim(),
        weeklyWindows: parseJsonArray(weeklyWindows, 'Weekly windows'),
        dateOverrides: parseJsonArray(dateOverrides, 'Date overrides'),
        datedExceptions: parseJsonArray(datedExceptions, 'Dated exceptions'),
        closures: parseJsonArray(closures, 'Closures'),
      };
      if (editingCalendarId) {
        await operationsApi.updateCalendar(editingCalendarId, body);
      } else {
        await operationsApi.createCalendar(body);
      }
      resetCalendarForm();
      reload();
    } catch (cause) {
      setCalendarError(errorText(cause, 'Could not save the calendar.'));
    } finally {
      setCalendarBusy(false);
    }
  };

  const removeCalendar = async (calendarId: string) => {
    setCalendarError(null);
    try {
      await operationsApi.deleteCalendar(calendarId);
      if (editingCalendarId === calendarId) {
        resetCalendarForm();
      }
      reload();
    } catch (cause) {
      setCalendarError(errorText(cause, 'Could not delete the calendar.'));
    }
  };

  const saveRiskPolicy = async (event: FormEvent) => {
    event.preventDefault();
    setPolicyError(null);
    setPolicyNotice(null);
    setPolicyBusy(true);
    try {
      const lead = Number(policyLeadSeconds);
      if (!Number.isInteger(lead) || lead < 0) {
        throw new Error('Lead time must be a whole number of seconds, 0 or more.');
      }
      await operationsApi.updateRiskPolicy({
        operationTypeKey: policyOperationType.trim() || undefined,
        atRiskLeadSeconds: lead,
        requireIncompleteWork: policyRequireIncomplete,
      });
      setPolicyNotice('Risk policy updated.');
      reload();
    } catch (cause) {
      setPolicyError(errorText(cause, 'Could not update the risk policy.'));
    } finally {
      setPolicyBusy(false);
    }
  };

  return (
    <>
      <PageHeader
        title="Calendars and time zone"
        description="Organization time zone, working calendars and commitment risk policy."
      />
      <OperationsNav />
      {busy && !data && <LoadingState label="Loading calendars…" />}
      {error && (
        <ErrorNotice
          error={error}
          title="Could not load calendars"
          onRetry={reload}
        />
      )}
      {data && (
        <div className="operations-stack">
          <section className="card" aria-labelledby="timezone-heading">
            <h2 id="timezone-heading">Organization time zone</h2>
            <p>
              Current time zone: <strong>{data.timeZone.timeZone}</strong>
            </p>
            {data.timeZone.updatedAt && (
              <p className="muted small">
                Updated {formatDateTime(data.timeZone.updatedAt)}
              </p>
            )}
            {canManage ? (
              <form className="operations-form" onSubmit={applyTimeZone}>
                <label className="field">
                  <span>IANA time zone</span>
                  <input
                    value={timeZoneText}
                    onChange={(event) => setTimeZoneText(event.target.value)}
                    placeholder={data.timeZone.timeZone}
                    required
                  />
                </label>
                {timeZoneError && (
                  <ErrorNotice message={timeZoneError} title="Could not update time zone" />
                )}
                {timeZoneNotice && <p role="status">{timeZoneNotice}</p>}
                <div className="actions">
                  <button className="primary" type="submit" disabled={timeZoneBusy}>
                    {timeZoneBusy ? 'Saving…' : 'Save time zone'}
                  </button>
                </div>
              </form>
            ) : (
              <p className="muted">
                Changing the time zone needs the operations.resources.manage permission.
              </p>
            )}
          </section>

          <section className="card" aria-labelledby="calendars-heading">
            <h2 id="calendars-heading">Calendars</h2>
            {data.calendars.length === 0 ? (
              <EmptyState>No calendars yet.</EmptyState>
            ) : (
              <ul>
                {data.calendars.map((calendar) => (
                  <li key={calendar.calendarId}>
                    <strong>{calendar.name}</strong> · {calendar.timeZone} ·{' '}
                    {calendar.weeklyWindows.length} weekly windows ·{' '}
                    {calendar.dateOverrides.length} overrides ·{' '}
                    {calendar.datedExceptions.length} exceptions ·{' '}
                    {calendar.closures.length} closures
                    {canManage && (
                      <>
                        {' '}
                        <button
                          type="button"
                          onClick={() => startEdit(calendar)}
                        >
                          Edit
                        </button>{' '}
                        <button
                          type="button"
                          onClick={() => removeCalendar(calendar.calendarId)}
                        >
                          Delete
                        </button>
                      </>
                    )}
                  </li>
                ))}
              </ul>
            )}
            {canManage ? (
              <form className="operations-form" onSubmit={saveCalendar}>
                <h3>{editingCalendarId ? 'Edit calendar' : 'New calendar'}</h3>
                <label className="field">
                  <span>Name</span>
                  <input
                    value={name}
                    onChange={(event) => setName(event.target.value)}
                    required
                  />
                </label>
                <label className="field">
                  <span>Description</span>
                  <input
                    value={description}
                    onChange={(event) => setDescription(event.target.value)}
                  />
                </label>
                <label className="field">
                  <span>IANA time zone</span>
                  <input
                    value={calendarTimeZone}
                    onChange={(event) => setCalendarTimeZone(event.target.value)}
                    required
                  />
                </label>
                <label className="field">
                  <span>Weekly windows (JSON)</span>
                  <textarea
                    rows={6}
                    value={weeklyWindows}
                    onChange={(event) => setWeeklyWindows(event.target.value)}
                  />
                </label>
                <label className="field">
                  <span>Date overrides (JSON)</span>
                  <textarea
                    rows={3}
                    value={dateOverrides}
                    onChange={(event) => setDateOverrides(event.target.value)}
                  />
                </label>
                <label className="field">
                  <span>Dated exceptions (JSON)</span>
                  <textarea
                    rows={3}
                    value={datedExceptions}
                    onChange={(event) => setDatedExceptions(event.target.value)}
                  />
                </label>
                <label className="field">
                  <span>Closures (JSON)</span>
                  <textarea
                    rows={3}
                    value={closures}
                    onChange={(event) => setClosures(event.target.value)}
                  />
                </label>
                {calendarError && (
                  <ErrorNotice message={calendarError} title="Could not save calendar" />
                )}
                <div className="actions">
                  <button className="primary" type="submit" disabled={calendarBusy}>
                    {calendarBusy
                      ? 'Saving…'
                      : editingCalendarId
                        ? 'Save calendar'
                        : 'Create calendar'}
                  </button>
                  {editingCalendarId && (
                    <button type="button" onClick={resetCalendarForm}>
                      Cancel edit
                    </button>
                  )}
                </div>
              </form>
            ) : (
              <p className="muted">
                Changing calendars needs the operations.resources.manage permission.
              </p>
            )}
          </section>

          <section className="card" aria-labelledby="risk-policy-heading">
            <h2 id="risk-policy-heading">Commitment risk policy</h2>
            <p>
              Default lead time: {data.riskPolicy.defaultPolicy.atRiskLeadSeconds}s ·
              incomplete work required:{' '}
              {data.riskPolicy.defaultPolicy.requireIncompleteWork ? 'yes' : 'no'}
            </p>
            {data.riskPolicy.operationTypePolicies.length > 0 && (
              <ul>
                {data.riskPolicy.operationTypePolicies.map((policy) => (
                  <li key={policy.operationTypeKey ?? 'default'}>
                    {policy.operationTypeKey}: {policy.atRiskLeadSeconds}s · incomplete
                    work required: {policy.requireIncompleteWork ? 'yes' : 'no'}
                  </li>
                ))}
              </ul>
            )}
            {canManageRisk ? (
              <form className="operations-form" onSubmit={saveRiskPolicy}>
                <label className="field">
                  <span>Operation type key (blank for default)</span>
                  <input
                    value={policyOperationType}
                    onChange={(event) => setPolicyOperationType(event.target.value)}
                  />
                </label>
                <label className="field">
                  <span>At-risk lead seconds</span>
                  <input
                    type="number"
                    min={0}
                    value={policyLeadSeconds}
                    onChange={(event) => setPolicyLeadSeconds(event.target.value)}
                    required
                  />
                </label>
                <label className="field">
                  <span>
                    <input
                      type="checkbox"
                      checked={policyRequireIncomplete}
                      onChange={(event) => setPolicyRequireIncomplete(event.target.checked)}
                    />{' '}
                    Require incomplete work
                  </span>
                </label>
                {policyError && (
                  <ErrorNotice message={policyError} title="Could not update risk policy" />
                )}
                {policyNotice && <p role="status">{policyNotice}</p>}
                <div className="actions">
                  <button className="primary" type="submit" disabled={policyBusy}>
                    {policyBusy ? 'Saving…' : 'Save risk policy'}
                  </button>
                </div>
              </form>
            ) : (
              <p className="muted">
                Changing risk policy needs the operations.rules.manage permission.
              </p>
            )}
          </section>
        </div>
      )}
    </>
  );
}

