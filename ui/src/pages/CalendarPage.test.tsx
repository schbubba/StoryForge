import { afterEach, describe, expect, it, vi } from 'vitest';
import {
  act,
  fireEvent,
  render,
  screen,
  waitFor,
  within,
} from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import {
  RouterProvider,
  createMemoryRouter,
  useLocation,
} from 'react-router-dom';
import type {
  PlatformCalendar,
  PlatformCalendarEntriesResponse,
  PlatformCalendarEntry,
  PlatformCalendarEvent,
  PlatformCalendarSourceStatus,
} from '../api/calendarApi';
import { SessionPermissionsProvider } from '../lib/sessionPermissions';
import { reply } from '../test/reply';
import { CalendarPage } from './CalendarPage';

afterEach(() => vi.unstubAllGlobals());

const ownerIdentity = {
  mode: 'Network',
  actor: 'owner',
  scopes: ['read', 'run', 'approve', 'admin'],
  permissions: [
    'calendar.read',
    'calendar.write',
    'operations.read',
    'operations.rules.read',
  ],
  principalType: 'human',
  userId: 'u_owner',
  activeOrganizationId: 'org_1',
};

const viewerIdentity = {
  mode: 'Network',
  actor: 'viewer',
  scopes: ['read'],
  permissions: ['calendar.read', 'operations.read', 'operations.rules.read'],
  principalType: 'human',
  userId: 'u_viewer',
  activeOrganizationId: 'org_1',
};

const defaultCalendars: PlatformCalendar[] = [
  {
    calendarId: 'cal_work',
    organizationId: 'org_1',
    scope: 'personal',
    ownerUserId: 'u_owner',
    projectId: null,
    name: 'Work',
    description: null,
    timeZone: 'UTC',
    status: 'active',
    version: 1,
    createdAt: '2027-03-01T00:00:00.000Z',
    updatedAt: '2027-03-01T00:00:00.000Z',
  },
  {
    calendarId: 'cal_team',
    organizationId: 'org_1',
    scope: 'organization',
    ownerUserId: null,
    projectId: null,
    name: 'Team',
    description: null,
    timeZone: 'UTC',
    status: 'active',
    version: 1,
    createdAt: '2027-03-01T00:00:00.000Z',
    updatedAt: '2027-03-01T00:00:00.000Z',
  },
];

function seriesEntry(
  overrides: Partial<PlatformCalendarEntry> = {},
): PlatformCalendarEntry {
  return {
    entryId: 'native_series_20270309',
    entryType: 'native_event',
    source: {
      sourceType: 'native_event',
      sourceId: 'evt_series',
      calendarId: 'cal_work',
    },
    title: 'Standup',
    startAt: '2027-03-09T15:00:00.000Z',
    endAt: '2027-03-09T15:30:00.000Z',
    pointInTime: false,
    allDay: false,
    timeZone: 'UTC',
    status: 'confirmed',
    category: 'event',
    visibility: 'default',
    deepLink: '/calendar?event=evt_series',
    editableInCalendar: true,
    allowedActions: ['open', 'edit_in_calendar'],
    ...overrides,
  };
}

function busyEntry(): PlatformCalendarEntry {
  return {
    entryId: 'native_busy_20270310',
    entryType: 'native_event',
    source: {
      sourceType: 'native_event',
      sourceId: 'evt_busy',
      calendarId: 'cal_team',
    },
    title: 'Busy',
    startAt: '2027-03-10T15:00:00.000Z',
    endAt: '2027-03-10T16:00:00.000Z',
    pointInTime: false,
    allDay: false,
    timeZone: 'UTC',
    status: 'confirmed',
    category: 'event',
    visibility: 'busy',
    editableInCalendar: false,
    allowedActions: [],
  };
}

function commitmentEntry(
  overrides: Partial<PlatformCalendarEntry> = {},
): PlatformCalendarEntry {
  return {
    entryId: 'commitment_commit_1',
    entryType: 'commitment',
    source: {
      sourceType: 'commitment',
      sourceId: 'commit_1',
      operationId: 'op_1',
    },
    title: 'Deliver report',
    startAt: '2027-03-11T15:00:00.000Z',
    endAt: '2027-03-11T15:30:00.000Z',
    pointInTime: false,
    allDay: false,
    timeZone: 'UTC',
    status: 'open',
    category: 'commitment',
    visibility: 'default',
    deepLink: '/operations/op_1?commitment=commit_1',
    editableInCalendar: false,
    allowedActions: [
      'open',
      'edit_in_owner',
      'fulfill_commitment',
      'cancel_commitment',
      'assign_work_item',
      'decide',
      'toggle_trigger',
    ],
    sourceVersion: 1,
    ...overrides,
  };
}

function workItemEntry(
  overrides: Partial<PlatformCalendarEntry> = {},
): PlatformCalendarEntry {
  return {
    entryId: 'work_item_work_1',
    entryType: 'work_item',
    source: {
      sourceType: 'work_item',
      sourceId: 'work_1',
      projectId: 'proj_1',
    },
    title: 'Update budget',
    startAt: '2027-03-12T15:00:00.000Z',
    endAt: '2027-03-12T16:00:00.000Z',
    pointInTime: false,
    allDay: false,
    timeZone: 'UTC',
    status: 'open',
    category: 'work_item',
    visibility: 'default',
    deepLink: '/operations/work-items/work_1',
    editableInCalendar: false,
    allowedActions: ['open', 'complete_work_item'],
    sourceVersion: 2,
    ...overrides,
  };
}

function defaultEntries(): PlatformCalendarEntry[] {
  return [seriesEntry(), busyEntry(), commitmentEntry()];
}

function sourceStatuses(
  entries: PlatformCalendarEntry[],
): PlatformCalendarSourceStatus[] {
  return [
    'native_event',
    'commitment',
    'work_item',
    'decision',
    'reservation',
    'automation_trigger',
  ].map((source) => ({
    source,
    status: 'ok' as const,
    count: entries.filter((entry) => entry.entryType === source).length,
  }));
}

function entriesResponse(
  entries: PlatformCalendarEntry[],
  overrides: Partial<PlatformCalendarEntriesResponse> = {},
): PlatformCalendarEntriesResponse {
  return {
    asOf: '2027-03-09T12:00:00.000Z',
    generatedAt: '2027-03-09T12:00:00.000Z',
    displayTimeZone: 'America/New_York',
    range: {
      from: '2027-03-08T05:00:00.000Z',
      to: '2027-03-15T04:00:00.000Z',
    },
    entries,
    nextCursor: null,
    truncated: false,
    sourceStatus: sourceStatuses(entries),
    ...overrides,
  };
}

function seriesEvent(
  overrides: Partial<PlatformCalendarEvent> = {},
): PlatformCalendarEvent {
  return {
    eventId: 'evt_series',
    calendarId: 'cal_work',
    organizationId: 'org_1',
    organizerUserId: 'u_owner',
    title: 'Standup',
    description: 'Daily',
    location: 'Room A',
    meetingUrl: 'https://example.test/meet',
    visibility: 'default',
    status: 'confirmed',
    allDay: false,
    startAt: '2027-03-09T15:00:00.000Z',
    endAt: '2027-03-09T15:30:00.000Z',
    timeZone: 'UTC',
    recurrence: {
      frequency: 'WEEKLY',
      interval: 1,
      byDay: ['TU'],
      count: 5,
      until: null,
    },
    exceptions: [],
    participants: [],
    reminders: [{ minutesBefore: 10, method: 'display' }],
    sequence: 0,
    version: 2,
    createdAt: '2027-03-01T00:00:00.000Z',
    updatedAt: '2027-03-01T00:00:00.000Z',
    cancelledAt: null,
    ...overrides,
  };
}

type Captured = {
  url: string;
  method: string;
  headers: Record<string, string>;
  body: unknown;
};

type Handler = (request: Captured) => Response | null | undefined;

function installFetch(handler: Handler): Captured[] {
  const requests: Captured[] = [];
  vi.stubGlobal(
    'fetch',
    vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
      const headers = (init?.headers ?? {}) as Record<string, string>;
      const captured: Captured = {
        url: String(input),
        method: (init?.method ?? 'GET').toUpperCase(),
        headers,
        body:
          init?.body && typeof init.body === 'string'
            ? (() => {
                try {
                  return JSON.parse(init.body);
                } catch {
                  return init.body;
                }
              })()
            : undefined,
      };
      requests.push(captured);
      const response = await handler(captured);
      if (response) {
        return response;
      }
      throw new Error(`Unexpected request: ${captured.method} ${captured.url}`);
    }),
  );
  return requests;
}

function standardHandler(options: {
  entries?: PlatformCalendarEntry[];
  response?: Partial<PlatformCalendarEntriesResponse>;
  calendars?: PlatformCalendar[];
  extra?: Handler;
} = {}): Handler {
  const entries = options.entries ?? defaultEntries();
  const calendars = options.calendars ?? defaultCalendars;
  return (request) => {
    if (request.method === 'GET' && request.url === '/api/calendar/calendars') {
      return reply({ calendars });
    }
    if (
      request.method === 'GET' &&
      request.url.startsWith('/api/calendar/entries')
    ) {
      return reply(entriesResponse(entries, options.response));
    }
    return options.extra?.(request) ?? null;
  };
}

function CalendarRoute() {
  const location = useLocation();
  return (
    <>
      <CalendarPage />
      <output data-testid="location">{location.search}</output>
    </>
  );
}

function renderCalendar(
  initialEntry = '/calendar?view=week&date=2027-03-09',
  identity: typeof ownerIdentity = ownerIdentity,
) {
  const router = createMemoryRouter(
    [
      { path: '/calendar', element: <CalendarRoute /> },
      { path: '/settings', element: <h1>Settings</h1> },
    ],
    { initialEntries: [initialEntry] },
  );
  const rendered = render(
    <SessionPermissionsProvider identity={identity}>
      <RouterProvider router={router} />
    </SessionPermissionsProvider>,
  );
  return { router, ...rendered };
}

const searchOf = (router: ReturnType<typeof renderCalendar>['router']) =>
  new URLSearchParams(router.state.location.search);

const entryRequests = (requests: Captured[]) =>
  requests.filter(
    (request) =>
      request.method === 'GET' &&
      request.url.startsWith('/api/calendar/entries'),
  );

describe('CalendarPage views, URL state and filters', () => {
  it('renders day, week, month and agenda views and keeps state across reload and Back', async () => {
    const user = userEvent.setup();
    const requests = installFetch(standardHandler());
    const { router, unmount } = renderCalendar();

    await screen.findByRole('heading', {
      name: /Week of Monday, March 8, 2027/,
    });
    expect(await screen.findByText('America/New_York')).toBeInTheDocument();
    const beforeRefresh = entryRequests(requests).length;
    const beforeRefreshCalendars = requests.filter(
      (request) =>
        request.method === 'GET' &&
        request.url === '/api/calendar/calendars',
    ).length;
    await user.click(screen.getByRole('button', { name: 'Refresh' }));
    await waitFor(() =>
      expect(entryRequests(requests).length).toBeGreaterThan(beforeRefresh),
    );
    await waitFor(() =>
      expect(
        requests.filter(
          (request) =>
            request.method === 'GET' &&
            request.url === '/api/calendar/calendars',
        ).length,
      ).toBeGreaterThan(beforeRefreshCalendars),
    );
    expect(
      await screen.findByRole('button', {
        name: /Standup, Native event, Confirmed/,
      }),
    ).toBeInTheDocument();
    expect(
      screen.getByRole('button', {
        name: /Busy, Native event, Confirmed.*private busy block/,
      }),
    ).toBeInTheDocument();

    await user.click(screen.getByRole('button', { name: 'Day' }));
    expect(
      await screen.findByRole('heading', { name: 'Tuesday, March 9, 2027' }),
    ).toBeInTheDocument();
    expect(screen.queryByText('Deliver report')).not.toBeInTheDocument();
    expect(searchOf(router).get('view')).toBe('day');

    await user.click(screen.getByRole('button', { name: 'Month' }));
    expect(
      await screen.findByRole('heading', { name: 'March 2027' }),
    ).toBeInTheDocument();
    expect(
      screen.getByRole('grid', { name: 'Month calendar for March 2027' }),
    ).toBeInTheDocument();
    expect(
      screen.getAllByRole('button', { name: /Deliver report, Commitment/ })
        .length,
    ).toBeGreaterThan(0);

    await user.click(screen.getByRole('button', { name: 'Agenda' }));
    expect(
      await screen.findByRole('heading', { level: 2, name: 'Agenda' }),
    ).toBeInTheDocument();
    expect(searchOf(router).get('view')).toBe('agenda');
    expect(searchOf(router).get('date')).toBe('2027-03-09');

    await user.click(
      screen.getByRole('button', { name: /Standup, Native event/ }),
    );
    expect(
      await screen.findByRole('heading', { name: 'Standup' }),
    ).toBeInTheDocument();
    expect(searchOf(router).get('entry')).toBe('native_series_20270309');
    const selectedSearch = router.state.location.search;

    await act(async () => {
      await router.navigate(-1);
    });
    await waitFor(() =>
      expect(
        screen.queryByRole('heading', { name: 'Standup' }),
      ).not.toBeInTheDocument(),
    );
    expect(searchOf(router).get('entry')).toBeNull();

    unmount();
    renderCalendar(`/calendar${selectedSearch}`);
    expect(
      await screen.findByRole('heading', { name: 'Standup' }),
    ).toBeInTheDocument();
    expect(
      screen.getByRole('button', { name: 'Agenda' }),
    ).toHaveAttribute('aria-pressed', 'true');
  });

  it('filters overlays and calendars, warns about partial results and redacts private Busy entries', async () => {
    const user = userEvent.setup();
    const requests = installFetch(
      standardHandler({
        response: {
          sourceStatus: [
            { source: 'native_event', status: 'ok', count: 2 },
            { source: 'commitment', status: 'ok', count: 1 },
            { source: 'work_item', status: 'ok', count: 0 },
            { source: 'decision', status: 'ok', count: 0 },
            { source: 'reservation', status: 'forbidden', count: 0 },
            { source: 'automation_trigger', status: 'ok', count: 0 },
          ],
        },
      }),
    );
    const { router } = renderCalendar();

    await screen.findByRole('heading', {
      name: /Week of Monday, March 8, 2027/,
    });
    expect(
      await screen.findByText(
        'Some calendar sources are incomplete. Reservation: No access.',
      ),
    ).toBeInTheDocument();

    const busyButton = await screen.findByRole('button', {
      name: /Busy, Native event, Confirmed/,
    });
    expect(within(busyButton).getByText('Private')).toBeInTheDocument();
    await user.click(busyButton);
    const panel = await screen.findByRole('complementary', {
      name: 'Entry details',
    });
    expect(
      within(panel).getByRole('heading', { name: 'Busy' }),
    ).toBeInTheDocument();
    expect(
      within(panel).getByText(
        'Private event. Only a Busy block is visible to other readers.',
      ),
    ).toBeInTheDocument();
    expect(
      within(panel).queryByRole('button', { name: 'Edit event' }),
    ).toBeNull();
    expect(
      within(panel).queryByRole('button', { name: 'Cancel event' }),
    ).toBeNull();
    await user.click(
      within(panel).getByRole('button', { name: 'Close entry details' }),
    );

    const commitmentButton = screen.getByRole('button', {
      name: /Deliver report, Commitment, Open.*operations record/,
    });
    expect(within(commitmentButton).getByText('Commitment')).toBeInTheDocument();
    expect(within(commitmentButton).getByText('Open')).toBeInTheDocument();
    expect(
      screen.getByText('Reservation: No access (0)'),
    ).toBeInTheDocument();

    await user.click(screen.getByRole('checkbox', { name: 'Commitments' }));
    await waitFor(() => {
      const sources = searchOf(router).get('sources') ?? '';
      expect(sources).not.toContain('commitment');
    });
    await waitFor(() => {
      const last = entryRequests(requests).at(-1);
      expect(last).toBeDefined();
      const sources = new URL(last!.url, 'http://example.test').searchParams.get(
        'sources',
      );
      expect(sources).not.toContain('commitment');
      expect(sources).toContain('work_item');
      expect(sources).toContain('native_event');
    });

    await user.click(screen.getByRole('checkbox', { name: 'Work' }));
    await waitFor(() => {
      expect(searchOf(router).get('calendars')).toBe('cal_team');
      const last = entryRequests(requests).at(-1);
      expect(last && new URL(last.url, 'http://example.test').searchParams.get('calendarIds')).toBe(
        'cal_team',
      );
    });

    await user.click(screen.getByRole('checkbox', { name: 'Team' }));
    await waitFor(() => {
      expect(searchOf(router).get('calendars')).toBe('none');
      const last = entryRequests(requests).at(-1);
      const params = new URL(
        last!.url,
        'http://example.test',
      ).searchParams;
      expect(params.get('sources')).not.toContain('native_event');
      expect(params.get('calendarIds')).toBeNull();
    });
  });

  it('pages agenda entries with the next cursor', async () => {
    const user = userEvent.setup();
    const extraEntry = workItemEntry({
      entryId: 'work_item_later',
      title: 'Later task',
    });
    let entriesCalls = 0;
    const requests = installFetch((request) => {
      if (request.method === 'GET' && request.url === '/api/calendar/calendars') {
        return reply({ calendars: defaultCalendars });
      }
      if (
        request.method === 'GET' &&
        request.url.startsWith('/api/calendar/entries')
      ) {
        entriesCalls += 1;
        const params = new URL(
          request.url,
          'http://example.test',
        ).searchParams;
        if (params.get('cursor') === 'cursor_1') {
          return reply(entriesResponse([extraEntry], { nextCursor: null }));
        }
        return reply(
          entriesResponse([seriesEntry()], { nextCursor: 'cursor_1' }),
        );
      }
      return null;
    });
    renderCalendar('/calendar?view=agenda&date=2027-03-09');

    await screen.findByRole('heading', { level: 2, name: 'Agenda' });
    await screen.findByRole('button', { name: /Standup, Native event/ });
    await user.click(
      await screen.findByRole('button', { name: 'Load more entries' }),
    );
    expect(
      await screen.findByRole('button', { name: /Later task, Work item/ }),
    ).toBeInTheDocument();
    expect(
      requests.some(
        (request) =>
          request.method === 'GET' &&
          request.url.startsWith('/api/calendar/entries') &&
          new URL(request.url, 'http://example.test').searchParams.get(
            'cursor',
          ) === 'cursor_1',
      ),
    ).toBe(true);
    expect(entriesCalls).toBeGreaterThanOrEqual(1);
    expect(
      screen.queryByRole('button', { name: 'Load more entries' }),
    ).toBeNull();
  });

  it('opens an event deep link that is outside the current range', async () => {
    const user = userEvent.setup();
    const outside = seriesEvent({
      eventId: 'evt_outside',
      title: 'Outside event',
    });
    installFetch(
      standardHandler({
        extra: (request) =>
          request.method === 'GET' &&
          request.url === '/api/calendar/events/evt_outside'
            ? reply(outside, 200, { ETag: '"evt_outside-1"' })
            : null,
      }),
    );
    const { router } = renderCalendar(
      '/calendar?view=week&date=2027-03-09&event=evt_outside',
    );

    const panel = await screen.findByRole('complementary', {
      name: 'Entry details',
    });
    expect(
      await within(panel).findByRole('heading', { name: 'Outside event' }),
    ).toBeInTheDocument();
    expect(
      within(panel).queryByRole('button', { name: 'Edit event' }),
    ).toBeNull();
    await user.click(
      within(panel).getByRole('button', { name: 'Close entry details' }),
    );
    expect(searchOf(router).get('event')).toBeNull();
    expect(searchOf(router).get('entry')).toBeNull();
  });

  it('supports keyboard navigation in the month grid and Escape to the agenda', async () => {
    const user = userEvent.setup();
    const requests = installFetch(standardHandler());
    const { router } = renderCalendar('/calendar?view=month&date=2027-03-09');

    await screen.findByRole('heading', { name: 'March 2027' });
    const march8 = screen.getByRole('button', {
      name: /Monday, March 8, 2027, 0 entries/,
    });
    const march9 = screen.getByRole('button', {
      name: /Tuesday, March 9, 2027, 1 entry, selected date/,
    });
    const march16 = screen.getByRole('button', {
      name: /Tuesday, March 16, 2027, 0 entries/,
    });
    march8.focus();
    await user.keyboard('{ArrowRight}');
    expect(march9).toHaveFocus();
    await user.keyboard('{ArrowDown}');
    expect(march16).toHaveFocus();
    await user.keyboard('{Escape}');
    const agendaHeading = await screen.findByRole('heading', {
      level: 2,
      name: 'Agenda',
    });
    await waitFor(() => expect(agendaHeading).toHaveFocus());
    expect(searchOf(router).get('view')).toBe('agenda');

    const beforeRefresh = entryRequests(requests).length;
    const refreshButton = screen.getByRole('button', { name: 'Refresh' });
    await waitFor(() => expect(refreshButton).toBeEnabled());
    await user.click(refreshButton);
    await waitFor(() =>
      expect(entryRequests(requests).length).toBeGreaterThan(beforeRefresh),
    );
    expect(agendaHeading).not.toHaveFocus();
  });

  it('defaults to agenda on narrow widths and toggles the filter sheet', async () => {
    const user = userEvent.setup();
    vi.stubGlobal(
      'matchMedia',
      vi.fn(() => ({
        matches: true,
        media: '(max-width: 800px)',
        addEventListener: vi.fn(),
        removeEventListener: vi.fn(),
      })),
    );
    installFetch(standardHandler());
    renderCalendar('/calendar?date=2027-03-09');

    expect(
      await screen.findByRole('heading', { level: 2, name: 'Agenda' }),
    ).toBeInTheDocument();
    expect(
      screen.getByRole('button', { name: 'Agenda' }),
    ).toHaveAttribute('aria-pressed', 'true');
    const filtersToggle = screen.getByRole('button', { name: 'Filters' });
    expect(filtersToggle).toHaveAttribute('aria-expanded', 'false');
    await user.click(filtersToggle);
    expect(filtersToggle).toHaveAttribute('aria-expanded', 'true');
    expect(
      screen.getByRole('complementary', { name: 'Calendar filters' }),
    ).toHaveAttribute('data-open', 'true');
  });

  it('hides operational overlays the session cannot read', async () => {
    installFetch(standardHandler({ entries: [] }));
    renderCalendar('/calendar?view=week&date=2027-03-09', {
      ...ownerIdentity,
      actor: 'calendar-only',
      scopes: ['read'],
      permissions: ['calendar.read'],
    });

    await screen.findByRole('heading', {
      name: /Week of Monday, March 8, 2027/,
    });
    expect(screen.queryByRole('checkbox', { name: 'Commitments' })).toBeNull();
    expect(screen.getByRole('checkbox', { name: 'Work' })).toBeInTheDocument();
  });
});

describe('CalendarPage native event flows', () => {
  it('creates an event, edits one occurrence or the series, and cancels with confirmation', async () => {
    const user = userEvent.setup();
    const eventData = seriesEvent();
    const requests = installFetch(
      standardHandler({
        entries: [seriesEntry()],
        extra: (request) => {
          if (
            request.method === 'GET' &&
            request.url === '/api/calendar/events/evt_series'
          ) {
            return reply(eventData, 200, { ETag: '"evt_series-2"' });
          }
          if (
            request.method === 'POST' &&
            request.url === '/api/calendar/events'
          ) {
            return reply(
              { ...eventData, eventId: 'evt_new' },
              201,
              { ETag: '"evt_new-1"' },
            );
          }
          if (
            request.method === 'PATCH' &&
            request.url ===
              '/api/calendar/events/evt_series/occurrences/20270309T150000'
          ) {
            return reply(
              { ...eventData, version: 3 },
              200,
              { ETag: '"evt_series-3"' },
            );
          }
          if (
            request.method === 'PATCH' &&
            request.url === '/api/calendar/events/evt_series'
          ) {
            return reply(
              { ...eventData, title: 'Daily standup', version: 4 },
              200,
              { ETag: '"evt_series-4"' },
            );
          }
          if (
            request.method === 'POST' &&
            request.url === '/api/calendar/events/evt_series/cancel'
          ) {
            return reply({ ...eventData, status: 'cancelled', version: 5 });
          }
          return null;
        },
      }),
    );
    renderCalendar();

    await screen.findByRole('heading', {
      name: /Week of Monday, March 8, 2027/,
    });
    await screen.findByRole('button', {
      name: /Standup, Native event, Confirmed/,
    });

    await user.click(screen.getByRole('button', { name: 'New event' }));
    const createDialog = await screen.findByRole('dialog', {
      name: 'New event',
    });
    const createScope = within(createDialog);
    await user.type(createScope.getByLabelText('Title'), 'Planning session');
    await user.type(createScope.getByLabelText('Description'), 'Quarter plan');
    await user.type(createScope.getByLabelText('Location'), 'Room 2');
    await user.type(
      createScope.getByLabelText('Meeting URL'),
      'https://example.test/plan',
    );
    await user.selectOptions(createScope.getByLabelText('Visibility'), 'private');
    fireEvent.change(createScope.getByLabelText('Start'), {
      target: { value: '2027-03-12T10:00' },
    });
    fireEvent.change(createScope.getByLabelText('End'), {
      target: { value: '2027-03-12T11:00' },
    });
    await user.click(createScope.getByRole('button', { name: 'Add reminder' }));
    fireEvent.change(
      createScope.getByLabelText('Minutes before start (reminder 1)'),
      { target: { value: '15' } },
    );
    await user.selectOptions(createScope.getByLabelText('Repeat'), 'WEEKLY');
    await user.selectOptions(
      createScope.getByLabelText('End repeat'),
      'count',
    );
    fireEvent.change(createScope.getByLabelText('Occurrences'), {
      target: { value: '4' },
    });
    await user.click(
      createScope.getByRole('button', { name: 'Create event' }),
    );

    await waitFor(() => {
      expect(
        requests.some(
          (request) =>
            request.method === 'POST' &&
            request.url === '/api/calendar/events',
        ),
      ).toBe(true);
    });
    const created = requests.find(
      (request) =>
        request.method === 'POST' && request.url === '/api/calendar/events',
    )!;
    expect(created.headers['Idempotency-Key']).toMatch(/^calendar-event-/);
    expect(created.body).toEqual({
      calendarId: 'cal_work',
      title: 'Planning session',
      description: 'Quarter plan',
      location: 'Room 2',
      meetingUrl: 'https://example.test/plan',
      visibility: 'private',
      status: 'confirmed',
      timeZone: 'UTC',
      allDay: false,
      startAt: '2027-03-12T10:00:00.000Z',
      endAt: '2027-03-12T11:00:00.000Z',
      reminders: [{ minutesBefore: 15, method: 'display' }],
      recurrence: {
        frequency: 'WEEKLY',
        interval: 1,
        byDay: ['FR'],
        count: 4,
      },
    });
    await waitFor(() =>
      expect(
        screen.queryByRole('dialog', { name: 'New event' }),
      ).not.toBeInTheDocument(),
    );
    expect(await screen.findByText('Event created.')).toBeInTheDocument();
    expect(
      requests.filter(
        (request) =>
          request.method === 'GET' &&
          request.url === '/api/calendar/calendars',
      ).length,
    ).toBeGreaterThan(1);
    expect(entryRequests(requests).length).toBeGreaterThan(1);

    // Edit this occurrence only.
    await user.click(
      screen.getByRole('button', { name: /Standup, Native event/ }),
    );
    const panel = await screen.findByRole('complementary', {
      name: 'Entry details',
    });
    await user.click(
      within(panel).getByRole('button', { name: 'Edit event' }),
    );
    const occurrenceDialog = await screen.findByRole('dialog', {
      name: 'Edit occurrence',
    });
    expect(
      within(occurrenceDialog).getByRole('radio', {
        name: 'This occurrence only',
      }),
    ).toBeChecked();
    expect(
      within(occurrenceDialog).getByRole('radio', {
        name: 'All occurrences in this series',
      }),
    ).toBeInTheDocument();
    const occurrenceTitle = within(occurrenceDialog).getByLabelText('Title');
    await user.clear(occurrenceTitle);
    await user.type(occurrenceTitle, 'Standup moved');
    await user.click(
      within(occurrenceDialog).getByRole('button', { name: 'Save occurrence' }),
    );
    await waitFor(() => {
      expect(
        requests.some(
          (request) =>
            request.method === 'PATCH' &&
            request.url ===
              '/api/calendar/events/evt_series/occurrences/20270309T150000',
        ),
      ).toBe(true);
    });
    const occurrencePatch = requests.find(
      (request) =>
        request.method === 'PATCH' &&
        request.url ===
          '/api/calendar/events/evt_series/occurrences/20270309T150000',
    )!;
    expect(occurrencePatch.headers['If-Match']).toBe('"evt_series-2"');
    expect(occurrencePatch.headers['Idempotency-Key']).toMatch(
      /^calendar-occurrence-update-/,
    );
    expect(occurrencePatch.body).toEqual({
      title: 'Standup moved',
      description: 'Daily',
      location: 'Room A',
      meetingUrl: 'https://example.test/meet',
      allDay: false,
      startAt: '2027-03-09T15:00:00.000Z',
      endAt: '2027-03-09T15:30:00.000Z',
      reminders: [{ minutesBefore: 10, method: 'display' }],
    });
    expect(await screen.findByText('Occurrence updated.')).toBeInTheDocument();

    // Edit the whole series.
    await waitFor(() =>
      expect(
        screen.queryByRole('dialog', { name: 'Edit occurrence' }),
      ).not.toBeInTheDocument(),
    );
    await user.click(
      screen.getByRole('button', { name: /Standup, Native event/ }),
    );
    await user.click(
      within(
        await screen.findByRole('complementary', { name: 'Entry details' }),
      ).getByRole('button', { name: 'Edit event' }),
    );
    const seriesDialog = await screen.findByRole('dialog', {
      name: 'Edit occurrence',
    });
    await user.click(
      within(seriesDialog).getByRole('radio', {
        name: 'All occurrences in this series',
      }),
    );
    const editSeriesDialog = await screen.findByRole('dialog', {
      name: 'Edit event',
    });
    const seriesTitle = within(editSeriesDialog).getByLabelText('Title');
    expect(seriesTitle).toHaveValue('Standup');
    await user.clear(seriesTitle);
    await user.type(seriesTitle, 'Daily standup');
    await user.click(
      within(editSeriesDialog).getByRole('button', { name: 'Save event' }),
    );
    await waitFor(() => {
      expect(
        requests.some(
          (request) =>
            request.method === 'PATCH' &&
            request.url === '/api/calendar/events/evt_series',
        ),
      ).toBe(true);
    });
    const seriesPatch = requests.find(
      (request) =>
        request.method === 'PATCH' &&
        request.url === '/api/calendar/events/evt_series',
    )!;
    expect(seriesPatch.headers['If-Match']).toBe('"evt_series-2"');
    expect(seriesPatch.headers['Idempotency-Key']).toMatch(
      /^calendar-event-update-/,
    );
    expect(seriesPatch.body).toEqual({
      title: 'Daily standup',
      description: 'Daily',
      location: 'Room A',
      meetingUrl: 'https://example.test/meet',
      visibility: 'default',
      status: 'confirmed',
      timeZone: 'UTC',
      recurrence: {
        frequency: 'WEEKLY',
        interval: 1,
        byDay: ['TU'],
        count: 5,
      },
      reminders: [{ minutesBefore: 10, method: 'display' }],
      allDay: false,
      startAt: '2027-03-09T15:00:00.000Z',
      endAt: '2027-03-09T15:30:00.000Z',
    });
    expect(await screen.findByText('Event updated.')).toBeInTheDocument();

    // Cancel the series from the edit dialog after confirmation.
    await waitFor(() =>
      expect(
        screen.queryByRole('dialog', { name: 'Edit event' }),
      ).not.toBeInTheDocument(),
    );
    await user.click(
      screen.getByRole('button', { name: /Standup, Native event/ }),
    );
    await user.click(
      within(
        await screen.findByRole('complementary', { name: 'Entry details' }),
      ).getByRole('button', { name: 'Edit event' }),
    );
    const cancelDialog = await screen.findByRole('dialog', {
      name: 'Edit occurrence',
    });
    await user.click(
      within(cancelDialog).getByRole('radio', {
        name: 'All occurrences in this series',
      }),
    );
    const editableSeries = await screen.findByRole('dialog', {
      name: 'Edit event',
    });
    await user.click(
      within(editableSeries).getByRole('button', { name: 'Cancel series' }),
    );
    expect(
      within(editableSeries).getByRole('heading', {
        name: 'Cancel the whole series?',
      }),
    ).toBeInTheDocument();
    await user.click(
      within(editableSeries).getByRole('button', { name: 'Yes, cancel' }),
    );
    await waitFor(() => {
      expect(
        requests.some(
          (request) =>
            request.method === 'POST' &&
            request.url === '/api/calendar/events/evt_series/cancel',
        ),
      ).toBe(true);
    });
    const cancel = requests.find(
      (request) =>
        request.method === 'POST' &&
        request.url === '/api/calendar/events/evt_series/cancel',
    )!;
    expect(cancel.headers['Idempotency-Key']).toMatch(
      /^calendar-event-cancel-/,
    );
    expect(cancel.headers['If-Match']).toBe('"evt_series-2"');
    expect(await screen.findByText('Series cancelled.')).toBeInTheDocument();
  });

  it('cancels a native event from the detail panel after confirmation', async () => {
    const user = userEvent.setup();
    const singleEntry = seriesEntry({
      entryId: 'native_single',
      title: 'Dentist',
      startAt: '2027-03-09T18:00:00.000Z',
      endAt: '2027-03-09T19:00:00.000Z',
      source: {
        sourceType: 'native_event',
        sourceId: 'evt_single',
        calendarId: 'cal_work',
      },
      deepLink: '/calendar?event=evt_single',
    });
    const requests = installFetch(
      standardHandler({
        entries: [singleEntry],
        extra: (request) =>
          request.method === 'POST' &&
          request.url === '/api/calendar/events/evt_single/cancel'
            ? reply({ ...seriesEvent({ eventId: 'evt_single' }), status: 'cancelled' })
            : null,
      }),
    );
    renderCalendar();

    await screen.findByRole('heading', {
      name: /Week of Monday, March 8, 2027/,
    });
    await user.click(
      await screen.findByRole('button', { name: /Dentist, Native event/ }),
    );
    const panel = await screen.findByRole('complementary', {
      name: 'Entry details',
    });
    await user.click(
      within(panel).getByRole('button', { name: 'Cancel event' }),
    );
    const confirm = await screen.findByRole('dialog', {
      name: 'Cancel this event?',
    });
    await user.click(
      within(confirm).getByRole('button', { name: 'Cancel event' }),
    );
    await waitFor(() =>
      expect(
        requests.some(
          (request) =>
            request.method === 'POST' &&
            request.url === '/api/calendar/events/evt_single/cancel',
        ),
      ).toBe(true),
    );
    const cancel = requests.find(
      (request) =>
        request.method === 'POST' &&
        request.url === '/api/calendar/events/evt_single/cancel',
    )!;
    expect(cancel.headers['Idempotency-Key']).toMatch(
      /^calendar-event-cancel-/,
    );
    expect((await screen.findAllByText('Event cancelled.')).length).toBeGreaterThan(0);
  });
});

describe('CalendarPage permissions and operational actions', () => {
  it('hides write controls for a viewer and only executes server-allowed owner actions with safe errors', async () => {
    const user = userEvent.setup();
    const entries = [seriesEntry(), commitmentEntry(), workItemEntry()];
    const requests = installFetch(
      standardHandler({
        entries,
        extra: (request) => {
          if (
            request.method === 'POST' &&
            request.url ===
              '/api/operations/op_1/commitments/commit_1/fulfill'
          ) {
            return reply({ commitmentId: 'commit_1', state: 'fulfilled' });
          }
          if (
            request.method === 'POST' &&
            request.url === '/api/operations/work-items/work_1/complete'
          ) {
            return reply(
              { error: 'The work item changed. Refresh and try again.' },
              409,
              { 'X-Request-Id': 'req-123' },
            );
          }
          return null;
        },
      }),
    );
    const { router } = renderCalendar(
      '/calendar?view=week&date=2027-03-09',
      viewerIdentity,
    );

    await screen.findByRole('heading', {
      name: /Week of Monday, March 8, 2027/,
    });
    expect(
      screen.queryByRole('button', { name: 'New event' }),
    ).not.toBeInTheDocument();

    await user.click(
      await screen.findByRole('button', { name: /Standup, Native event/ }),
    );
    let panel = await screen.findByRole('complementary', {
      name: 'Entry details',
    });
    expect(
      within(panel).queryByRole('button', { name: 'Edit event' }),
    ).toBeNull();
    expect(
      within(panel).queryByRole('button', { name: 'Cancel event' }),
    ).toBeNull();
    await user.click(
      within(panel).getByRole('button', { name: 'Close entry details' }),
    );

    await user.click(
      screen.getByRole('button', {
        name: /Deliver report, Commitment, Open.*operations record/,
      }),
    );
    panel = await screen.findByRole('complementary', { name: 'Entry details' });
    expect(
      within(panel).getByRole('button', { name: 'Fulfill commitment' }),
    ).toBeInTheDocument();
    expect(
      within(panel).getByRole('button', { name: 'Cancel commitment' }),
    ).toBeInTheDocument();
    expect(
      within(panel).queryByRole('button', { name: 'Complete work item' }),
    ).toBeNull();
    expect(
      within(panel).getByRole('link', { name: 'Open in Operations' }),
    ).toHaveAttribute('href', '/operations/op_1?commitment=commit_1');
    expect(
      within(panel).getByRole('link', { name: 'Edit in Operations' }),
    ).toHaveAttribute('href', '/operations/op_1?commitment=commit_1');
    expect(
      within(panel).getByRole('link', { name: 'Toggle trigger in Operations' }),
    ).toHaveAttribute('href', '/operations/op_1?commitment=commit_1');

    const beforeFulfill = entryRequests(requests).length;
    await user.click(
      within(panel).getByRole('button', { name: 'Fulfill commitment' }),
    );
    expect(
      await within(panel).findByText('Commitment fulfilled.'),
    ).toBeInTheDocument();
    await waitFor(() =>
      expect(entryRequests(requests).length).toBeGreaterThan(beforeFulfill),
    );
    const fulfill = requests.find(
      (request) =>
        request.method === 'POST' &&
        request.url === '/api/operations/op_1/commitments/commit_1/fulfill',
    );
    expect(fulfill?.headers['Idempotency-Key']).toMatch(/^commitment-/);

    await user.click(
      within(panel).getByRole('button', { name: 'Close entry details' }),
    );
    await user.click(
      screen.getByRole('button', {
        name: /Update budget, Work item, Open.*operations record/,
      }),
    );
    panel = await screen.findByRole('complementary', { name: 'Entry details' });
    expect(
      within(panel).queryByRole('button', { name: 'Fulfill commitment' }),
    ).toBeNull();
    const beforeFailedAction = entryRequests(requests).length;
    await user.click(
      within(panel).getByRole('button', { name: 'Complete work item' }),
    );
    expect(
      await within(panel).findByText(
        'The work item changed. Refresh and try again.',
      ),
    ).toBeInTheDocument();
    expect(
      within(panel).getByText(/req-123/),
    ).toBeInTheDocument();
    await waitFor(() =>
      expect(entryRequests(requests).length).toBeGreaterThan(
        beforeFailedAction,
      ),
    );
    expect(searchOf(router).get('entry')).toBe('work_item_work_1');
  });
});
