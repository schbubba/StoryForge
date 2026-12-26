import { render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { reply } from '../../test/reply';
import { CalendarSharingPanel } from './CalendarSharingPanel';

afterEach(() => vi.unstubAllGlobals());

const calendar = {
  calendarId: 'cal-1',
  organizationId: 'org-1',
  scope: 'personal',
  name: 'Work',
  timeZone: 'UTC',
  status: 'active',
  version: 1,
  createdAt: '2026-12-01T00:00:00Z',
  updatedAt: '2026-12-01T00:00:00Z',
};

describe('CalendarSharingPanel', () => {
  it('previews a feed and shows the issued URL only in the create response', async () => {
    const user = userEvent.setup();
    const issuedFeed = {
      feedId: 'feed-1',
      calendarId: 'cal-1',
      organizationId: 'org-1',
      scope: 'personal',
      publisherUserId: 'user-1',
      fields: ['title'],
      status: 'active',
      tokenVersion: 1,
      createdAt: '2026-12-01T00:00:00Z',
      updatedAt: '2026-12-01T00:00:00Z',
      version: 1,
    };
    let feeds: Array<typeof issuedFeed> = [];
    const fetchMock = vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
      const path = String(input);
      const method = (init?.method ?? 'GET').toUpperCase();
      if (path === '/api/calendar/feeds' && method === 'GET') {
        return reply({ feeds });
      }
      if (path === '/api/calendar/feeds/feed-1' && method === 'DELETE') {
        feeds = feeds.map((feed) => ({ ...feed, status: 'revoked' }));
        return reply({
          feedId: 'feed-1',
          status: 'revoked',
          revokedAt: '2026-12-01T00:01:00Z',
          fields: ['title'],
          version: 2,
        });
      }
      if (path === '/api/calendar/connections') {
        return reply({ connections: [] });
      }
      if (path === '/api/calendar/sync/status') {
        return reply({ connections: [] });
      }
      if (path === '/api/calendar/sync/conflicts') {
        return reply({ conflicts: [] });
      }
      if (path === '/api/calendar/feeds/preview') {
        return reply({
          calendarId: 'cal-1',
          from: '2026-11-26T00:00:00Z',
          to: '2027-12-27T00:00:00Z',
          fields: ['title'],
          entries: [],
          excludedPrivateCount: 2,
          entryCount: 0,
          truncated: false,
          warnings: [],
        });
      }
      if (path === '/api/calendar/feeds' && method === 'POST') {
        feeds = [issuedFeed];
        return reply(
          {
            ...issuedFeed,
            feedUrl: '/calendar/feeds/selector.secret.ics',
          },
          201,
        );
      }
      return reply({ error: 'not found' }, 404);
    });
    vi.stubGlobal('fetch', fetchMock);

    render(<CalendarSharingPanel calendars={[calendar]} onClose={() => {}} />);

    await user.click(await screen.findByRole('button', { name: 'Preview feed' }));
    expect(await screen.findByText(/2 private event\(s\) excluded/)).toBeInTheDocument();
    expect(screen.queryByText(/selector\.secret/)).not.toBeInTheDocument();

    await user.click(screen.getByRole('button', { name: 'Create feed' }));
    await waitFor(() =>
      expect(screen.getByText(/selector\.secret\.ics/)).toBeInTheDocument(),
    );
    expect(
      screen.getByText('Store this URL now. It is shown once and cannot be recovered later.'),
    ).toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: 'Revoke feed' }));
    expect(
      await screen.findByText(/Feed revoked\. Cached copies already downloaded may still remain\./),
    ).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Revoke feed' })).not.toBeInTheDocument();
    expect(screen.queryByText(/selector\.secret\.ics/)).not.toBeInTheDocument();
  });
});
