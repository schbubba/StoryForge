import { afterEach, describe, expect, it, vi } from 'vitest';
import { render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { reply } from '../test/reply';
import { ConnectPage } from './ConnectPage';

afterEach(() => {
  vi.unstubAllGlobals();
  window.localStorage.removeItem('storivara.host');
  window.localStorage.removeItem('storivara.hostFingerprint');
});

const networkInfo = {
  product: 'StoryForge',
  version: '1.0.0',
  securityMode: 'network',
  capabilities: ['runs'],
};

function connectFetch(
  origin: string,
  options: {
    readiness?: 'ready' | 'degraded';
    readinessStatus?: number;
    readinessBody?: unknown;
  } = {},
) {
  return vi.fn((input: RequestInfo | URL) => {
    const url = String(input);
    if (url === `${origin}/api/info`) {
      return Promise.resolve(reply(networkInfo));
    }
    if (url === `${origin}/api/health/ready/summary`) {
      if (options.readinessStatus !== undefined) {
        return Promise.resolve(
          reply({ error: 'Readiness is unavailable.' }, options.readinessStatus),
        );
      }
      if (options.readinessBody !== undefined) {
        return Promise.resolve(reply(options.readinessBody));
      }
      return Promise.resolve(reply({ status: options.readiness ?? 'ready' }));
    }
    return Promise.reject(new Error(`Unexpected request: ${url}`));
  });
}

describe('ConnectPage', () => {
  it('shows host information and readiness before saving the host', async () => {
    const fetchMock = connectFetch('http://127.0.0.1:5199');
    vi.stubGlobal('fetch', fetchMock);
    const onConnect = vi.fn();

    render(<ConnectPage onConnect={onConnect} />);
    const input = screen.getByLabelText('Host URL');
    await userEvent.clear(input);
    await userEvent.type(input, 'http://127.0.0.1:5199');
    await userEvent.click(screen.getByRole('button', { name: 'Connect' }));

    expect(await screen.findByText('StoryForge 1.0.0 · network access')).toBeInTheDocument();
    expect(screen.getByText('Ready')).toBeInTheDocument();
    expect(onConnect).not.toHaveBeenCalled();
    expect(window.localStorage.getItem('storivara.host')).toBeNull();

    await userEvent.click(screen.getByRole('button', { name: 'Continue to host' }));
    expect(onConnect).toHaveBeenCalledWith('http://127.0.0.1:5199');
    expect(window.localStorage.getItem('storivara.host')).toBe('http://127.0.0.1:5199');
  });

  it('shows an error and saves nothing when the host does not answer', async () => {
    vi.stubGlobal('fetch', vi.fn().mockRejectedValue(new Error('offline')));
    const onConnect = vi.fn();

    render(<ConnectPage onConnect={onConnect} />);
    const input = screen.getByLabelText('Host URL');
    await userEvent.clear(input);
    await userEvent.type(input, 'http://127.0.0.1:5999');
    await userEvent.click(screen.getByRole('button', { name: 'Connect' }));

    expect(await screen.findByRole('alert')).toHaveTextContent(/cannot reach/i);
    expect(input).toHaveValue('http://127.0.0.1:5999');
    expect(onConnect).not.toHaveBeenCalled();
    expect(window.localStorage.getItem('storivara.host')).toBeNull();
  });

  it('handles a QR pairing link and confirms the certificate fingerprint', async () => {
    const origin = 'https://host.test:5180';
    vi.stubGlobal('fetch', connectFetch(origin));
    const onConnect = vi.fn();
    const link = `${origin}/pair?code=ABCD2345&fingerprint=abc123`;

    render(<ConnectPage onConnect={onConnect} />);
    const input = screen.getByLabelText('Host URL');
    await userEvent.clear(input);
    await userEvent.type(input, link);
    await userEvent.click(screen.getByRole('button', { name: 'Connect' }));

    expect(await screen.findByText('abc123')).toBeInTheDocument();
    expect(screen.getByText('Ready')).toBeInTheDocument();
    const next = screen.getByRole('button', { name: 'Continue to pairing' });
    expect(next).toBeDisabled();

    await userEvent.click(
      screen.getByLabelText("I compared this fingerprint with the host's Settings page."),
    );
    await userEvent.click(next);

    expect(onConnect).toHaveBeenCalledWith(link);
    expect(window.localStorage.getItem('storivara.host')).toBe(origin);
    expect(window.localStorage.getItem('storivara.hostFingerprint')).toBe('abc123');
  });

  it('shows degraded readiness before saving the host', async () => {
    const origin = 'http://127.0.0.1:5199';
    vi.stubGlobal('fetch', connectFetch(origin, { readiness: 'degraded' }));

    render(<ConnectPage onConnect={vi.fn()} />);
    const input = screen.getByLabelText('Host URL');
    await userEvent.clear(input);
    await userEvent.type(input, origin);
    await userEvent.click(screen.getByRole('button', { name: 'Connect' }));

    expect(await screen.findByText('Degraded')).toBeInTheDocument();
  });

  it('shows when the public readiness summary is unavailable', async () => {
    const origin = 'http://127.0.0.1:5199';
    vi.stubGlobal('fetch', connectFetch(origin, { readinessStatus: 503 }));

    render(<ConnectPage onConnect={vi.fn()} />);
    const input = screen.getByLabelText('Host URL');
    await userEvent.clear(input);
    await userEvent.type(input, origin);
    await userEvent.click(screen.getByRole('button', { name: 'Connect' }));

    expect(
      await screen.findByText('Readiness is unavailable (status 503).'),
    ).toBeInTheDocument();
  });

  it('shows when the public readiness summary has an invalid body', async () => {
    const origin = 'http://127.0.0.1:5199';
    vi.stubGlobal('fetch', connectFetch(origin, { readinessBody: { status: 'unknown' } }));

    render(<ConnectPage onConnect={vi.fn()} />);
    const input = screen.getByLabelText('Host URL');
    await userEvent.clear(input);
    await userEvent.type(input, origin);
    await userEvent.click(screen.getByRole('button', { name: 'Connect' }));

    expect(await screen.findByText('Readiness is unavailable.')).toBeInTheDocument();
  });

  it('pairs with a one-time code after the host check', async () => {
    const origin = 'http://127.0.0.1:5199';
    vi.stubGlobal('fetch', connectFetch(origin));
    const onConnect = vi.fn();

    render(<ConnectPage onConnect={onConnect} />);
    await userEvent.click(screen.getByRole('button', { name: 'Pair with a one-time code' }));
    const input = screen.getByLabelText('Host URL');
    await userEvent.clear(input);
    await userEvent.type(input, origin);
    await userEvent.type(screen.getByLabelText('One-time code'), 'WXYZ7890');
    await userEvent.click(screen.getByRole('button', { name: 'Connect' }));

    expect(await screen.findByText('StoryForge 1.0.0 · network access')).toBeInTheDocument();
    await userEvent.click(screen.getByRole('button', { name: 'Continue to pairing' }));

    await waitFor(() =>
      expect(onConnect).toHaveBeenCalledWith(`${origin}/pair?code=WXYZ7890`),
    );
    expect(window.localStorage.getItem('storivara.host')).toBe(origin);
  });

  it('rejects a pairing link without a certificate fingerprint', async () => {
    const fetchMock = vi.fn();
    vi.stubGlobal('fetch', fetchMock);

    render(<ConnectPage onConnect={vi.fn()} />);
    const input = screen.getByLabelText('Host URL');
    await userEvent.clear(input);
    await userEvent.type(input, 'https://host.test:5180/pair?code=ABCD2345');
    await userEvent.click(screen.getByRole('button', { name: 'Connect' }));

    expect(await screen.findByRole('alert')).toHaveTextContent(
      /no certificate fingerprint/i,
    );
    expect(fetchMock).not.toHaveBeenCalled();
  });

  it('rejects a host that is not StoryForge', async () => {
    vi.stubGlobal(
      'fetch',
      vi.fn().mockResolvedValue(
        reply({ product: 'Other', version: '1.0', securityMode: 'network', capabilities: [] }),
      ),
    );

    render(<ConnectPage onConnect={vi.fn()} />);
    const input = screen.getByLabelText('Host URL');
    await userEvent.clear(input);
    await userEvent.type(input, 'https://host.test:5180');
    await userEvent.click(screen.getByRole('button', { name: 'Connect' }));

    expect(await screen.findByRole('alert')).toHaveTextContent(/not a StoryForge host/i);
  });

  it('rejects a pairing link without a one-time code', async () => {
    const fetchMock = vi.fn();
    vi.stubGlobal('fetch', fetchMock);

    render(<ConnectPage onConnect={vi.fn()} />);
    const input = screen.getByLabelText('Host URL');
    await userEvent.clear(input);
    await userEvent.type(input, 'https://host.test:5180/pair');
    await userEvent.click(screen.getByRole('button', { name: 'Connect' }));

    expect(await screen.findByRole('alert')).toHaveTextContent(/no one-time code/i);
    expect(fetchMock).not.toHaveBeenCalled();
  });

  it('rejects a malformed host URL before fetching', async () => {
    const fetchMock = vi.fn();
    vi.stubGlobal('fetch', fetchMock);

    render(<ConnectPage onConnect={vi.fn()} />);
    const input = screen.getByLabelText('Host URL');
    await userEvent.clear(input);
    await userEvent.type(input, 'not a url');
    await userEvent.click(screen.getByRole('button', { name: 'Connect' }));

    expect(await screen.findByRole('alert')).toHaveTextContent(/full host URL/i);
    expect(fetchMock).not.toHaveBeenCalled();
  });
});
