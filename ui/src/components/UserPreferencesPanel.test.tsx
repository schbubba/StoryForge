import { afterEach, describe, expect, it, vi } from 'vitest';
import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { reply } from '../test/reply';
import { SessionPermissionsProvider } from '../lib/sessionPermissions';
import { UserPreferencesPanel } from './UserPreferencesPanel';

function preferencesSection() {
  const heading = screen.getByRole('heading', { name: 'Preferences' });
  return heading.closest('section') as HTMLElement;
}

afterEach(() => {
  vi.unstubAllGlobals();
  vi.restoreAllMocks();
});

describe('UserPreferencesPanel', () => {
  it('loads safe preferences and saves only safe keys', async () => {
    const bodies: unknown[] = [];
    const fetchMock = vi.fn(
      (input: RequestInfo | URL, init?: RequestInit) => {
        const url = String(input);
        if (url === '/api/user/preferences' && (!init || !init.method)) {
          return Promise.resolve(
            reply({
              version: 1,
              locale: 'en-US',
              timezone: 'UTC',
              theme: 'system',
              defaultProvider: 'openai',
              defaultModel: 'gpt-4.1',
              defaultReviewer: 'reviewer',
              apiKey: 'fixture-preference-secret',
            }),
          );
        }
        if (url === '/api/user/preferences' && init?.method === 'PATCH') {
          const body = JSON.parse(String(init.body));
          bodies.push(body);
          return Promise.resolve(
            reply({
              version: 1,
              ...body,
            }),
          );
        }
        return Promise.reject(new Error(`Unexpected request: ${url}`));
      },
    );
    vi.stubGlobal('fetch', fetchMock);

    render(
      <SessionPermissionsProvider identity={{ scopes: ['read', 'admin'] }}>
        <UserPreferencesPanel />
      </SessionPermissionsProvider>,
    );
    const section = await waitFor(preferencesSection);

    const locale = (await within(section).findByLabelText(
      'Locale',
    )) as HTMLInputElement;
    expect(locale.value).toBe('en-US');
    expect(
      (within(section).getByLabelText('Timezone') as HTMLInputElement).value,
    ).toBe('UTC');
    expect(
      (within(section).getByLabelText('Default provider') as HTMLInputElement)
        .value,
    ).toBe('openai');
    expect(document.body.textContent).not.toContain(
      'fixture-preference-secret',
    );

    await userEvent.clear(locale);
    await userEvent.type(locale, 'fr-FR');
    await userEvent.clear(within(section).getByLabelText('Timezone'));
    await userEvent.clear(within(section).getByLabelText('Theme'));
    await userEvent.type(within(section).getByLabelText('Theme'), 'dark');
    await userEvent.click(
      within(section).getByRole('button', { name: 'Save preferences' }),
    );

    await waitFor(() => expect(bodies).toHaveLength(1));
    expect(bodies[0]).toEqual({
      locale: 'fr-FR',
      timezone: null,
      theme: 'dark',
      defaultProvider: 'openai',
      defaultModel: 'gpt-4.1',
      defaultReviewer: 'reviewer',
    });
    expect(
      await within(section).findByText('Preferences saved.'),
    ).toBeInTheDocument();
  });

  it('shows read-only preferences without the admin scope', async () => {
    const fetchMock = vi.fn((input: RequestInfo | URL) => {
      const url = String(input);
      if (url === '/api/user/preferences') {
        return Promise.resolve(
          reply({
            version: 1,
            locale: 'en-US',
            timezone: null,
            theme: 'system',
          }),
        );
      }
      return Promise.reject(new Error(`Unexpected request: ${url}`));
    });
    vi.stubGlobal('fetch', fetchMock);

    render(
      <SessionPermissionsProvider identity={{ scopes: ['read'] }}>
        <UserPreferencesPanel />
      </SessionPermissionsProvider>,
    );
    const section = await waitFor(preferencesSection);

    expect(await within(section).findByText('en-US')).toBeInTheDocument();
    expect(within(section).getAllByText('Not set').length).toBeGreaterThan(0);
    expect(
      within(section).queryByRole('button', { name: 'Save preferences' }),
    ).not.toBeInTheDocument();
    expect(
      within(section).getByText(
        'Changing preferences needs the admin scope. This session has: read.',
      ),
    ).toBeInTheDocument();
  });

  it('shows a preference error with its request id', async () => {
    const fetchMock = vi.fn(
      (input: RequestInfo | URL, init?: RequestInit) => {
        const url = String(input);
        if (url === '/api/user/preferences' && (!init || !init.method)) {
          return Promise.resolve(reply({ version: 1, locale: 'en-US' }));
        }
        if (url === '/api/user/preferences' && init?.method === 'PATCH') {
          return Promise.resolve(
            reply(
              { error: 'Unknown preference key.' },
              400,
              { 'X-Request-Id': 'req_preferences' },
            ),
          );
        }
        return Promise.reject(new Error(`Unexpected request: ${url}`));
      },
    );
    vi.stubGlobal('fetch', fetchMock);

    render(
      <SessionPermissionsProvider identity={{ scopes: ['read', 'admin'] }}>
        <UserPreferencesPanel />
      </SessionPermissionsProvider>,
    );
    const section = await waitFor(preferencesSection);
    await within(section).findByLabelText('Locale');
    await userEvent.click(
      within(section).getByRole('button', { name: 'Save preferences' }),
    );

    const alert = await within(section).findByRole('alert');
    expect(alert).toHaveTextContent('Preferences not saved');
    expect(alert).toHaveTextContent('Unknown preference key.');
    expect(alert).toHaveTextContent('req_preferences');
  });
});
