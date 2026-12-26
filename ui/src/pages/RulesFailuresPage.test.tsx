import { afterEach, describe, expect, it, vi } from 'vitest';
import { render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { MemoryRouter } from 'react-router-dom';
import type {
  BusinessEvent,
  OperationsFailures,
  Rule,
  RuleRun,
  RuleSummary,
  RuleTrigger,
} from '../api/operationsApi';
import { reply } from '../test/reply';
import { RulesFailuresPage } from './RulesFailuresPage';

const adminIdentity = {
  mode: 'Local',
  actor: 'owner',
  scopes: ['read', 'admin'],
  kind: 'owner',
  userId: 'user_owner',
  displayName: 'Owner',
  activeOrganizationId: 'org_1',
  permissions: [
    'project.read',
    'operations.read',
    'operations.rules.read',
    'operations.rules.manage',
  ],
};

const summary: RuleSummary = {
  ruleId: 'rule_1',
  organizationId: 'org_1',
  ownerUserId: 'user_owner',
  name: 'Event workflow rule',
  description: 'Starts a workflow from new work',
  status: 'enabled',
  currentVersion: 2,
  triggerId: 'trig_1',
  triggerKind: 'event',
  automationIdentityId: 'svc_automation',
  createdAt: '2026-12-20T09:00:00Z',
  updatedAt: '2026-12-22T09:00:00Z',
};

const trigger: RuleTrigger = {
  triggerId: 'trig_1',
  organizationId: 'org_1',
  ruleId: 'rule_1',
  ruleVersion: 2,
  kind: 'time',
  enabled: true,
  definition: {
    kind: 'time',
    intervalSeconds: 60,
  },
  createdAt: '2026-12-20T09:00:00Z',
  updatedAt: '2026-12-22T09:00:00Z',
  status: 'failed',
  nextDueAt: '2026-12-22T10:00:00Z',
  lastFiredAt: '2026-12-22T09:55:00Z',
  catchUpPolicy: 'latest',
  catchUpLimit: 5,
  retryMaxAttempts: 3,
  attemptCount: 2,
  failureCode: 'dispatch.failed',
  lastOutcome: 'failed',
};

function ruleVersion(version: number): Rule {
  return {
    ...summary,
    version,
    trigger,
    conditions: [
      {
        path: 'event.subject.priority',
        operator: 'eq',
        value: 'urgent',
      },
    ],
    actions: [
      {
        kind: 'workflow.run.request',
        target: { projectId: 'project_1' },
        fields: {
          workflowId: 'example-story',
          workflowVersion: '1.0.0',
        },
      },
    ],
    catalogueVersion: '1',
    versionCreatedAt:
      version === 2 ? '2026-12-22T09:00:00Z' : '2026-12-20T09:00:00Z',
  };
}

const failedRun: RuleRun = {
  ruleRunId: 'run_1',
  organizationId: 'org_1',
  ruleId: 'rule_1',
  ruleVersion: 2,
  triggerId: 'trig_1',
  eventId: 'evt_1',
  eventSequence: 12,
  triggerOrEventKey: 'event:evt_1',
  stateReadAt: '2026-12-22T09:55:00Z',
  status: 'failed',
  outcome: 'failed',
  actionResultsJson: '[]',
  attemptCount: 2,
  failureCode: 'action.failed',
  automationIdentityId: 'svc_automation',
  exceptionWorkItemId: 'wi_exc',
  createdAt: '2026-12-22T09:55:00Z',
  updatedAt: '2026-12-22T09:55:01Z',
  actions: [
    {
      ruleRunActionId: 'rra_1',
      ruleRunId: 'run_1',
      actionIndex: 0,
      actionKind: 'work_item.set_priority',
      status: 'failed',
      targetType: 'work_item',
      targetId: 'wi_missing',
      resultCode: 'work_item.not_found',
      resultJson: '{"error":"missing"}',
      createdAt: '2026-12-22T09:55:00Z',
      updatedAt: '2026-12-22T09:55:01Z',
    },
  ],
};

const failedOutbox = {
  outboxId: 'out_1',
  organizationId: 'org_1',
  sourceType: 'operation',
  sourceId: 'run_1',
  operationId: 'op_1',
  workItemId: 'wi_1',
  projectId: 'project_1',
  workflowId: 'example-story',
  workflowVersion: '1.0.0',
  requestKey: 'rule:run_1:0',
  status: 'failed',
  attempts: 3,
  lastError: 'Run service unavailable.',
  nextAttemptAt: '2026-12-22T10:00:00Z',
  createdAt: '2026-12-22T09:55:00Z',
  updatedAt: '2026-12-22T09:55:01Z',
  reused: false,
};

const failures: OperationsFailures = {
  failedRuleRuns: [failedRun],
  failedTriggers: [trigger],
  failedOutboxRequests: [failedOutbox],
  asOf: '2026-12-22T10:00:00Z',
};

const event: BusinessEvent = {
  sequence: 12,
  eventId: 'evt_1',
  eventType: 'rule.run.failed',
  subjectType: 'rule',
  subjectId: 'rule_1',
  source: 'internal',
  correlationId: 'run_1',
  payload: { ruleRunId: 'run_1', reasonCode: 'action.failed' },
  occurredAt: '2026-12-22T09:55:01Z',
  createdAt: '2026-12-22T09:55:01Z',
};

const dryRunResult = {
  ruleId: 'rule_1',
  version: 2,
  triggerKind: 'event',
  triggerMatched: true,
  matched: true,
  conditions: [
    {
      index: 0,
      path: 'event.subject.priority',
      operator: 'eq',
      matched: true,
    },
  ],
  plannedActions: [
    {
      index: 0,
      kind: 'workflow.run.request',
      target: { projectId: 'project_1' },
      fields: { workflowId: 'example-story', workflowVersion: '1.0.0' },
      inputs: {},
    },
  ],
};

type FetchCall = {
  url: string;
  method: string;
  headers: Headers;
  body: unknown;
};

function requestHeaders(init?: RequestInit): Headers {
  return new Headers(init?.headers ?? {});
}

function setupFetch(identity: typeof adminIdentity, calls: FetchCall[]) {
  const fetchMock = vi.fn((input: RequestInfo | URL, init?: RequestInit) => {
    const url = String(input);
    const method = (init?.method ?? 'GET').toUpperCase();
    let body: unknown = undefined;
    if (typeof init?.body === 'string' && init.body.length > 0) {
      try {
        body = JSON.parse(init.body);
      } catch {
        body = init.body;
      }
    }
    calls.push({ url, method, headers: requestHeaders(init), body });

    if (url === '/api/auth/me') {
      return Promise.resolve(reply(identity));
    }
    if (method === 'GET' && url === '/api/operations/rules') {
      return Promise.resolve(reply({ items: [summary] }));
    }
    if (method === 'GET' && url.startsWith('/api/operations/rules/rule_1?')) {
      const version = Number(new URL(url, 'http://localhost').searchParams.get('version'));
      return Promise.resolve(
        reply(ruleVersion(version), 200, { ETag: '"rule-etag-1"' }),
      );
    }
    if (method === 'GET' && url === '/api/operations/rules/rule_1') {
      return Promise.resolve(
        reply(ruleVersion(2), 200, { ETag: '"rule-etag-1"' }),
      );
    }
    if (method === 'POST' && url === '/api/operations/rules/rule_1/disable') {
      return Promise.resolve(reply({ ...ruleVersion(2), status: 'disabled' }));
    }
    if (method === 'POST' && url === '/api/operations/rules/rule_1/test') {
      return Promise.resolve(reply(dryRunResult));
    }
    if (method === 'GET' && url === '/api/operations/triggers') {
      return Promise.resolve(reply({ items: [trigger] }));
    }
    if (method === 'GET' && url === '/api/operations/triggers/trig_1') {
      return Promise.resolve(reply(trigger, 200, { ETag: '"trigger-etag-1"' }));
    }
    if (method === 'POST' && url === '/api/operations/triggers/trig_1/retry') {
      return Promise.resolve(
        reply({ ...trigger, status: 'scheduled', failureCode: null }),
      );
    }
    if (method === 'GET' && url.startsWith('/api/operations/rule-runs')) {
      return Promise.resolve(reply({ items: [failedRun] }));
    }
    if (method === 'POST' && url === '/api/operations/rule-runs/run_1/retry') {
      return Promise.resolve(reply({ ...failedRun, status: 'pending' }));
    }
    if (method === 'GET' && url === '/api/operations/failures') {
      return Promise.resolve(reply(failures));
    }
    if (method === 'GET' && url.startsWith('/api/operations/events')) {
      return Promise.resolve(reply({ items: [event] }));
    }
    return Promise.resolve(reply({ error: 'not found' }, 404));
  });
  vi.stubGlobal('fetch', fetchMock);
  return fetchMock;
}

function renderPage(initialPath = '/operations/rules') {
  return render(
    <MemoryRouter initialEntries={[initialPath]}>
      <RulesFailuresPage />
    </MemoryRouter>,
  );
}

afterEach(() => vi.unstubAllGlobals());

describe('RulesFailuresPage', () => {
  it('shows a permission state and skips operations requests when denied', async () => {
    const calls: FetchCall[] = [];
    setupFetch({ ...adminIdentity, permissions: ['project.read'] }, calls);
    renderPage();
    expect(await screen.findByText('Permission required')).toBeInTheDocument();
    expect(
      screen.getByText(
        'Viewing rules and failures needs the operations.rules.read permission.',
      ),
    ).toBeInTheDocument();
    expect(calls.some((call) => call.url.startsWith('/api/operations'))).toBe(false);
  });

  it('shows rules, versions, runs and failures but hides manage controls without manage permission', async () => {
    const calls: FetchCall[] = [];
    setupFetch({ ...adminIdentity, permissions: ['operations.rules.read'] }, calls);
    renderPage();

    expect(await screen.findByText('Rules and versions')).toBeInTheDocument();
    expect(screen.getByText('Event workflow rule')).toBeInTheDocument();
    expect(await screen.findByText('Event workflow rule versions')).toBeInTheDocument();
    expect(await screen.findByText('v2')).toBeInTheDocument();
    expect(screen.getByText('Version 2 definition')).toBeInTheDocument();
    expect(screen.getAllByText('work_item.set_priority').length).toBeGreaterThan(0);
    expect(screen.getByText('dispatch.failed')).toBeInTheDocument();
    expect(screen.getByText('work_item.not_found')).toBeInTheDocument();
    expect(screen.getByText(/Run service unavailable\./)).toBeInTheDocument();
    expect(screen.getByText('Recent events')).toBeInTheDocument();
    expect(
      screen.getByText('Viewing operations events needs the operations.read permission.'),
    ).toBeInTheDocument();
    expect(calls.some((call) => call.url.startsWith('/api/operations/events'))).toBe(
      false,
    );

    expect(
      screen.queryByRole('button', { name: /Disable Event workflow rule/ }),
    ).toBeNull();
    expect(screen.queryByRole('button', { name: 'Run dry-run test' })).toBeNull();
    expect(screen.queryByRole('button', { name: 'Retry run run_1' })).toBeNull();
    expect(screen.queryByRole('button', { name: 'Retry trigger trig_1' })).toBeNull();
    expect(
      screen.getByText(/Manual retry needs the operations\.rules\.manage permission\./),
    ).toBeInTheDocument();
  });

  it('renders failure details, diagnostics links and safe manual actions', async () => {
    const calls: FetchCall[] = [];
    setupFetch(adminIdentity, calls);
    renderPage();

    expect(await screen.findByText('Rules and versions')).toBeInTheDocument();
    expect(await screen.findByText('Version 2 definition')).toBeInTheDocument();
    expect(screen.getByText('rule.run.failed')).toBeInTheDocument();
    expect(screen.getAllByText('Every 60s').length).toBeGreaterThan(0);
    expect(screen.getByText(/reasonCode=action.failed/)).toBeInTheDocument();
    expect(screen.getByText('example-story v1.0.0')).toBeInTheDocument();

    const diagnosticsLinks = screen.getAllByRole('link', {
      name: /Open diagnostics/,
    });
    expect(diagnosticsLinks.length).toBeGreaterThanOrEqual(1);
    for (const link of diagnosticsLinks) {
      expect(link.getAttribute('href')).toBe('/settings#diagnostics-occurrences-heading');
    }
    for (const link of screen.getAllByRole('link', { name: 'wi_exc' })) {
      expect(link.getAttribute('href')).toBe('/operations/work-items/wi_exc');
    }
    expect(
      screen.getByRole('link', { name: 'Operation op_1' }).getAttribute('href'),
    ).toBe('/operations/op_1');
    expect(
      screen.getByRole('link', { name: 'Work item wi_1' }).getAttribute('href'),
    ).toBe('/operations/work-items/wi_1');

    await userEvent.click(
      screen.getByRole('button', { name: 'Disable Event workflow rule' }),
    );
    await waitFor(() =>
      expect(
        calls.some(
          (call) =>
            call.method === 'POST' &&
            call.url === '/api/operations/rules/rule_1/disable',
        ),
      ).toBe(true),
    );
    const disableCall = calls.find(
      (call) =>
        call.method === 'POST' && call.url === '/api/operations/rules/rule_1/disable',
    )!;
    expect(disableCall.headers.get('Idempotency-Key')).toMatch(/^rule-disable-/);
    expect(disableCall.headers.get('If-Match')).toBe('"rule-etag-1"');
    expect(await screen.findByText('Event workflow rule is now disabled.')).toBeInTheDocument();

    await userEvent.click(screen.getByRole('button', { name: 'Run dry-run test' }));
    expect(
      await screen.findByText(/Dry-run result for Event workflow rule v2: matched/),
    ).toBeInTheDocument();
    const dryRunCall = calls.find(
      (call) => call.method === 'POST' && call.url === '/api/operations/rules/rule_1/test',
    )!;
    expect(dryRunCall.body).toEqual({
      sampleEvent: {
        eventType: 'work_item.updated',
      },
    });

    await userEvent.click(screen.getByRole('button', { name: 'Retry run run_1' }));
    await waitFor(() =>
      expect(
        calls.some(
          (call) =>
            call.method === 'POST' &&
            call.url === '/api/operations/rule-runs/run_1/retry',
        ),
      ).toBe(true),
    );
    const retryRunCall = calls.find(
      (call) =>
        call.method === 'POST' &&
        call.url === '/api/operations/rule-runs/run_1/retry',
    )!;
    expect(retryRunCall.headers.get('Idempotency-Key')).toMatch(/^rule-run-retry-/);
    expect(retryRunCall.headers.get('If-Match')).toBeNull();
    expect(
      await screen.findByText(
        'Retry requested for rule run run_1. The same rule run id is reused.',
      ),
    ).toBeInTheDocument();

    await userEvent.click(screen.getByRole('button', { name: 'Retry trigger trig_1' }));
    await waitFor(() =>
      expect(
        calls.some(
          (call) =>
            call.method === 'POST' &&
            call.url === '/api/operations/triggers/trig_1/retry',
        ),
      ).toBe(true),
    );
    const retryTriggerCall = calls.find(
      (call) =>
        call.method === 'POST' && call.url === '/api/operations/triggers/trig_1/retry',
    )!;
    expect(retryTriggerCall.headers.get('Idempotency-Key')).toMatch(/^trigger-retry-/);
    expect(retryTriggerCall.headers.get('If-Match')).toBe('"trigger-etag-1"');
    expect(
      await screen.findByText('Retry requested for trigger trig_1.'),
    ).toBeInTheDocument();
  });

  it('focuses a deep-linked trigger after trigger data loads', async () => {
    const calls: FetchCall[] = [];
    setupFetch(adminIdentity, calls);
    renderPage('/operations/rules?trigger=trig_1');

    expect(await screen.findByText('Rules and versions')).toBeInTheDocument();
    const row = document.getElementById('trigger-trig_1');
    expect(row).toHaveAttribute('aria-current', 'true');
    await waitFor(() =>
      expect(document.activeElement?.id).toBe('trigger-trig_1'),
    );
  });
});
