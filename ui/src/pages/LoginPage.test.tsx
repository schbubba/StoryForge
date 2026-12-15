import { afterEach, describe, expect, it, vi } from 'vitest';
import { render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { reply } from '../test/reply';
import { LoginPage } from './LoginPage';

afterEach(() => vi.unstubAllGlobals());

async function submitLogin() {
  render(<LoginPage />);
  await userEvent.type(screen.getByLabelText('Password'), 'secret');
  await userEvent.click(screen.getByRole('button', { name: 'Sign in' }));
}

describe('LoginPage', () => {
  it('shows the host lockout message', async () => {
    vi.stubGlobal(
      'fetch',
      vi.fn().mockResolvedValue(
        reply({ error: 'Too many failed attempts. Try again shortly.' }, 401),
      ),
    );

    await submitLogin();

    expect(await screen.findByRole('alert')).toHaveTextContent(
      'Too many failed attempts. Try again shortly.',
    );
  });

  it('shows the wrong-password message when a 401 has no message', async () => {
    vi.stubGlobal('fetch', vi.fn().mockResolvedValue(reply({}, 401)));

    await submitLogin();

    expect(await screen.findByRole('alert')).toHaveTextContent(
      'The name or password is wrong.',
    );
  });

  it('says when the host cannot be reached', async () => {
    vi.stubGlobal('fetch', vi.fn().mockRejectedValue(new Error('offline')));

    await submitLogin();

    expect(await screen.findByRole('alert')).toHaveTextContent('Cannot reach the host.');
  });
});
