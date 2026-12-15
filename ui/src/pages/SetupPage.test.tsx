import { afterEach, describe, expect, it, vi } from 'vitest';
import { render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { reply } from '../test/reply';
import { SetupPage } from './SetupPage';

afterEach(() => vi.unstubAllGlobals());

describe('SetupPage', () => {
  it('checks the required fields and the password length before sending', async () => {
    const fetchMock = vi.fn();
    vi.stubGlobal('fetch', fetchMock);

    render(<SetupPage />);
    await userEvent.click(screen.getByRole('button', { name: 'Create the owner' }));
    expect(screen.getByRole('alert')).toHaveTextContent(
      'Enter the setup token from the host output.',
    );

    await userEvent.type(screen.getByLabelText('Setup token'), 'setup-token');
    await userEvent.type(screen.getByLabelText('Password (12 or more characters)'), 'short');
    await userEvent.click(screen.getByRole('button', { name: 'Create the owner' }));
    expect(screen.getByRole('alert')).toHaveTextContent(
      'The password must be at least 12 characters.',
    );
    expect(fetchMock).not.toHaveBeenCalled();
  });

  it('shows a setup failure with its request id and keeps the values', async () => {
    vi.stubGlobal(
      'fetch',
      vi.fn().mockResolvedValue(
        reply({ error: 'The setup token is invalid or expired.' }, 400, {
          'X-Request-Id': 'req_setup',
        }),
      ),
    );

    render(<SetupPage />);
    await userEvent.type(screen.getByLabelText('Setup token'), 'bad-token');
    await userEvent.type(
      screen.getByLabelText('Password (12 or more characters)'),
      'correct horse battery',
    );
    await userEvent.click(screen.getByRole('button', { name: 'Create the owner' }));

    const alert = await screen.findByRole('alert');
    expect(alert).toHaveTextContent('The setup token is invalid or expired.');
    expect(alert).toHaveTextContent('req_setup');
    expect(screen.getByLabelText('Setup token')).toHaveValue('bad-token');
  });

  it('creates the owner and explains the next step without keeping the password', async () => {
    const fetchMock = vi
      .fn()
      .mockResolvedValue(reply({ actor: 'owner' }));
    vi.stubGlobal('fetch', fetchMock);

    render(<SetupPage />);
    await userEvent.type(screen.getByLabelText('Setup token'), ' setup-token ');
    await userEvent.type(
      screen.getByLabelText('Password (12 or more characters)'),
      'correct horse battery',
    );
    await userEvent.click(screen.getByRole('button', { name: 'Create the owner' }));

    expect(await screen.findByRole('status')).toHaveTextContent('--mode network');
    expect(fetchMock).toHaveBeenCalledWith(
      '/api/auth/setup',
      expect.objectContaining({
        method: 'POST',
        body: JSON.stringify({
          token: 'setup-token',
          name: 'owner',
          password: 'correct horse battery',
        }),
      }),
    );
    expect(screen.queryByDisplayValue('correct horse battery')).not.toBeInTheDocument();
  });

  it('gives an actionable message when setup cannot reach the host', async () => {
    vi.stubGlobal('fetch', vi.fn().mockRejectedValue(new TypeError('Failed to fetch')));

    render(<SetupPage />);
    await userEvent.type(screen.getByLabelText('Setup token'), 'setup-token');
    await userEvent.type(
      screen.getByLabelText('Password (12 or more characters)'),
      'correct horse battery',
    );
    await userEvent.click(screen.getByRole('button', { name: 'Create the owner' }));

    expect(await screen.findByRole('alert')).toHaveTextContent(
      'Cannot reach the host. Check that it is running and try again.',
    );
  });
});
