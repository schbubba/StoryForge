import { afterEach, describe, expect, it, vi } from 'vitest';
import { render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { MemoryRouter } from 'react-router-dom';
import type { PlatformCalendarEntry } from '../../api/calendarApi';
import { reply } from '../../test/reply';
import { CalendarDetailPanel } from './CalendarDetailPanel';

afterEach(() => vi.unstubAllGlobals());

function entry(
  overrides: Partial<PlatformCalendarEntry>,
): PlatformCalendarEntry {
  return {
    entryId: 'entry_1',
    entryType: 'commitment',
    source: {
      sourceType: 'commitment',
      sourceId: 'source_1',
      operationId: 'op_1',
    },
    title: 'Operational entry',
    startAt: '2027-03-09T15:00:00.000Z',
    endAt: '2027-03-09T15:30:00.000Z',
    pointInTime: false,
    allDay: false,
    timeZone: 'UTC',
    status: 'open',
    category: 'operations',
    visibility: 'default',
    deepLink: '/operations/op_1',
    editableInCalendar: false,
    allowedActions: [],
    ...overrides,
  };
}

type Captured = {
  url: string;
  method: string;
  headers: Record<string, string>;
  body: unknown;
};

function stubPanelFetch(
  routes: (captured: Captured) => Response | null,
): Captured[] {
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
      const response = routes(captured);
      if (response) {
        return response;
      }
      throw new Error(`Unexpected request: ${captured.method} ${captured.url}`);
    }),
  );
  return requests;
}

function renderPanel(
  target: PlatformCalendarEntry | null,
  canWrite = true,
  onActionDone = vi.fn(),
  onRefresh?: () => void,
) {
  return render(
    <MemoryRouter>
      <CalendarDetailPanel
        entry={target}
        displayTimeZone="UTC"
        canWrite={canWrite}
        onClose={vi.fn()}
        onEdit={vi.fn()}
        onActionDone={onActionDone}
        onRefresh={onRefresh}
      />
    </MemoryRouter>,
  );
}

describe('CalendarDetailPanel owner actions', () => {
  it('executes commitment actions and exposes owner navigation links', async () => {
    const user = userEvent.setup();
    const requests = stubPanelFetch((request) =>
      request.method === 'POST' ? reply({ ok: true }) : null,
    );
    const onActionDone = vi.fn();
    const target = entry({
      source: {
        sourceType: 'commitment',
        sourceId: 'commit_1',
        operationId: 'op_1',
      },
      deepLink: '/operations/op_1?commitment=commit_1',
      allowedActions: [
        'open',
        'edit_in_owner',
        'fulfill_commitment',
        'cancel_commitment',
        'assign_work_item',
        'decide',
        'toggle_trigger',
      ],
    });
    renderPanel(target, false, onActionDone);

    expect(
      screen.getByRole('link', { name: 'Open in Operations' }),
    ).toHaveAttribute('href', '/operations/op_1?commitment=commit_1');
    expect(
      screen.getByRole('link', { name: 'Edit in Operations' }),
    ).toHaveAttribute('href', '/operations/op_1?commitment=commit_1');
    expect(
      screen.getByRole('link', { name: 'Assign work item in Operations' }),
    ).toBeInTheDocument();
    expect(
      screen.getByRole('link', { name: 'Record decision in Operations' }),
    ).toBeInTheDocument();
    expect(
      screen.getByRole('link', { name: 'Toggle trigger in Operations' }),
    ).toBeInTheDocument();

    await user.click(screen.getByRole('button', { name: 'Fulfill commitment' }));
    await waitFor(() =>
      expect(onActionDone).toHaveBeenCalledWith('Commitment fulfilled.'),
    );
    await user.click(screen.getByRole('button', { name: 'Cancel commitment' }));
    await waitFor(() =>
      expect(onActionDone).toHaveBeenCalledWith('Commitment cancelled.'),
    );
    const posts = requests.filter((request) => request.method === 'POST');
    expect(posts.map((request) => request.url)).toEqual([
      '/api/operations/op_1/commitments/commit_1/fulfill',
      '/api/operations/op_1/commitments/commit_1/cancel',
    ]);
    for (const post of posts) {
      expect(post.headers['Idempotency-Key']).toMatch(/^commitment-/);
    }
    expect(screen.queryByRole('button', { name: 'Complete work item' })).toBeNull();
  });

  it('executes work item complete and cancel actions with source version', async () => {
    const user = userEvent.setup();
    const requests = stubPanelFetch((request) =>
      request.method === 'POST' ? reply({ workItemId: 'work_1' }) : null,
    );
    const onActionDone = vi.fn();
    const target = entry({
      entryType: 'work_item',
      source: {
        sourceType: 'work_item',
        sourceId: 'work_1',
        projectId: 'proj_1',
      },
      sourceVersion: 4,
      deepLink: '/operations/work-items/work_1',
      allowedActions: ['open', 'complete_work_item', 'cancel_work_item'],
    });
    renderPanel(target, false, onActionDone);

    await user.click(screen.getByRole('button', { name: 'Complete work item' }));
    await waitFor(() =>
      expect(onActionDone).toHaveBeenCalledWith('Work item completed.'),
    );
    await user.click(screen.getByRole('button', { name: 'Cancel work item' }));
    await waitFor(() =>
      expect(onActionDone).toHaveBeenCalledWith('Work item cancelled.'),
    );
    const posts = requests.filter((request) => request.method === 'POST');
    expect(posts.map((request) => [request.url, request.body])).toEqual([
      ['/api/operations/work-items/work_1/complete', { expectedVersion: 4 }],
      ['/api/operations/work-items/work_1/cancel', { expectedVersion: 4 }],
    ]);
    expect(screen.getByRole('link', { name: 'Open in Operations' })).toHaveAttribute(
      'href',
      '/operations/work-items/work_1',
    );
  });

  it('executes reservation actions and keeps move in the owner', async () => {
    const user = userEvent.setup();
    const requests = stubPanelFetch((request) => {
      if (
        request.method === 'GET' &&
        request.url === '/api/operations/reservations/set_1'
      ) {
        return reply({ reservationSetId: 'set_1' }, 200, { ETag: '"set-1"' });
      }
      if (request.method === 'POST') {
        return reply({ reservationSetId: 'set_1' });
      }
      return null;
    });
    const onActionDone = vi.fn();
    const target = entry({
      entryType: 'reservation',
      source: {
        sourceType: 'reservation',
        sourceId: 'res_1',
        reservationSetId: 'set_1',
        resourceId: 'resource_1',
      },
      deepLink: '/operations/resources?reservationSetId=set_1',
      allowedActions: [
        'move_reservation',
        'confirm_reservation',
        'cancel_reservation',
        'fulfill_reservation',
        'mark_no_show',
      ],
    });
    renderPanel(target, false, onActionDone);

    expect(
      screen.getByRole('link', { name: 'Move reservation in Operations' }),
    ).toHaveAttribute('href', '/operations/resources?reservationSetId=set_1');

    await user.click(screen.getByRole('button', { name: 'Confirm reservation' }));
    await waitFor(() =>
      expect(onActionDone).toHaveBeenCalledWith('Reservation confirmed.'),
    );
    await user.click(screen.getByRole('button', { name: 'Cancel reservation' }));
    await waitFor(() =>
      expect(onActionDone).toHaveBeenCalledWith('Reservation cancelled.'),
    );
    await user.click(screen.getByRole('button', { name: 'Fulfill reservation' }));
    await waitFor(() =>
      expect(onActionDone).toHaveBeenCalledWith('Reservation fulfilled.'),
    );
    await user.click(screen.getByRole('button', { name: 'Mark no-show' }));
    await waitFor(() =>
      expect(onActionDone).toHaveBeenCalledWith(
        'Reservation marked as no-show.',
      ),
    );

    const posts = requests.filter((request) => request.method === 'POST');
    expect(posts.map((request) => request.url)).toEqual([
      '/api/operations/reservations/set_1/confirm',
      '/api/operations/reservations/set_1/cancel',
      '/api/operations/reservations/set_1/fulfill',
      '/api/operations/reservations/set_1/mark-no-show',
    ]);
    for (const post of posts) {
      expect(post.headers['Idempotency-Key']).toMatch(/^reservation-/);
      expect(post.headers['If-Match']).toBe('"set-1"');
    }
  });

  it('executes trigger retry and keeps toggle in the owner', async () => {
    const user = userEvent.setup();
    const requests = stubPanelFetch((request) => {
      if (
        request.method === 'GET' &&
        request.url === '/api/operations/triggers/trig_1'
      ) {
        return reply({ triggerId: 'trig_1' }, 200, { ETag: '"trig-1"' });
      }
      if (
        request.method === 'POST' &&
        request.url === '/api/operations/triggers/trig_1/retry'
      ) {
        return reply({ triggerId: 'trig_1' });
      }
      return null;
    });
    const onActionDone = vi.fn();
    const target = entry({
      entryType: 'automation_trigger',
      source: {
        sourceType: 'automation_trigger',
        sourceId: 'trig_1',
      },
      deepLink: '/operations/rules?trigger=trig_1',
      allowedActions: ['toggle_trigger', 'retry_trigger'],
    });
    renderPanel(target, false, onActionDone);

    expect(
      screen.getByRole('link', { name: 'Toggle trigger in Operations' }),
    ).toHaveAttribute('href', '/operations/rules?trigger=trig_1');
    await user.click(screen.getByRole('button', { name: 'Retry trigger' }));
    await waitFor(() =>
      expect(onActionDone).toHaveBeenCalledWith('Trigger retry requested.'),
    );
    const post = requests.find((request) => request.method === 'POST');
    expect(post?.url).toBe('/api/operations/triggers/trig_1/retry');
    expect(post?.headers['If-Match']).toBe('"trig-1"');
    expect(post?.body).toEqual({});
  });

  it('keeps a safe owner error visible if refresh removes the entry', async () => {
    const user = userEvent.setup();
    stubPanelFetch((request) =>
      request.method === 'POST'
        ? reply(
            { error: 'The work item changed. Refresh and try again.' },
            409,
            { 'X-Request-Id': 'req-panel-9' },
          )
        : null,
    );
    const onRefresh = vi.fn();
    const target = entry({
      entryType: 'work_item',
      source: {
        sourceType: 'work_item',
        sourceId: 'work_conflict',
        projectId: 'proj_1',
      },
      sourceVersion: 2,
      deepLink: '/operations/work-items/work_conflict',
      allowedActions: ['complete_work_item'],
    });
    const view = renderPanel(target, false, vi.fn(), onRefresh);
    await user.click(screen.getByRole('button', { name: 'Complete work item' }));
    expect(
      await screen.findByText('The work item changed. Refresh and try again.'),
    ).toBeInTheDocument();
    expect(onRefresh).toHaveBeenCalled();

    view.rerender(
      <MemoryRouter>
        <CalendarDetailPanel
          entry={null}
          displayTimeZone="UTC"
          canWrite={false}
          onClose={vi.fn()}
          onEdit={vi.fn()}
          onActionDone={vi.fn()}
          onRefresh={onRefresh}
        />
      </MemoryRouter>,
    );
    expect(
      screen.getByText('The work item changed. Refresh and try again.'),
    ).toBeInTheDocument();
    expect(screen.getByText(/req-panel-9/)).toBeInTheDocument();
  });
});
