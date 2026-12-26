import { useEffect, useMemo, useRef, useState, type FormEvent } from 'react';
import { Link, useSearchParams } from 'react-router-dom';
import {
  calendarApi,
  type PlatformCalendarEntriesQuery,
  type PlatformCalendarEntriesResponse,
  type PlatformCalendarEntry,
  type PlatformCalendarEventResponse,
} from '../api/calendarApi';
import {
  EmptyState,
  ErrorNotice,
  LoadingState,
  PermissionDenied,
  errorState,
  type ErrorState,
} from '../components/Feedback';
import { PageHeader } from '../components/PageHeader';
import {
  ALL_SOURCE_TYPES,
  CALENDAR_VIEWS,
  OPERATIONAL_SOURCE_TYPES,
  browserTimeZone,
  formatDateKey,
  isValidDateKey,
  monthStartKey,
  rangeForView,
  shiftDateForView,
  todayDateKey,
  type CalendarView,
} from '../lib/calendarDates';
import {
  SessionPermissionsBoundary,
  useSessionPermissions,
} from '../lib/sessionPermissions';
import { useAlive, useAsyncLoad } from '../lib/useAsyncLoad';
import { CalendarDetailPanel } from './calendar/CalendarDetailPanel';
import { CalendarEventForm } from './calendar/CalendarEventForm';
import { CalendarSharingPanel } from './calendar/CalendarSharingPanel';
import { CalendarViews } from './calendar/CalendarViews';
import {
  OPERATIONAL_SOURCE_OPTIONS,
  partialResultMessage,
  sourceLabel,
  statusLabel,
} from './calendar/calendarDisplay';

const VIEW_LABELS: Record<CalendarView, string> = {
  day: 'Day',
  week: 'Week',
  month: 'Month',
  agenda: 'Agenda',
};

const isOperationalSource = (value: string) =>
  (OPERATIONAL_SOURCE_TYPES as readonly string[]).includes(value);

function entryFromExternalEvent(
  event: PlatformCalendarEventResponse,
): PlatformCalendarEntry {
  const full = 'title' in event ? event : null;
  const busy = !full;
  return {
    entryId: `deep-link-${event.eventId}`,
    entryType: 'native_event',
    source: {
      sourceType: 'native_event',
      sourceId: event.eventId,
      calendarId: event.calendarId,
    },
    title: full ? full.title : 'Busy',
    startAt: event.startAt ?? undefined,
    endAt: event.endAt ?? undefined,
    pointInTime: false,
    allDay: event.allDay,
    startDate: event.startDate ?? undefined,
    endDateExclusive: event.endDateExclusive ?? undefined,
    timeZone: event.timeZone,
    status: event.status,
    category: 'event',
    visibility: busy ? 'busy' : 'default',
    deepLink: `/calendar?event=${encodeURIComponent(event.eventId)}`,
    editableInCalendar: false,
    allowedActions: [],
  };
}

function defaultCalendarView(): CalendarView {
  if (
    typeof window !== 'undefined' &&
    typeof window.matchMedia === 'function' &&
    window.matchMedia('(max-width: 800px)').matches
  ) {
    return 'agenda';
  }
  return 'week';
}

export function CalendarPage() {
  return (
    <SessionPermissionsBoundary>
      <CalendarContent />
    </SessionPermissionsBoundary>
  );
}

function CalendarContent() {
  const { can, identity } = useSessionPermissions();
  const canRead = can('calendar.read');
  const canWrite = can('calendar.write');
  const [searchParams, setSearchParams] = useSearchParams();
  const alive = useAlive();

  const defaultViewRef = useRef<CalendarView>(defaultCalendarView());
  const rawView = searchParams.get('view');
  const view: CalendarView = CALENDAR_VIEWS.includes(rawView as CalendarView)
    ? (rawView as CalendarView)
    : defaultViewRef.current;
  const rawDate = searchParams.get('date');
  const [displayZone, setDisplayZone] = useState(browserTimeZone);
  const dateKey = isValidDateKey(rawDate)
    ? rawDate
    : todayDateKey(displayZone);
  const displayTimeZone = displayZone;

  const [filtersOpen, setFiltersOpen] = useState(false);
  const [pendingAgendaFocus, setPendingAgendaFocus] = useState(false);
  const [creating, setCreating] = useState(false);
  const [editingEntry, setEditingEntry] =
    useState<PlatformCalendarEntry | null>(null);
  const [liveNotice, setLiveNotice] = useState('');
  const [sharingOpen, setSharingOpen] = useState(
    () => searchParams.get('tab') === 'connections',
  );

  const updateParams = (
    changes: Record<string, string | null>,
    options?: { replace?: boolean },
  ) => {
    const next = new URLSearchParams(searchParams);
    for (const [key, value] of Object.entries(changes)) {
      if (value === null || value === '') {
        next.delete(key);
      } else {
        next.set(key, value);
      }
    }
    setSearchParams(next, { replace: Boolean(options?.replace) });
  };

  const calendarsLoad = useAsyncLoad(
    () => calendarApi.calendars(),
    canRead,
  );
  const calendars = useMemo(
    () => calendarsLoad.data?.calendars ?? [],
    [calendarsLoad.data],
  );
  const activeCalendars = useMemo(
    () => calendars.filter((calendar) => calendar.status === 'active'),
    [calendars],
  );

  const sourcesParam = searchParams.get('sources');
  const availableOperationalOptions = useMemo(
    () =>
      OPERATIONAL_SOURCE_OPTIONS.filter((option) =>
        can(option.permission),
      ),
    [can],
  );
  const availableOperationalTypes = useMemo(
    () => availableOperationalOptions.map((option) => option.type as string),
    [availableOperationalOptions],
  );
  const operationalSources = useMemo<string[]>(() => {
    const available = new Set(availableOperationalTypes);
    if (sourcesParam === null) {
      return [...availableOperationalTypes];
    }
    if (sourcesParam === 'none') {
      return [];
    }
    return sourcesParam
      .split(',')
      .filter((value) => isOperationalSource(value) && available.has(value));
  }, [availableOperationalTypes, sourcesParam]);

  const setOperationalSources = (next: string[]) => {
    const all = availableOperationalTypes;
    const value =
      next.length === all.length && all.every((item) => next.includes(item))
        ? null
        : next.length === 0
          ? 'none'
          : next.join(',');
    updateParams({ sources: value });
  };

  const toggleOperationalSource = (sourceType: string) => {
    setOperationalSources(
      operationalSources.includes(sourceType)
        ? operationalSources.filter((item) => item !== sourceType)
        : [...operationalSources, sourceType],
    );
  };

  const calendarsParam = searchParams.get('calendars');
  const selectedCalendarIds = useMemo(() => {
    if (calendarsParam === null) {
      return calendars.map((calendar) => calendar.calendarId);
    }
    if (calendarsParam === 'none') {
      return [];
    }
    const wanted = new Set(calendarsParam.split(','));
    return calendars
      .filter((calendar) => wanted.has(calendar.calendarId))
      .map((calendar) => calendar.calendarId);
  }, [calendars, calendarsParam]);

  const calendarsLoaded = calendarsLoad.data !== null;
  useEffect(() => {
    if (
      !calendarsLoaded ||
      calendarsParam === null ||
      calendarsParam === 'none'
    ) {
      return;
    }
    const wanted = calendarsParam.split(',').filter(Boolean);
    if (
      wanted.length > 0 &&
      wanted.every(
        (id) => !calendars.some((calendar) => calendar.calendarId === id),
      )
    ) {
      const next = new URLSearchParams(searchParams);
      next.delete('calendars');
      setSearchParams(next, { replace: true });
    }
  }, [calendars, calendarsLoaded, calendarsParam, searchParams, setSearchParams]);

  const setCalendarSelection = (next: string[]) => {
    const allIds = calendars.map((calendar) => calendar.calendarId);
    const value =
      next.length === allIds.length &&
      allIds.every((id) => next.includes(id))
        ? null
        : next.length === 0
          ? 'none'
          : allIds.filter((id) => next.includes(id)).join(',') ||
            'none';
    updateParams({ calendars: value });
  };

  const toggleCalendar = (calendarId: string) => {
    const next = selectedCalendarIds.includes(calendarId)
      ? selectedCalendarIds.filter((id) => id !== calendarId)
      : [...selectedCalendarIds, calendarId];
    setCalendarSelection(next);
  };

  const projectId = searchParams.get('projectId') ?? '';
  const operationId = searchParams.get('operationId') ?? '';
  const resourceId = searchParams.get('resourceId') ?? '';

  const range = useMemo(
    () => rangeForView(view, dateKey, displayTimeZone),
    [dateKey, displayTimeZone, view],
  );

  const nativeSelected = selectedCalendarIds.length > 0;
  const effectiveSources = useMemo(() => {
    const list = [...operationalSources];
    if (nativeSelected) {
      list.push('native_event');
    }
    return list;
  }, [nativeSelected, operationalSources]);

  const queryReady =
    canRead && calendarsLoaded && effectiveSources.length > 0;

  const entriesParams = useMemo<PlatformCalendarEntriesQuery>(() => {
    const allSources = [...ALL_SOURCE_TYPES] as string[];
    const sourcesValue =
      effectiveSources.length === allSources.length &&
      allSources.every((item) => effectiveSources.includes(item))
        ? undefined
        : effectiveSources;
    const calendarIdsValue =
      calendarsParam !== null && selectedCalendarIds.length > 0
        ? selectedCalendarIds
        : undefined;
    return {
      from: range.from.toISOString(),
      to: range.to.toISOString(),
      ...(sourcesValue ? { sources: sourcesValue } : {}),
      ...(calendarIdsValue ? { calendarIds: calendarIdsValue } : {}),
      ...(projectId ? { projectId } : {}),
      ...(operationId ? { operationId } : {}),
      ...(resourceId ? { resourceId } : {}),
      limit: 200,
    };
  }, [
    calendarsParam,
    effectiveSources,
    operationId,
    projectId,
    range.from,
    range.to,
    resourceId,
    selectedCalendarIds,
  ]);
  const queryKey = useMemo(
    () => JSON.stringify({ query: entriesParams, displayTimeZone }),
    [displayTimeZone, entriesParams],
  );
  const paramsRef = useRef(entriesParams);
  paramsRef.current = entriesParams;

  const [entriesData, setEntriesData] =
    useState<PlatformCalendarEntriesResponse | null>(null);
  const [loadedQueryKey, setLoadedQueryKey] = useState<string | null>(null);
  const [extraEntries, setExtraEntries] = useState<PlatformCalendarEntry[]>([]);
  const [nextCursor, setNextCursor] = useState<string | null>(null);
  const [entriesError, setEntriesError] = useState<ErrorState | null>(null);
  const [entriesBusy, setEntriesBusy] = useState(false);
  const [moreBusy, setMoreBusy] = useState(false);
  const [moreError, setMoreError] = useState<ErrorState | null>(null);
  const [entriesReloadToken, setEntriesReloadToken] = useState(0);
  const entriesRequest = useRef(0);
  const lastQueryKey = useRef<string>('');

  useEffect(() => {
    const id = ++entriesRequest.current;
    setEntriesError(null);
    setMoreError(null);
    setMoreBusy(false);
    setExtraEntries([]);
    setNextCursor(null);
    if (!queryReady) {
      setEntriesData(null);
      setEntriesBusy(false);
      lastQueryKey.current = queryKey;
      return;
    }
    const queryChanged = lastQueryKey.current !== queryKey;
    lastQueryKey.current = queryKey;
    if (queryChanged) {
      setEntriesData(null);
    }
    setEntriesBusy(true);
    calendarApi
      .entries(paramsRef.current)
      .then((response) => {
        if (!alive.current || id !== entriesRequest.current) {
          return;
        }
        setEntriesData(response);
        setLoadedQueryKey(queryKey);
        setExtraEntries([]);
        setNextCursor(response.nextCursor ?? null);
        setEntriesBusy(false);
        if (
          response.displayTimeZone &&
          response.displayTimeZone !== displayZone
        ) {
          setDisplayZone(response.displayTimeZone);
        }
      })
      .catch((cause: unknown) => {
        if (!alive.current || id !== entriesRequest.current) {
          return;
        }
        setEntriesError(
          errorState(cause, () =>
            setEntriesReloadToken((value) => value + 1),
          ),
        );
        setEntriesBusy(false);
      });
  }, [
    alive,
    displayZone,
    entriesReloadToken,
    queryKey,
    queryReady,
  ]);

  const reloadEntries = () => {
    setEntriesReloadToken((value) => value + 1);
  };

  const refreshCalendar = () => {
    reloadEntries();
    calendarsLoad.reload();
  };

  const refreshAfterAction = (message: string) => {
    setLiveNotice(message);
    refreshCalendar();
  };

  useEffect(() => {
    if (
      !pendingAgendaFocus ||
      view !== 'agenda' ||
      entriesBusy ||
      loadedQueryKey !== queryKey
    ) {
      return;
    }
    const heading = document.getElementById('calendar-agenda-heading');
    if (!heading) {
      return;
    }
    // Move focus once for the explicit Escape action; later data refreshes must
    // not pull focus back to the agenda heading.
    heading.focus();
    setPendingAgendaFocus(false);
  }, [
    entriesBusy,
    loadedQueryKey,
    pendingAgendaFocus,
    queryKey,
    view,
  ]);

  const allEntries = useMemo(() => {
    const seen = new Set<string>();
    const combined: PlatformCalendarEntry[] = [];
    for (const entry of [...(entriesData?.entries ?? []), ...extraEntries]) {
      if (!seen.has(entry.entryId)) {
        seen.add(entry.entryId);
        combined.push(entry);
      }
    }
    return combined;
  }, [entriesData, extraEntries]);

  async function loadMoreEntries() {
    if (!nextCursor || moreBusy) {
      return;
    }
    setMoreBusy(true);
    setMoreError(null);
    const queryId = entriesRequest.current;
    try {
      const response = await calendarApi.entries({
        ...paramsRef.current,
        cursor: nextCursor,
      });
      if (!alive.current || entriesRequest.current !== queryId) {
        return;
      }
      setExtraEntries((current) => [...current, ...response.entries]);
      setNextCursor(response.nextCursor ?? null);
    } catch (cause) {
      if (!alive.current || entriesRequest.current !== queryId) {
        return;
      }
      setMoreError(errorState(cause));
    } finally {
      if (alive.current && entriesRequest.current === queryId) {
        setMoreBusy(false);
      }
    }
  }

  const selectedEntryId = searchParams.get('entry');
  const eventParam = searchParams.get('event');
  const selectedEntry = useMemo(
    () =>
      selectedEntryId
        ? allEntries.find((entry) => entry.entryId === selectedEntryId) ?? null
        : null,
    [allEntries, selectedEntryId],
  );

  const [externalEvent, setExternalEvent] =
    useState<PlatformCalendarEventResponse | null>(null);
  const [externalEventBusy, setExternalEventBusy] = useState(false);
  const [externalEventError, setExternalEventError] =
    useState<ErrorState | null>(null);
  const [externalReloadToken, setExternalReloadToken] = useState(0);
  const fetchedEventRef = useRef<string | null>(null);

  useEffect(() => {
    if (!canRead || !eventParam || selectedEntryId) {
      if (!eventParam) {
        fetchedEventRef.current = null;
        setExternalEvent(null);
        setExternalEventBusy(false);
        setExternalEventError(null);
      }
      return;
    }
    const match = allEntries.find(
      (entry) =>
        entry.entryType === 'native_event' &&
        entry.source.sourceId === eventParam,
    );
    if (match) {
      const next = new URLSearchParams(searchParams);
      next.set('entry', match.entryId);
      next.delete('event');
      setSearchParams(next, { replace: true });
      return;
    }
    if (calendarsLoad.busy || entriesBusy) {
      return;
    }
    if (queryReady && !entriesData && !entriesError) {
      return;
    }
    if (fetchedEventRef.current === eventParam) {
      return;
    }
    fetchedEventRef.current = eventParam;
    setExternalEvent(null);
    setExternalEventError(null);
    setExternalEventBusy(true);
    let active = true;
    calendarApi
      .event(eventParam)
      .then((response) => {
        if (!active) {
          return;
        }
        setExternalEvent(response.data);
        setExternalEventBusy(false);
      })
      .catch((cause: unknown) => {
        if (!active) {
          return;
        }
        setExternalEventError(
          errorState(cause, () => {
            fetchedEventRef.current = null;
            setExternalReloadToken((value) => value + 1);
          }),
        );
        setExternalEventBusy(false);
      });
    return () => {
      active = false;
    };
  }, [
    allEntries,
    canRead,
    calendarsLoad.busy,
    entriesBusy,
    entriesData,
    entriesError,
    eventParam,
    externalReloadToken,
    queryReady,
    searchParams,
    selectedEntryId,
    setSearchParams,
  ]);

  const panelEntry =
    selectedEntry ?? (externalEvent ? entryFromExternalEvent(externalEvent) : null);
  const showPanel = Boolean(selectedEntryId || eventParam);
  const panelLoading =
    !panelEntry &&
    (externalEventBusy ||
      (Boolean(selectedEntryId) && entriesBusy && !externalEventError));

  const partialMessage = entriesData
    ? partialResultMessage(entriesData)
    : null;

  let rangeSummary = '';
  if (view === 'month') {
    rangeSummary = formatDateKey(monthStartKey(dateKey), {
      month: 'long',
      year: 'numeric',
    });
  } else if (view === 'week') {
    rangeSummary = `Week of ${formatDateKey(range.dayKeys[0], {
      month: 'short',
      day: 'numeric',
      year: 'numeric',
    })}`;
  } else if (view === 'agenda') {
    rangeSummary = `${formatDateKey(range.startDateKey, {
      month: 'short',
      day: 'numeric',
      year: 'numeric',
    })} – ${formatDateKey(
      range.dayKeys[range.dayKeys.length - 1] ?? range.startDateKey,
      { month: 'short', day: 'numeric', year: 'numeric' },
    )}`;
  } else {
    rangeSummary = formatDateKey(dateKey, {
      weekday: 'long',
      month: 'long',
      day: 'numeric',
      year: 'numeric',
    });
  }

  const myCalendars = calendars.filter(
    (calendar) =>
      calendar.scope === 'personal' ||
      (identity?.userId && calendar.ownerUserId === identity.userId),
  );
  const sharedCalendars = calendars.filter(
    (calendar) => !myCalendars.includes(calendar),
  );

  const closePanel = () => {
    updateParams({ entry: null, event: null });
  };

  const escapeToAgenda = () => {
    updateParams({ view: 'agenda' });
    setPendingAgendaFocus(true);
  };

  const handleOwnerFilterSubmit = (formEvent: FormEvent<HTMLFormElement>) => {
    formEvent.preventDefault();
    const form = new FormData(formEvent.currentTarget);
    const value = (name: string) => String(form.get(name) ?? '').trim();
    updateParams({
      projectId: value('projectId') || null,
      operationId: value('operationId') || null,
      resourceId: value('resourceId') || null,
    });
  };

  const ownerChips = [
    { key: 'projectId', label: 'Project' },
    { key: 'operationId', label: 'Operation' },
    { key: 'resourceId', label: 'Resource' },
  ].filter(({ key }) => Boolean(searchParams.get(key)));

  const headerActions = canWrite ? (
    <>
      <button type="button" onClick={() => setSharingOpen(true)}>
        Sharing &amp; sync
      </button>
      <button
        type="button"
        className="primary"
        disabled={activeCalendars.length === 0}
        onClick={() => setCreating(true)}
      >
        New event
      </button>
    </>
  ) : undefined;

  return (
    <>
      <PageHeader
        title="Calendar"
        description="See native events and Operations work in one calendar. Changes to operational entries use their owning records."
        actions={headerActions}
      />
      {!canRead ? (
        <PermissionDenied>
          The Calendar needs the calendar.read permission.
        </PermissionDenied>
      ) : (
        <>
          {sharingOpen && canWrite && (
            <CalendarSharingPanel
              calendars={calendars}
              onClose={() => {
                setSharingOpen(false);
                if (searchParams.get('tab') === 'connections') {
                  updateParams({ tab: null }, { replace: true });
                }
              }}
            />
          )}
          <div
            className={liveNotice ? 'notice' : 'sr-only'}
            role="status"
            aria-live="polite"
          >
            {liveNotice}
          </div>
          {calendarsLoad.error && (
            <ErrorNotice
              error={calendarsLoad.error}
              title="Could not load calendars"
              onRetry={calendarsLoad.reload}
            />
          )}
          {calendarsLoad.busy && !calendarsLoad.data && (
            <LoadingState label="Loading calendars…" />
          )}
          <div className="calendar-toolbar card">
            <div className="calendar-toolbar-row">
              <div
                className="calendar-view-tabs"
                role="group"
                aria-label="Calendar view"
              >
                {CALENDAR_VIEWS.map((item) => (
                  <button
                    key={item}
                    type="button"
                    className={view === item ? 'primary' : ''}
                    aria-pressed={view === item}
                    onClick={() => updateParams({ view: item })}
                  >
                    {VIEW_LABELS[item]}
                  </button>
                ))}
              </div>
              <div className="calendar-date-nav">
                <button
                  type="button"
                  onClick={refreshCalendar}
                  disabled={entriesBusy || calendarsLoad.busy}
                  aria-busy={entriesBusy || undefined}
                >
                  {entriesBusy ? 'Refreshing…' : 'Refresh'}
                </button>
                <button
                  type="button"
                  onClick={() =>
                    updateParams({ date: todayDateKey(displayTimeZone) })
                  }
                >
                  Today
                </button>
                <button
                  type="button"
                  aria-label={`Previous ${view}`}
                  onClick={() =>
                    updateParams({
                      date: shiftDateForView(view, dateKey, -1),
                    })
                  }
                >
                  Previous
                </button>
                <button
                  type="button"
                  aria-label={`Next ${view}`}
                  onClick={() =>
                    updateParams({
                      date: shiftDateForView(view, dateKey, 1),
                    })
                  }
                >
                  Next
                </button>
                <label className="calendar-date-input" htmlFor="calendar-date">
                  Date
                </label>
                <input
                  id="calendar-date"
                  type="date"
                  value={dateKey}
                  onChange={(changeEvent) => {
                    if (isValidDateKey(changeEvent.target.value)) {
                      updateParams({ date: changeEvent.target.value });
                    }
                  }}
                />
                <button
                  type="button"
                  className="calendar-filters-toggle"
                  aria-expanded={filtersOpen}
                  aria-controls="calendar-filters"
                  onClick={() => setFiltersOpen((open) => !open)}
                >
                  Filters
                </button>
              </div>
            </div>
            <p className="calendar-range-summary" aria-live="polite">
              Showing {rangeSummary}. {allEntries.length}{' '}
              {allEntries.length === 1 ? 'entry' : 'entries'}.
              {entriesBusy ? ' Refreshing…' : ''}
            </p>
            <p className="calendar-display-zone small muted">
              Display time zone: <strong>{displayTimeZone}</strong>.{' '}
              <Link to="/settings">Change in settings</Link>
            </p>
          </div>
          {partialMessage && (
            <p className="notice notice-warning" role="status">
              {partialMessage}
            </p>
          )}
          <div
            className={`calendar-layout${showPanel ? ' has-detail' : ''}`}
          >
            <aside
              className="card calendar-filters"
              id="calendar-filters"
              data-open={filtersOpen ? 'true' : 'false'}
              aria-label="Calendar filters"
            >
              <div className="calendar-filters-header">
                <h2>Filters</h2>
              </div>
              <details className="calendar-filter-group" open>
                <summary>My calendars</summary>
                {myCalendars.length === 0 ? (
                  <p className="small muted">No personal calendars.</p>
                ) : (
                  <ul className="calendar-check-list">
                    {myCalendars.map((calendar) => (
                      <li key={calendar.calendarId}>
                        <label>
                          <input
                            type="checkbox"
                            checked={selectedCalendarIds.includes(
                              calendar.calendarId,
                            )}
                            onChange={() => toggleCalendar(calendar.calendarId)}
                          />
                          {calendar.name}
                          {calendar.status === 'archived' ? ' (archived)' : ''}
                        </label>
                      </li>
                    ))}
                  </ul>
                )}
              </details>
              <details className="calendar-filter-group" open>
                <summary>Shared calendars</summary>
                {sharedCalendars.length === 0 ? (
                  <p className="small muted">No shared calendars.</p>
                ) : (
                  <ul className="calendar-check-list">
                    {sharedCalendars.map((calendar) => (
                      <li key={calendar.calendarId}>
                        <label>
                          <input
                            type="checkbox"
                            checked={selectedCalendarIds.includes(
                              calendar.calendarId,
                            )}
                            onChange={() => toggleCalendar(calendar.calendarId)}
                          />
                          {calendar.name}
                          {calendar.status === 'archived' ? ' (archived)' : ''}
                        </label>
                      </li>
                    ))}
                  </ul>
                )}
              </details>
              {availableOperationalOptions.length > 0 && (
                <fieldset className="calendar-filter-group">
                  <legend>Operational overlays</legend>
                  <ul className="calendar-check-list">
                    {availableOperationalOptions.map((option) => (
                      <li key={option.type}>
                        <label>
                          <input
                            type="checkbox"
                            checked={operationalSources.includes(option.type)}
                            onChange={() => toggleOperationalSource(option.type)}
                          />
                          {option.label}
                        </label>
                      </li>
                    ))}
                  </ul>
                </fieldset>
              )}
              <form
                className="calendar-owner-filters"
                key={`${projectId}|${operationId}|${resourceId}`}
                onSubmit={handleOwnerFilterSubmit}
              >
                <h3>Owner filters</h3>
                <div className="field">
                  <label htmlFor="calendar-filter-project">Project ID</label>
                  <input
                    id="calendar-filter-project"
                    name="projectId"
                    defaultValue={projectId}
                  />
                </div>
                <div className="field">
                  <label htmlFor="calendar-filter-operation">
                    Operation ID
                  </label>
                  <input
                    id="calendar-filter-operation"
                    name="operationId"
                    defaultValue={operationId}
                  />
                </div>
                <div className="field">
                  <label htmlFor="calendar-filter-resource">Resource ID</label>
                  <input
                    id="calendar-filter-resource"
                    name="resourceId"
                    defaultValue={resourceId}
                  />
                </div>
                <button type="submit">Apply owner filters</button>
              </form>
              {ownerChips.length > 0 && (
                <ul
                  className="calendar-active-filters"
                  aria-label="Active owner filters"
                >
                  {ownerChips.map((chip) => (
                    <li key={chip.key} className="calendar-filter-chip">
                      <span>
                        {chip.label}: {searchParams.get(chip.key)}
                      </span>
                      <button
                        type="button"
                        aria-label={`Clear ${chip.label} filter`}
                        onClick={() => updateParams({ [chip.key]: null })}
                      >
                        Clear
                      </button>
                    </li>
                  ))}
                </ul>
              )}
              {entriesData && entriesData.sourceStatus.length > 0 && (
                <div className="calendar-source-status">
                  <h3>Source status</h3>
                  <ul>
                    {entriesData.sourceStatus.map((item) => (
                      <li key={item.source}>
                        <span>
                          {sourceLabel(item.source)}: {statusLabel(item.status)}{' '}
                          ({item.count})
                        </span>
                      </li>
                    ))}
                  </ul>
                </div>
              )}
            </aside>
            <div className="calendar-main">
              {entriesError && (
                <ErrorNotice
                  error={entriesError}
                  title="Could not load calendar entries"
                  onRetry={reloadEntries}
                />
              )}
              {!queryReady && calendarsLoaded && (
                <EmptyState>
                  Select at least one source or calendar to show entries.
                </EmptyState>
              )}
              {queryReady && entriesBusy && !entriesData && (
                <LoadingState label="Loading calendar entries…" />
              )}
              {entriesData && (
                <>
                  <CalendarViews
                    entries={allEntries}
                    view={view}
                    selectedDateKey={dateKey}
                    dayKeys={range.dayKeys}
                    startDateKey={range.startDateKey}
                    displayTimeZone={displayTimeZone}
                    selectedEntryId={selectedEntryId}
                    onSelectEntry={(entryId) =>
                      updateParams({ entry: entryId, event: null })
                    }
                    onSelectDate={(nextDate) =>
                      updateParams({ date: nextDate })
                    }
                    onEscapeToAgenda={escapeToAgenda}
                  />
                  {moreError && <ErrorNotice error={moreError} />}
                  {nextCursor && (
                    <div className="actions calendar-load-more">
                      <button
                        type="button"
                        disabled={moreBusy}
                        aria-busy={moreBusy || undefined}
                        onClick={loadMoreEntries}
                      >
                        {moreBusy ? 'Loading more…' : 'Load more entries'}
                      </button>
                    </div>
                  )}
                </>
              )}
            </div>
            {showPanel && (
              <div className="calendar-detail-column">
                {panelLoading ? (
                  <aside
                    className="card calendar-detail"
                    id="calendar-detail-panel"
                    aria-label="Entry details"
                  >
                    <div className="calendar-detail-header">
                      <h2>Entry details</h2>
                      <button type="button" onClick={closePanel}>
                        Close
                      </button>
                    </div>
                    <LoadingState label="Loading event…" />
                  </aside>
                ) : externalEventError && !panelEntry ? (
                  <aside
                    className="card calendar-detail"
                    id="calendar-detail-panel"
                    aria-label="Entry details"
                  >
                    <div className="calendar-detail-header">
                      <h2>Entry details</h2>
                      <button type="button" onClick={closePanel}>
                        Close
                      </button>
                    </div>
                    <ErrorNotice
                      error={externalEventError}
                      title="Could not load event"
                    />
                  </aside>
                ) : (
                  <CalendarDetailPanel
                    entry={panelEntry}
                    displayTimeZone={displayTimeZone}
                    canWrite={canWrite}
                    onClose={closePanel}
                    onEdit={(entry) => setEditingEntry(entry)}
                    onActionDone={refreshAfterAction}
                    onRefresh={refreshCalendar}
                  />
                )}
              </div>
            )}
          </div>
          {creating && (
            <CalendarEventForm
              mode="create"
              calendars={calendars}
              displayTimeZone={displayTimeZone}
              onClose={() => setCreating(false)}
              onSaved={(message) => {
                setCreating(false);
                refreshAfterAction(message);
              }}
            />
          )}
          {editingEntry && (
            <CalendarEventForm
              mode="edit"
              calendars={calendars}
              displayTimeZone={displayTimeZone}
              entry={editingEntry}
              onClose={() => setEditingEntry(null)}
              onSaved={(message) => {
                setEditingEntry(null);
                refreshAfterAction(message);
              }}
            />
          )}
        </>
      )}
    </>
  );
}
