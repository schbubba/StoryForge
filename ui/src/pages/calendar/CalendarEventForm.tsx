import {
  useEffect,
  useId,
  useRef,
  useState,
  type FormEvent,
} from 'react';
import {
  calendarApi,
  type PlatformCalendar,
  type PlatformCalendarEntry,
  type PlatformCalendarEvent,
  type PlatformCalendarEventInput,
  type PlatformCalendarOccurrenceInput,
  type PlatformCalendarParticipant,
  type PlatformCalendarRecurrenceInput,
  type PlatformCalendarReminder,
} from '../../api/calendarApi';
import {
  ErrorNotice,
  LoadingState,
  errorState,
  type ErrorState,
} from '../../components/Feedback';
import {
  addDaysKey,
  defaultEventTimes,
  isValidDateKey,
  isValidTimeZone,
  occurrenceKeyForEntry,
  safeHttpUrl,
  utcToZonedDateTimeInput,
  zonedDateTimeInputToUtcIso,
} from '../../lib/calendarDates';

const WEEKDAY_TOKENS = ['MO', 'TU', 'WE', 'TH', 'FR', 'SA', 'SU'];
const MAX_REMINDERS = 5;

type RecurrenceFrequency = 'NONE' | 'DAILY' | 'WEEKLY';
type RecurrenceEnd = 'never' | 'count' | 'until';
type EditScope = 'occurrence' | 'series';
type CancelTarget = 'occurrence' | 'series';

type FormFields = {
  calendarId: string;
  title: string;
  description: string;
  location: string;
  meetingUrl: string;
  allDay: boolean;
  timeZone: string;
  startInput: string;
  endInput: string;
  startDate: string;
  endDateExclusive: string;
  visibility: string;
  status: string;
  recurrenceFrequency: RecurrenceFrequency;
  recurrenceInterval: string;
  recurrenceByDay: string[];
  recurrenceEnd: RecurrenceEnd;
  recurrenceCount: string;
  recurrenceUntil: string;
  reminders: string[];
  participantsText: string;
};

function weekdayTokenForDate(dateKey: string): string {
  const [year, month, day] = dateKey.split('-').map(Number);
  const dow = new Date(Date.UTC(year, month - 1, day)).getUTCDay();
  return WEEKDAY_TOKENS[(dow + 6) % 7];
}

function isFullEvent(
  value: { visibility?: string; title?: unknown },
): value is PlatformCalendarEvent {
  return typeof value.title === 'string';
}

function fieldsForCreate(
  calendars: PlatformCalendar[],
  defaultCalendarId: string | undefined,
  displayTimeZone: string,
): FormFields {
  const active = calendars.filter((calendar) => calendar.status === 'active');
  const chosen =
    active.find((calendar) => calendar.calendarId === defaultCalendarId) ??
    active[0];
  const timeZone = chosen?.timeZone || displayTimeZone;
  const times = defaultEventTimes(timeZone);
  return {
    calendarId: chosen?.calendarId ?? '',
    title: '',
    description: '',
    location: '',
    meetingUrl: '',
    allDay: false,
    timeZone,
    startInput: times.startInput,
    endInput: times.endInput,
    startDate: times.dateKey,
    endDateExclusive: addDaysKey(times.dateKey, 1),
    visibility: 'default',
    status: 'confirmed',
    recurrenceFrequency: 'NONE',
    recurrenceInterval: '1',
    recurrenceByDay: [],
    recurrenceEnd: 'never',
    recurrenceCount: '10',
    recurrenceUntil: '',
    reminders: [],
    participantsText: '',
  };
}

function fieldsForEvent(
  event: PlatformCalendarEvent,
  entry: PlatformCalendarEntry,
  occurrenceKey: string | null,
  occurrenceMode: boolean,
): FormFields {
  const exception =
    occurrenceMode && occurrenceKey
      ? event.exceptions.find(
          (item) =>
            item.occurrenceKey === occurrenceKey && item.action === 'modified',
        )
      : undefined;
  const allDay = occurrenceMode ? entry.allDay : event.allDay;
  const timedStart = occurrenceMode ? entry.startAt : event.startAt;
  const timedEnd = occurrenceMode ? entry.endAt : event.endAt;
  const allDayStart = occurrenceMode ? entry.startDate : event.startDate;
  const allDayEnd = occurrenceMode
    ? entry.endDateExclusive
    : event.endDateExclusive;
  const startInput = timedStart
    ? utcToZonedDateTimeInput(timedStart, event.timeZone)
    : '';
  const endInput = timedEnd
    ? utcToZonedDateTimeInput(timedEnd, event.timeZone)
    : '';
  const startDate = allDayStart ?? startInput.slice(0, 10);
  const endDateExclusive =
    allDayEnd ?? (startDate ? addDaysKey(startDate, 1) : '');
  const recurrence = event.recurrence;
  let recurrenceFrequency: RecurrenceFrequency = 'NONE';
  let recurrenceEnd: RecurrenceEnd = 'never';
  let recurrenceUntil = '';
  if (recurrence) {
    recurrenceFrequency =
      recurrence.frequency === 'DAILY' ? 'DAILY' : 'WEEKLY';
    if (recurrence.count != null) {
      recurrenceEnd = 'count';
    } else if (recurrence.until) {
      recurrenceEnd = 'until';
      recurrenceUntil = event.allDay
        ? recurrence.until.slice(0, 10)
        : (() => {
            const date = new Date(recurrence.until);
            return Number.isNaN(date.getTime())
              ? ''
              : date.toISOString().slice(0, 16);
          })();
    }
  }
  const reminderSource =
    occurrenceMode && exception?.reminders != null
      ? exception.reminders
      : event.reminders;
  const participants = event.participants ?? [];
  return {
    calendarId: event.calendarId,
    title: occurrenceMode
      ? entry.title || event.title
      : event.title,
    description:
      (occurrenceMode ? exception?.description ?? event.description : event.description) ??
      '',
    location:
      (occurrenceMode ? exception?.location ?? event.location : event.location) ??
      '',
    meetingUrl:
      (occurrenceMode
        ? exception?.meetingUrl ?? event.meetingUrl
        : event.meetingUrl) ?? '',
    allDay,
    timeZone: event.timeZone,
    startInput,
    endInput,
    startDate,
    endDateExclusive,
    visibility: event.visibility === 'private' ? 'private' : 'default',
    status: event.status === 'tentative' ? 'tentative' : 'confirmed',
    recurrenceFrequency,
    recurrenceInterval: String(recurrence?.interval ?? 1),
    recurrenceByDay: recurrence?.byDay ?? [],
    recurrenceEnd,
    recurrenceCount: String(recurrence?.count ?? 10),
    recurrenceUntil,
    reminders: (reminderSource ?? []).map((reminder) =>
      String(reminder.minutesBefore),
    ),
    participantsText: participants.map((item) => item.userId).join(', '),
  };
}

interface CalendarEventFormProps {
  mode: 'create' | 'edit';
  calendars: PlatformCalendar[];
  defaultCalendarId?: string;
  displayTimeZone: string;
  entry?: PlatformCalendarEntry;
  onClose: () => void;
  onSaved: (message: string) => void;
}

export function CalendarEventForm({
  mode,
  calendars,
  defaultCalendarId,
  displayTimeZone,
  entry,
  onClose,
  onSaved,
}: CalendarEventFormProps) {
  const titleId = useId();
  const dialogRef = useRef<HTMLDivElement>(null);
  const busyRef = useRef(false);
  const onCloseRef = useRef(onClose);
  onCloseRef.current = onClose;

  const [initialFields] = useState<FormFields>(() =>
    fieldsForCreate(calendars, defaultCalendarId, displayTimeZone),
  );
  const [fields, setFields] = useState<FormFields>(initialFields);
  const [event, setEvent] = useState<PlatformCalendarEvent | null>(null);
  const [etag, setEtag] = useState<string | null>(null);
  const [occurrenceKey, setOccurrenceKey] = useState<string | null>(null);
  const [editScope, setEditScope] = useState<EditScope>('series');
  const [loadingEvent, setLoadingEvent] = useState(mode === 'edit');
  const [loadError, setLoadError] = useState<ErrorState | null>(null);
  const [submitting, setSubmitting] = useState(false);
  const [cancelling, setCancelling] = useState(false);
  const [confirmCancel, setConfirmCancel] = useState<CancelTarget | null>(null);
  const [validationError, setValidationError] = useState<string | null>(null);
  const [actionError, setActionError] = useState<ErrorState | null>(null);

  const busy = submitting || cancelling;
  busyRef.current = busy;

  useEffect(() => {
    const previous = document.activeElement as HTMLElement | null;
    dialogRef.current?.focus();
    const onKeyDown = (event: KeyboardEvent) => {
      if (event.key === 'Escape') {
        if (!busyRef.current) {
          event.preventDefault();
          onCloseRef.current();
        }
        return;
      }
      if (event.key !== 'Tab') {
        return;
      }
      const focusable = Array.from(
        dialogRef.current?.querySelectorAll<HTMLElement>(
          'button:not([disabled]), [href], input:not([disabled]), select:not([disabled]), textarea:not([disabled])',
        ) ?? [],
      );
      if (focusable.length === 0) {
        event.preventDefault();
        dialogRef.current?.focus();
        return;
      }
      const first = focusable[0];
      const last = focusable[focusable.length - 1];
      if (event.shiftKey && document.activeElement === first) {
        event.preventDefault();
        last.focus();
      } else if (!event.shiftKey && document.activeElement === last) {
        event.preventDefault();
        first.focus();
      }
    };
    document.addEventListener('keydown', onKeyDown);
    return () => {
      document.removeEventListener('keydown', onKeyDown);
      previous?.focus?.();
    };
  }, []);

  useEffect(() => {
    if (mode !== 'edit' || !entry) {
      return;
    }
    let active = true;
    setLoadingEvent(true);
    setLoadError(null);
    calendarApi
      .event(entry.source.sourceId)
      .then((response) => {
        if (!active) {
          return;
        }
        if (!isFullEvent(response.data)) {
          setLoadError({
            message: 'Details for this private event are hidden.',
            requestId: null,
          });
          setLoadingEvent(false);
          return;
        }
        const loadedEvent = response.data;
        const key = occurrenceKeyForEntry(loadedEvent, entry);
        setEvent(loadedEvent);
        setEtag(response.etag ?? null);
        setOccurrenceKey(key);
        const scope: EditScope = key ? 'occurrence' : 'series';
        setEditScope(scope);
        setFields(
          fieldsForEvent(loadedEvent, entry, key, scope === 'occurrence'),
        );
        setLoadingEvent(false);
      })
      .catch((cause: unknown) => {
        if (!active) {
          return;
        }
        setLoadError(errorState(cause));
        setLoadingEvent(false);
      });
    return () => {
      active = false;
    };
  }, [entry, mode]);

  const activeCalendars = calendars.filter(
    (calendar) => calendar.status === 'active',
  );
  const selectedCalendar =
    mode === 'create'
      ? activeCalendars.find(
          (calendar) => calendar.calendarId === fields.calendarId,
        )
      : calendars.find(
          (calendar) => calendar.calendarId === event?.calendarId,
        );
  const isShared = Boolean(
    selectedCalendar && selectedCalendar.scope !== 'personal',
  );
  const occurrenceMode =
    mode === 'edit' && Boolean(occurrenceKey) && editScope === 'occurrence';
  const showRecurrence = !occurrenceMode;
  const showSeriesFields = !occurrenceMode;
  const showScopeChoice =
    mode === 'edit' && Boolean(event?.recurrence) && Boolean(occurrenceKey);

  const updateField = <Key extends keyof FormFields>(
    key: Key,
    value: FormFields[Key],
  ) => {
    setFields((current) => ({ ...current, [key]: value }));
  };

  const changeScope = (next: EditScope) => {
    if (!event || !entry || busy) {
      return;
    }
    setEditScope(next);
    setFields(
      fieldsForEvent(event, entry, occurrenceKey, next === 'occurrence'),
    );
    setValidationError(null);
    setActionError(null);
    setConfirmCancel(null);
  };

  const toggleAllDay = (checked: boolean) => {
    setFields((current) => {
      if (checked) {
        const startDate = current.startInput.slice(0, 10);
        const endDateExclusive =
          current.endInput.slice(0, 10) > startDate
            ? current.endInput.slice(0, 10)
            : addDaysKey(startDate, 1);
        return {
          ...current,
          allDay: true,
          startDate,
          endDateExclusive,
        };
      }
      const startDate = current.startDate;
      const endDate = current.endDateExclusive;
      return {
        ...current,
        allDay: false,
        startInput: `${startDate}T09:00`,
        endInput:
          endDate > addDaysKey(startDate, 1)
            ? `${endDate}T09:00`
            : `${startDate}T10:00`,
      };
    });
  };

  const updateReminder = (index: number, value: string) => {
    setFields((current) => ({
      ...current,
      reminders: current.reminders.map((item, itemIndex) =>
        itemIndex === index ? value : item,
      ),
    }));
  };

  const addReminder = () => {
    setFields((current) =>
      current.reminders.length >= MAX_REMINDERS
        ? current
        : { ...current, reminders: [...current.reminders, '10'] },
    );
  };

  const removeReminder = (index: number) => {
    setFields((current) => ({
      ...current,
      reminders: current.reminders.filter(
        (_, itemIndex) => itemIndex !== index,
      ),
    }));
  };

  const toggleRecurrenceDay = (token: string) => {
    setFields((current) => ({
      ...current,
      recurrenceByDay: current.recurrenceByDay.includes(token)
        ? current.recurrenceByDay.filter((item) => item !== token)
        : [...current.recurrenceByDay, token],
    }));
  };

  function validate(): string | null {
    if (mode === 'create' && !fields.calendarId) {
      return 'Select a calendar.';
    }
    if (!fields.title.trim()) {
      return 'Title is required.';
    }
    if (!isValidTimeZone(fields.timeZone)) {
      return 'Event time zone must be a valid IANA time zone name.';
    }
    if (fields.meetingUrl.trim() && !safeHttpUrl(fields.meetingUrl.trim())) {
      return 'Meeting URL must start with http:// or https://.';
    }
    if (fields.allDay) {
      if (
        !isValidDateKey(fields.startDate) ||
        !isValidDateKey(fields.endDateExclusive)
      ) {
        return 'Enter valid start and end dates.';
      }
      if (fields.endDateExclusive <= fields.startDate) {
        return 'End date (exclusive) must be after the start date.';
      }
    } else {
      if (
        !zonedDateTimeInputToUtcIso(fields.startInput, fields.timeZone) ||
        !zonedDateTimeInputToUtcIso(fields.endInput, fields.timeZone)
      ) {
        return 'Enter valid start and end date and times.';
      }
      if (
        zonedDateTimeInputToUtcIso(fields.endInput, fields.timeZone) <=
        zonedDateTimeInputToUtcIso(fields.startInput, fields.timeZone)
      ) {
        return 'End must be after the start.';
      }
    }
    for (const reminder of fields.reminders) {
      if (!/^\d+$/.test(reminder.trim())) {
        return 'Reminder minutes must be whole numbers of 0 or more.';
      }
    }
    if (showRecurrence && fields.recurrenceFrequency !== 'NONE') {
      const interval = Number(fields.recurrenceInterval);
      if (!Number.isInteger(interval) || interval < 1 || interval > 52) {
        return 'Recurrence interval must be a whole number from 1 to 52.';
      }
      if (fields.recurrenceEnd === 'count') {
        const count = Number(fields.recurrenceCount);
        if (!Number.isInteger(count) || count < 1 || count > 500) {
          return 'Recurrence count must be a whole number from 1 to 500.';
        }
      }
      if (fields.recurrenceEnd === 'until') {
        if (fields.allDay) {
          if (!isValidDateKey(fields.recurrenceUntil)) {
            return 'Enter a valid recurrence until date.';
          }
        } else {
          const untilDate = new Date(`${fields.recurrenceUntil}:00Z`);
          if (!/^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}$/.test(fields.recurrenceUntil) ||
            Number.isNaN(untilDate.getTime())) {
            return 'Enter a valid recurrence until date and time (UTC).';
          }
        }
      }
    }
    return null;
  }

  function reminderPayload(): PlatformCalendarReminder[] {
    return fields.reminders.map((value) => ({
      minutesBefore: Number(value.trim()),
      method: 'display',
    }));
  }

  function recurrencePayload(): PlatformCalendarRecurrenceInput | null {
    if (fields.recurrenceFrequency === 'NONE') {
      return null;
    }
    const startKey = fields.allDay
      ? fields.startDate
      : fields.startInput.slice(0, 10);
    const byDay =
      fields.recurrenceFrequency === 'WEEKLY'
        ? fields.recurrenceByDay.length > 0
          ? fields.recurrenceByDay
          : [weekdayTokenForDate(startKey)]
        : [];
    const recurrence: PlatformCalendarRecurrenceInput = {
      frequency: fields.recurrenceFrequency,
      interval: Number(fields.recurrenceInterval),
      byDay,
    };
    if (fields.recurrenceEnd === 'count') {
      recurrence.count = Number(fields.recurrenceCount);
    } else if (fields.recurrenceEnd === 'until') {
      recurrence.until = fields.allDay
        ? fields.recurrenceUntil
        : new Date(`${fields.recurrenceUntil}:00Z`).toISOString();
    }
    return recurrence;
  }

  function participantPayload(): PlatformCalendarParticipant[] {
    const existing = new Map(
      (event?.participants ?? []).map((participant) => [
        participant.userId,
        participant,
      ]),
    );
    const ids = fields.participantsText
      .split(',')
      .map((value) => value.trim())
      .filter(Boolean);
    const unique = Array.from(new Set(ids));
    return unique.map(
      (userId) =>
        existing.get(userId) ?? {
          userId,
          role: 'attendee',
          response: 'pending',
        },
    );
  }

  function timePayload(): Pick<
    PlatformCalendarEventInput,
    'allDay' | 'startAt' | 'endAt' | 'startDate' | 'endDateExclusive'
  > {
    if (fields.allDay) {
      return {
        allDay: true,
        startDate: fields.startDate,
        endDateExclusive: fields.endDateExclusive,
      };
    }
    return {
      allDay: false,
      startAt: zonedDateTimeInputToUtcIso(fields.startInput, fields.timeZone),
      endAt: zonedDateTimeInputToUtcIso(fields.endInput, fields.timeZone),
    };
  }

  function createPayload(): PlatformCalendarEventInput {
    const payload: PlatformCalendarEventInput = {
      calendarId: fields.calendarId,
      title: fields.title.trim(),
      description: fields.description.trim() || null,
      location: fields.location.trim() || null,
      meetingUrl: fields.meetingUrl.trim() || null,
      visibility: fields.visibility,
      status: fields.status,
      timeZone: fields.timeZone,
      reminders: reminderPayload(),
      ...timePayload(),
    };
    const recurrence = recurrencePayload();
    if (recurrence) {
      payload.recurrence = recurrence;
    }
    if (isShared) {
      payload.participants = participantPayload();
    }
    return payload;
  }

  function seriesPatchPayload(): PlatformCalendarEventInput {
    const payload: PlatformCalendarEventInput = {
      title: fields.title.trim(),
      description: fields.description.trim() || null,
      location: fields.location.trim() || null,
      meetingUrl: fields.meetingUrl.trim() || null,
      visibility: fields.visibility,
      status: fields.status,
      timeZone: fields.timeZone,
      recurrence: recurrencePayload(),
      reminders: reminderPayload(),
      ...timePayload(),
    };
    if (isShared) {
      payload.participants = participantPayload();
    }
    return payload;
  }

  function occurrencePayload(): PlatformCalendarOccurrenceInput {
    return {
      title: fields.title.trim(),
      description: fields.description.trim() || null,
      location: fields.location.trim() || null,
      meetingUrl: fields.meetingUrl.trim() || null,
      reminders: reminderPayload(),
      ...timePayload(),
    };
  }

  async function handleSubmit(submitEvent: FormEvent) {
    submitEvent.preventDefault();
    setValidationError(null);
    setActionError(null);
    const problem = validate();
    if (problem) {
      setValidationError(problem);
      return;
    }
    setSubmitting(true);
    try {
      if (mode === 'create') {
        await calendarApi.createEvent(createPayload());
        onSaved('Event created.');
      } else if (!event) {
        return;
      } else if (occurrenceMode && occurrenceKey) {
        await calendarApi.updateOccurrence(
          event.eventId,
          occurrenceKey,
          occurrencePayload(),
          etag,
        );
        onSaved('Occurrence updated.');
      } else {
        await calendarApi.updateEvent(event.eventId, seriesPatchPayload(), etag);
        onSaved('Event updated.');
      }
    } catch (cause) {
      setActionError(errorState(cause));
    } finally {
      setSubmitting(false);
    }
  }

  async function handleCancelConfirm() {
    if (!event || !confirmCancel) {
      return;
    }
    setCancelling(true);
    setActionError(null);
    try {
      if (confirmCancel === 'occurrence' && occurrenceKey) {
        await calendarApi.cancelOccurrence(event.eventId, occurrenceKey, etag);
        onSaved('Occurrence cancelled.');
      } else {
        await calendarApi.cancelEvent(event.eventId, etag);
        onSaved(event.recurrence ? 'Series cancelled.' : 'Event cancelled.');
      }
    } catch (cause) {
      setActionError(errorState(cause));
    } finally {
      setCancelling(false);
      setConfirmCancel(null);
    }
  }

  const dialogTitle =
    mode === 'create'
      ? 'New event'
      : occurrenceMode
        ? 'Edit occurrence'
        : 'Edit event';

  const cancelButtonLabel = occurrenceKey
    ? editScope === 'occurrence'
      ? 'Cancel this occurrence'
      : 'Cancel series'
    : 'Cancel event';

  const ready = mode === 'create' || Boolean(event);

  return (
    <div
      className="dialog-backdrop calendar-dialog-backdrop"
      onMouseDown={(mouseEvent) => {
        if (mouseEvent.target === mouseEvent.currentTarget && !busy) {
          onClose();
        }
      }}
    >
      <div
        className="dialog calendar-event-dialog"
        role="dialog"
        aria-modal="true"
        aria-labelledby={titleId}
        tabIndex={-1}
        ref={dialogRef}
      >
        <h2 id={titleId}>{dialogTitle}</h2>
        {loadingEvent && <LoadingState label="Loading event…" />}
        {loadError && (
          <ErrorNotice error={loadError} title="Could not load event">
            <div className="actions">
              <button type="button" onClick={onClose}>
                Close
              </button>
            </div>
          </ErrorNotice>
        )}
        {mode === 'edit' && !loadingEvent && !event && !loadError && (
          <div className="actions">
            <button type="button" onClick={onClose}>
              Close
            </button>
          </div>
        )}
        {loadingEvent && !loadError && (
          <div className="actions dialog-actions">
            <button type="button" onClick={onClose}>
              Close
            </button>
          </div>
        )}
        {ready && (
          <form
            className="calendar-event-form"
            onSubmit={handleSubmit}
            noValidate
          >
            {validationError && <ErrorNotice message={validationError} />}
            {actionError && <ErrorNotice error={actionError} />}
            {showScopeChoice && (
              <fieldset className="calendar-scope-choice">
                <legend>Apply changes to</legend>
                <label>
                  <input
                    type="radio"
                    name="calendar-edit-scope"
                    checked={editScope === 'occurrence'}
                    disabled={busy}
                    onChange={() => changeScope('occurrence')}
                  />
                  This occurrence only
                </label>
                <label>
                  <input
                    type="radio"
                    name="calendar-edit-scope"
                    checked={editScope === 'series'}
                    disabled={busy}
                    onChange={() => changeScope('series')}
                  />
                  All occurrences in this series
                </label>
              </fieldset>
            )}
            {occurrenceMode && (
              <p className="small muted">
                Changes apply to this occurrence only. The event time zone stays{' '}
                {fields.timeZone}.
              </p>
            )}
            {mode === 'create' && (
              <div className="field">
                <label htmlFor="calendar-event-calendar">Calendar</label>
                <select
                  id="calendar-event-calendar"
                  value={fields.calendarId}
                  disabled={busy}
                  onChange={(changeEvent) => {
                    const nextId = changeEvent.target.value;
                    const nextCalendar = activeCalendars.find(
                      (calendar) => calendar.calendarId === nextId,
                    );
                    setFields((current) => ({
                      ...current,
                      calendarId: nextId,
                      timeZone: nextCalendar?.timeZone || current.timeZone,
                    }));
                  }}
                  required
                >
                  {activeCalendars.length === 0 && (
                    <option value="">No active calendars</option>
                  )}
                  {activeCalendars.map((calendar) => (
                    <option
                      key={calendar.calendarId}
                      value={calendar.calendarId}
                    >
                      {calendar.name}
                      {calendar.scope === 'personal'
                        ? ' (personal)'
                        : calendar.projectId
                          ? ' (project)'
                          : ' (organization)'}
                    </option>
                  ))}
                </select>
              </div>
            )}
            <div className="field">
              <label htmlFor="calendar-event-title">Title</label>
              <input
                id="calendar-event-title"
                value={fields.title}
                disabled={busy}
                maxLength={200}
                onChange={(changeEvent) =>
                  updateField('title', changeEvent.target.value)
                }
                required
              />
            </div>
            <div className="field">
              <label htmlFor="calendar-event-description">Description</label>
              <textarea
                id="calendar-event-description"
                rows={3}
                value={fields.description}
                disabled={busy}
                onChange={(changeEvent) =>
                  updateField('description', changeEvent.target.value)
                }
              />
            </div>
            <div className="field">
              <label htmlFor="calendar-event-location">Location</label>
              <input
                id="calendar-event-location"
                value={fields.location}
                disabled={busy}
                maxLength={300}
                onChange={(changeEvent) =>
                  updateField('location', changeEvent.target.value)
                }
              />
            </div>
            <div className="field">
              <label htmlFor="calendar-event-meeting-url">Meeting URL</label>
              <input
                id="calendar-event-meeting-url"
                type="text"
                inputMode="url"
                value={fields.meetingUrl}
                disabled={busy}
                placeholder="https://"
                onChange={(changeEvent) =>
                  updateField('meetingUrl', changeEvent.target.value)
                }
              />
            </div>
            {showSeriesFields && (
              <div className="field">
                <label htmlFor="calendar-event-time-zone">
                  Event time zone (IANA)
                </label>
                <input
                  id="calendar-event-time-zone"
                  value={fields.timeZone}
                  disabled={busy}
                  list="calendar-time-zone-options"
                  onChange={(changeEvent) =>
                    updateField('timeZone', changeEvent.target.value)
                  }
                  required
                />
                <datalist id="calendar-time-zone-options">
                  <option value={displayTimeZone} />
                  {selectedCalendar && (
                    <option value={selectedCalendar.timeZone} />
                  )}
                  <option value="UTC" />
                </datalist>
              </div>
            )}
            {showSeriesFields && (
              <div className="field inline">
                <label>
                  <input
                    type="checkbox"
                    checked={fields.allDay}
                    disabled={busy}
                    onChange={(changeEvent) =>
                      toggleAllDay(changeEvent.target.checked)
                    }
                  />
                  All day
                </label>
              </div>
            )}
            {fields.allDay ? (
              <div className="calendar-form-row">
                <div className="field">
                  <label htmlFor="calendar-event-start-date">Start date</label>
                  <input
                    id="calendar-event-start-date"
                    type="date"
                    value={fields.startDate}
                    disabled={busy}
                    onChange={(changeEvent) =>
                      updateField('startDate', changeEvent.target.value)
                    }
                    required
                  />
                </div>
                <div className="field">
                  <label htmlFor="calendar-event-end-date">
                    End date (exclusive)
                  </label>
                  <input
                    id="calendar-event-end-date"
                    type="date"
                    value={fields.endDateExclusive}
                    disabled={busy}
                    onChange={(changeEvent) =>
                      updateField('endDateExclusive', changeEvent.target.value)
                    }
                    aria-describedby="calendar-event-end-date-help"
                    required
                  />
                  <p id="calendar-event-end-date-help" className="small muted">
                    The end date is not included. For one day, use the next
                    date.
                  </p>
                </div>
              </div>
            ) : (
              <div className="calendar-form-row">
                <div className="field">
                  <label htmlFor="calendar-event-start">Start</label>
                  <input
                    id="calendar-event-start"
                    type="datetime-local"
                    value={fields.startInput}
                    disabled={busy}
                    onChange={(changeEvent) =>
                      updateField('startInput', changeEvent.target.value)
                    }
                    required
                  />
                </div>
                <div className="field">
                  <label htmlFor="calendar-event-end">End</label>
                  <input
                    id="calendar-event-end"
                    type="datetime-local"
                    value={fields.endInput}
                    disabled={busy}
                    onChange={(changeEvent) =>
                      updateField('endInput', changeEvent.target.value)
                    }
                    required
                  />
                </div>
                <p className="small muted calendar-form-time-zone">
                  Start and end are entered in {fields.timeZone}.
                </p>
              </div>
            )}
            {showSeriesFields && (
              <div className="calendar-form-row">
                <div className="field">
                  <label htmlFor="calendar-event-visibility">Visibility</label>
                  <select
                    id="calendar-event-visibility"
                    value={fields.visibility}
                    disabled={busy}
                    onChange={(changeEvent) =>
                      updateField('visibility', changeEvent.target.value)
                    }
                    aria-describedby="calendar-event-visibility-help"
                  >
                    <option value="default">Default (calendar readers)</option>
                    <option value="private">Private (other readers see Busy)</option>
                  </select>
                  <p
                    id="calendar-event-visibility-help"
                    className="small muted"
                  >
                    Private events show only a Busy block to other readers.
                  </p>
                </div>
                <div className="field">
                  <label htmlFor="calendar-event-status">Status</label>
                  <select
                    id="calendar-event-status"
                    value={fields.status}
                    disabled={busy}
                    onChange={(changeEvent) =>
                      updateField('status', changeEvent.target.value)
                    }
                  >
                    <option value="confirmed">Confirmed</option>
                    <option value="tentative">Tentative</option>
                  </select>
                </div>
              </div>
            )}
            {showRecurrence && (
              <fieldset className="calendar-recurrence">
                <legend>Recurrence</legend>
                <div className="calendar-form-row">
                  <div className="field">
                    <label htmlFor="calendar-event-recurrence">
                      Repeat
                    </label>
                    <select
                      id="calendar-event-recurrence"
                      value={fields.recurrenceFrequency}
                      disabled={busy}
                      onChange={(changeEvent) =>
                        updateField(
                          'recurrenceFrequency',
                          changeEvent.target.value as RecurrenceFrequency,
                        )
                      }
                    >
                      <option value="NONE">Does not repeat</option>
                      <option value="DAILY">Daily</option>
                      <option value="WEEKLY">Weekly</option>
                    </select>
                  </div>
                  {fields.recurrenceFrequency !== 'NONE' && (
                    <div className="field">
                      <label htmlFor="calendar-event-recurrence-interval">
                        Every
                      </label>
                      <input
                        id="calendar-event-recurrence-interval"
                        type="number"
                        min={1}
                        max={52}
                        step={1}
                        value={fields.recurrenceInterval}
                        disabled={busy}
                        onChange={(changeEvent) =>
                          updateField(
                            'recurrenceInterval',
                            changeEvent.target.value,
                          )
                        }
                      />
                      <span className="small muted">
                        {fields.recurrenceFrequency === 'DAILY'
                          ? 'day(s)'
                          : 'week(s)'}
                      </span>
                    </div>
                  )}
                </div>
                {fields.recurrenceFrequency === 'WEEKLY' && (
                  <div className="field">
                    <span className="calendar-field-label">Repeat on</span>
                    <div className="calendar-weekday-options">
                      {WEEKDAY_TOKENS.map((token) => (
                        <label key={token}>
                          <input
                            type="checkbox"
                            checked={fields.recurrenceByDay.includes(token)}
                            disabled={busy}
                            onChange={() => toggleRecurrenceDay(token)}
                          />
                          {token}
                        </label>
                      ))}
                    </div>
                  </div>
                )}
                {fields.recurrenceFrequency !== 'NONE' && (
                  <>
                    <div className="field">
                      <label htmlFor="calendar-event-recurrence-end">
                        End repeat
                      </label>
                      <select
                        id="calendar-event-recurrence-end"
                        value={fields.recurrenceEnd}
                        disabled={busy}
                        onChange={(changeEvent) =>
                          updateField(
                            'recurrenceEnd',
                            changeEvent.target.value as RecurrenceEnd,
                          )
                        }
                      >
                        <option value="never">Never</option>
                        <option value="count">After a count</option>
                        <option value="until">On a date</option>
                      </select>
                    </div>
                    {fields.recurrenceEnd === 'count' && (
                      <div className="field">
                        <label htmlFor="calendar-event-recurrence-count">
                          Occurrences
                        </label>
                        <input
                          id="calendar-event-recurrence-count"
                          type="number"
                          min={1}
                          max={500}
                          step={1}
                          value={fields.recurrenceCount}
                          disabled={busy}
                          onChange={(changeEvent) =>
                            updateField(
                              'recurrenceCount',
                              changeEvent.target.value,
                            )
                          }
                        />
                      </div>
                    )}
                    {fields.recurrenceEnd === 'until' && (
                      <div className="field">
                        <label htmlFor="calendar-event-recurrence-until">
                          {fields.allDay
                            ? 'Until date'
                            : 'Until date and time (UTC)'}
                        </label>
                        <input
                          id="calendar-event-recurrence-until"
                          type={fields.allDay ? 'date' : 'datetime-local'}
                          value={fields.recurrenceUntil}
                          disabled={busy}
                          onChange={(changeEvent) =>
                            updateField(
                              'recurrenceUntil',
                              changeEvent.target.value,
                            )
                          }
                        />
                      </div>
                    )}
                  </>
                )}
              </fieldset>
            )}
            <fieldset className="calendar-reminders">
              <legend>Reminders</legend>
              <p className="small muted">
                Reminders are stored with the event and shown in calendar
                apps. This app does not send reminder notifications.
              </p>
              {fields.reminders.length === 0 && (
                <p className="small muted">No reminders.</p>
              )}
              {fields.reminders.map((reminder, index) => (
                <div className="calendar-reminder-row" key={index}>
                  <div className="field">
                    <label htmlFor={`calendar-event-reminder-${index}`}>
                      Minutes before start (reminder {index + 1})
                    </label>
                    <input
                      id={`calendar-event-reminder-${index}`}
                      type="number"
                      min={0}
                      step={1}
                      value={reminder}
                      disabled={busy}
                      onChange={(changeEvent) =>
                        updateReminder(index, changeEvent.target.value)
                      }
                    />
                  </div>
                  <button
                    type="button"
                    disabled={busy}
                    onClick={() => removeReminder(index)}
                  >
                    Remove reminder {index + 1}
                  </button>
                </div>
              ))}
              <button
                type="button"
                disabled={busy || fields.reminders.length >= MAX_REMINDERS}
                onClick={addReminder}
              >
                Add reminder
              </button>
            </fieldset>
            {showSeriesFields && isShared && (
              <div className="field">
                <label htmlFor="calendar-event-participants">
                  Internal participant user IDs
                </label>
                <input
                  id="calendar-event-participants"
                  value={fields.participantsText}
                  disabled={busy}
                  placeholder="user_1, user_2"
                  onChange={(changeEvent) =>
                    updateField('participantsText', changeEvent.target.value)
                  }
                  aria-describedby="calendar-event-participants-help"
                />
                <p id="calendar-event-participants-help" className="small muted">
                  Comma-separated internal user IDs. External guests and RSVPs
                  are not supported.
                </p>
              </div>
            )}
            {confirmCancel && (
              <div
                className="calendar-cancel-confirm"
                role="group"
                aria-labelledby="calendar-cancel-confirm-title"
              >
                <h3 id="calendar-cancel-confirm-title">
                  {confirmCancel === 'occurrence'
                    ? 'Cancel this occurrence?'
                    : event?.recurrence
                      ? 'Cancel the whole series?'
                      : 'Cancel this event?'}
                </h3>
                <p>
                  {confirmCancel === 'occurrence'
                    ? 'Only this occurrence is cancelled. The other occurrences stay.'
                    : event?.recurrence
                      ? 'All occurrences in this series are cancelled. To cancel one occurrence, choose This occurrence only. External calendar subscribers see the cancellation on their next sync.'
                      : 'The event is marked cancelled and removed from the calendar. External calendar subscribers see the cancellation on their next sync.'}
                </p>
                <div className="actions">
                  <button
                    type="button"
                    disabled={cancelling}
                    onClick={() => setConfirmCancel(null)}
                  >
                    Keep event
                  </button>
                  <button
                    type="button"
                    className="danger"
                    disabled={cancelling}
                    onClick={handleCancelConfirm}
                  >
                    {cancelling ? 'Cancelling…' : 'Yes, cancel'}
                  </button>
                </div>
              </div>
            )}
            <div className="actions dialog-actions calendar-form-actions">
              {mode === 'edit' && event && (
                <button
                  type="button"
                  className="danger calendar-cancel-event"
                  disabled={busy || confirmCancel !== null}
                  onClick={() =>
                    setConfirmCancel(
                      occurrenceMode ? 'occurrence' : 'series',
                    )
                  }
                >
                  {cancelButtonLabel}
                </button>
              )}
              <span className="calendar-form-spacer" />
              <button
                type="button"
                disabled={busy}
                onClick={onClose}
              >
                Cancel
              </button>
              <button
                type="submit"
                className="primary"
                disabled={busy || confirmCancel !== null}
                aria-busy={submitting || undefined}
              >
                {submitting
                  ? 'Saving…'
                  : mode === 'create'
                    ? 'Create event'
                    : occurrenceMode
                      ? 'Save occurrence'
                      : 'Save event'}
              </button>
            </div>
          </form>
        )}
      </div>
    </div>
  );
}
