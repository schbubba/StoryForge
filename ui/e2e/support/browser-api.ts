import type { Page } from '@playwright/test';

type ApiRequest = {
  path: string;
  method: string;
  body?: unknown;
  idempotencyKey?: string;
};

export async function apiRequest<T>(
  page: Page,
  path: string,
  method = 'GET',
  body?: unknown,
  idempotencyKey?: string,
): Promise<T> {
  return page.evaluate(
    async (request: ApiRequest): Promise<T> => {
      const csrf = document.cookie
        .split('; ')
        .find((item) => item.startsWith('sf_csrf='));
      const headers: Record<string, string> = {
        Accept: 'application/json',
      };
      if (request.body !== undefined) {
        headers['Content-Type'] = 'application/json';
      }
      if (request.method !== 'GET' && request.method !== 'HEAD' && csrf) {
        headers['X-CSRF-Token'] = decodeURIComponent(
          csrf.slice('sf_csrf='.length),
        );
      }
      if (request.idempotencyKey) {
        headers['Idempotency-Key'] = request.idempotencyKey;
      }
      const response = await fetch(request.path, {
        method: request.method,
        headers,
        credentials: 'same-origin',
        body:
          request.body === undefined ? undefined : JSON.stringify(request.body),
      });
      const text = await response.text();
      if (!response.ok) {
        throw new Error(
          `${request.method} ${request.path} failed with HTTP ${response.status}: ${text}`,
        );
      }
      return (text ? JSON.parse(text) : null) as T;
    },
    { path, method, body, idempotencyKey } as ApiRequest,
  ) as Promise<T>;
}

let keySequence = 0;

export function idempotencyKey(prefix = 'e2e'): string {
  keySequence += 1;
  return `${prefix}-${Date.now()}-${keySequence}`;
}

export async function getJson<T>(page: Page, path: string): Promise<T> {
  return apiRequest<T>(page, path, 'GET');
}

export async function postJson<T>(
  page: Page,
  path: string,
  body: unknown,
  key = idempotencyKey(),
): Promise<T> {
  return apiRequest<T>(page, path, 'POST', body, key);
}
