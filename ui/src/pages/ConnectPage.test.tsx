import { afterEach, describe, expect, it, vi } from 'vitest';
import { render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { reply } from '../test/reply';
import { ConnectPage } from './ConnectPage';

afterEach(() => {
  vi.unstubAllGlobals();
  window.localStorage.removeItem('storivara.host');
});

describe('ConnectPage', () => {
  it('saves the host only after the API answers', async () => {
    vi.stubGlobal('fetch', vi.fn().mockResolvedValue(reply({})));
    const onConnect = vi.fn();

    render(<ConnectPage onConnect={onConnect} />);
    const input = screen.getByRole('textbox');
    await userEvent.clear(input);
    await userEvent.type(input, 'http://127.0.0.1:5199');
    await userEvent.click(screen.getByRole('button', { name: 'Connect' }));

    await waitFor(() =>
      expect(onConnect).toHaveBeenCalledWith('http://127.0.0.1:5199'),
    );
    expect(window.localStorage.getItem('storivara.host')).toBe('http://127.0.0.1:5199');
  });

  it('shows an error and saves nothing when the host does not answer', async () => {
    vi.stubGlobal('fetch', vi.fn().mockRejectedValue(new Error('offline')));
    const onConnect = vi.fn();

    render(<ConnectPage onConnect={onConnect} />);
    const input = screen.getByRole('textbox');
    await userEvent.clear(input);
    await userEvent.type(input, 'http://127.0.0.1:5999');
    await userEvent.click(screen.getByRole('button', { name: 'Connect' }));

    expect(await screen.findByRole('alert')).toHaveTextContent(/cannot reach/i);
    expect(onConnect).not.toHaveBeenCalled();
    expect(window.localStorage.getItem('storivara.host')).toBeNull();
  });
});
