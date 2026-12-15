import { afterEach, describe, expect, it, vi } from 'vitest';
import { fireEvent, render, screen } from '@testing-library/react';
import { ApiError, api } from '../api/client';
import { ErrorNotice, errorState } from './Feedback';

afterEach(() => vi.unstubAllGlobals());

describe('ErrorNotice', () => {
  it('shows the request id and retries the failed request', () => {
    const retry = vi.fn();
    render(
      <ErrorNotice
        error={errorState(new ApiError('Host is busy.', 503, [], [], 'req_42'), retry)}
      />,
    );

    expect(screen.getByRole('alert')).toHaveTextContent('Host is busy.');
    expect(screen.getByText('req_42')).toBeInTheDocument();
    fireEvent.click(screen.getByRole('button', { name: 'Try again' }));
    expect(retry).toHaveBeenCalledOnce();
  });
});

describe('API client errors', () => {
  it('captures the response request id', async () => {
    vi.stubGlobal(
      'fetch',
      vi.fn().mockResolvedValue(
        new Response(JSON.stringify({ error: 'Host failed.' }), {
          status: 500,
          headers: { 'Content-Type': 'application/json', 'X-Request-Id': 'req_header' },
        }),
      ),
    );

    await expect(api.info()).rejects.toMatchObject({
      message: 'Host failed.',
      status: 500,
      requestId: 'req_header',
    });
  });
});
