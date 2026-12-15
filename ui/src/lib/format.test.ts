import { describe, expect, it } from 'vitest';
import { ApiError } from '../api/client';
import { certificateApiMessage } from './certificate';
import {
  authFailureMessage,
  errorMessage,
  readinessSummaryText,
  readinessText,
} from './format';

describe('certificate error formatting', () => {
  it('shows recovery guidance for a native pin mismatch object', () => {
    const cause = {
      code: 'CERTIFICATE_PIN_MISMATCH',
      message: 'The host certificate does not match the confirmed fingerprint.',
    };
    expect(errorMessage(cause)).toBe(certificateApiMessage);
    expect(errorMessage(cause)).toMatch(/Reopen the app to return to the connect screen/i);
    expect(authFailureMessage(cause, 'Wrong credentials.')).toBe(certificateApiMessage);
  });

  it('shows recovery guidance for an SSL handshake failure', () => {
    expect(errorMessage(new Error('SSLHandshakeException: Certificate pin mismatch.'))).toBe(
      certificateApiMessage,
    );
  });

  it('formats public readiness summaries without component details', () => {
    expect(readinessSummaryText({ status: 'ready' })).toBe('Ready');
    expect(readinessSummaryText({ status: 'degraded' })).toBe('Degraded');
  });

  it('formats full readiness with the degraded check names', () => {
    expect(readinessText({ status: 'ready', checks: [] })).toBe('Ready');
    expect(
      readinessText({
        status: 'degraded',
        checks: [
          { name: 'host', status: 'ok', detail: null },
          { name: 'runtime', status: 'degraded', detail: 'the runtime is unreachable' },
        ],
      }),
    ).toBe('Degraded: runtime');
    expect(readinessText({ status: 'degraded', checks: [] })).toBe('Degraded');
  });

  it('keeps ordinary API and network errors unchanged', () => {
    expect(errorMessage(new ApiError('Project not found.', 404))).toBe('Project not found.');
    expect(errorMessage(new TypeError('Failed to fetch'))).toBe(
      'Cannot reach the host. Check that it is running and try again.',
    );
    expect(authFailureMessage(new TypeError('Failed to fetch'), 'Wrong credentials.')).toBe(
      'Cannot reach the host.',
    );
    expect(errorMessage(new Error('Project version is missing.'))).toBe(
      'Project version is missing.',
    );
  });
});
