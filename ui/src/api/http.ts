import { notifySessionExpired } from './session';
import type {
  Diagnostic,
  ProjectDetail,
  ProjectWithEtag,
  QaBlocker,
} from './types';

function shouldNotifySessionExpired(path: string, message: string) {
  const route = path.split('?')[0].toLowerCase();
  if (
    route === '/api/auth/me' ||
    route === '/api/auth/login' ||
    route === '/api/auth/setup'
  ) {
    return false;
  }
  if (route === '/api/auth/password' && message === 'The current password is wrong.') {
    return false;
  }
  return true;
}

export class ApiError extends Error {
  readonly status: number;
  readonly diagnostics: Diagnostic[];
  readonly blockingRunIds: string[];
  readonly blockers: QaBlocker[];
  readonly requestId: string | null;
  readonly code: string | null;
  readonly detail: string | null;
  readonly failingResourceId: string | null;
  readonly competingReservationIds: string[];

  constructor(
    message: string,
    status: number,
    diagnostics: Diagnostic[] = [],
    blockingRunIds: string[] = [],
    requestId: string | null = null,
    blockers: QaBlocker[] = [],
    code: string | null = null,
    detail: string | null = null,
    failingResourceId: string | null = null,
    competingReservationIds: string[] = [],
  ) {
    super(message);
    this.name = 'ApiError';
    this.status = status;
    this.diagnostics = diagnostics;
    this.blockingRunIds = blockingRunIds;
    this.blockers = blockers;
    this.requestId = requestId;
    this.code = code;
    this.detail = detail;
    this.failingResourceId = failingResourceId;
    this.competingReservationIds = competingReservationIds;
  }
}

function requestIdFrom(response: Response): string | null {
  const headers = response.headers;
  if (!headers || typeof headers.get !== 'function') {
    return null;
  }
  return headers.get('X-Request-Id');
}

function csrfToken(): string | null {
  const match = document.cookie
    .split('; ')
    .find((item) => item.startsWith('sf_csrf='));
  return match ? decodeURIComponent(match.slice('sf_csrf='.length)) : null;
}

function etagFrom(response: Response): string | null {
  const headers = response.headers;
  if (!headers || typeof headers.get !== 'function') {
    return null;
  }
  return headers.get('ETag');
}

type ProblemBody = {
  error?: string;
  message?: string;
  title?: string;
  detail?: string;
  code?: string;
  failingResourceId?: string;
  competingReservationIds?: string[];
  diagnostics?: Diagnostic[];
  blockingRunIds?: string[];
  blockers?: QaBlocker[];
};

function parseProblem(text: string): ProblemBody | null {
  if (!text) {
    return null;
  }
  try {
    const parsed: unknown = JSON.parse(text);
    return parsed !== null && typeof parsed === 'object'
      ? (parsed as ProblemBody)
      : null;
  } catch {
    return null;
  }
}

function buildApiError(path: string, response: Response, text: string): ApiError {
  const problem = parseProblem(text);
  const message =
    problem?.error ??
    problem?.message ??
    problem?.detail ??
    problem?.title ??
    `Request failed with status ${response.status}.`;
  if (response.status === 401 && shouldNotifySessionExpired(path, message)) {
    notifySessionExpired();
  }
  return new ApiError(
    message,
    response.status,
    problem?.diagnostics ?? [],
    problem?.blockingRunIds ?? [],
    requestIdFrom(response),
    problem?.blockers ?? [],
    problem?.code ?? null,
    problem?.detail ?? null,
    problem?.failingResourceId ?? null,
    problem?.competingReservationIds ?? [],
  );
}

export async function requestText(path: string): Promise<string> {
  const response = await fetch(path, {
    headers: { Accept: 'application/json, text/plain' },
  });
  const text = await response.text();
  if (!response.ok) {
    throw buildApiError(path, response, text);
  }
  return text;
}

export async function requestDetailed<T>(
  path: string,
  init?: RequestInit,
): Promise<{ data: T; etag: string | null }> {
  const method = (init?.method ?? 'GET').toUpperCase();
  const csrf = method === 'GET' || method === 'HEAD' ? null : csrfToken();
  const formData =
    typeof FormData !== 'undefined' && init?.body instanceof FormData;
  const response = await fetch(path, {
    ...init,
    headers: {
      Accept: 'application/json',
      ...(init?.body && !formData ? { 'Content-Type': 'application/json' } : {}),
      ...(csrf ? { 'X-CSRF-Token': csrf } : {}),
      ...(init?.headers ?? {}),
    },
  });

  const text = await response.text();
  if (!response.ok) {
    throw buildApiError(path, response, text);
  }

  let body: unknown = null;
  if (text) {
    try {
      body = JSON.parse(text);
    } catch {
      body = text;
    }
  }
  return { data: body as T, etag: etagFrom(response) };
}

export async function request<T>(path: string, init?: RequestInit): Promise<T> {
  return (await requestDetailed<T>(path, init)).data;
}

export async function projectWithEtag(
  path: string,
  init?: RequestInit,
): Promise<ProjectWithEtag> {
  const { data, etag } = await requestDetailed<ProjectDetail>(path, init);
  return { project: data, etag };
}

export function ifMatch(etag: string | null): RequestInit['headers'] {
  return etag ? { 'If-Match': etag } : undefined;
}
