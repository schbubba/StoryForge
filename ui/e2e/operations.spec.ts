import { expect, test } from './support/harness';
import { signIn } from './support/auth';
import {
  apiRequest,
  getJson,
  idempotencyKey,
  postJson,
} from './support/browser-api';

test('operations home, work item decision, reports/export, rules and failure views work end to end', async ({
  page,
  harness,
}) => {
  await signIn(page, harness);
  const suffix = Date.now().toString(36);
  const partyName = `E2E Client ${suffix}`;
  const operationTitle = `E2E Operation ${suffix}`;
  const workItemTitle = `E2E Work Item ${suffix}`;
  const decisionPrompt = `Approve E2E work ${suffix}?`;
  const viewName = `E2E report view ${suffix}`;

  await postJson(
    page,
    '/api/operations/definition-samples/import',
    { sampleKey: 'professional-services', version: 'v1' },
    idempotencyKey('import-sample'),
  );

  const party = await postJson<{ partyId: string; displayName: string }>(
    page,
    '/api/operations/parties',
    { displayName: partyName, kind: 'organization' },
    idempotencyKey('party'),
  );
  const operation = await postJson<{ operationId: string; title: string }>(
    page,
    '/api/operations',
    {
      operationTypeKey: 'engagement',
      title: operationTitle,
      priority: 'high',
      partyId: party.partyId,
      fields: {
        engagement_summary: 'Browser E2E engagement',
        service_line: 'advisory',
      },
    },
    idempotencyKey('operation'),
  );

  // Work item and standalone decision inbox journey.
  const workItem = await postJson<{ workItemId: string; title: string }>(
    page,
    '/api/operations/work-items',
    {
      kind: 'task',
      title: workItemTitle,
      priority: 'high',
      operationId: operation.operationId,
    },
    idempotencyKey('work-item'),
  );
  await postJson(
    page,
    `/api/operations/work-items/${encodeURIComponent(workItem.workItemId)}/decision`,
    { prompt: decisionPrompt },
    idempotencyKey('decision-request'),
  );

  await page.goto(`${harness.network.baseURL}/operations/decisions`);
  await expect(
    page.getByRole('heading', { name: 'Decision inbox' }),
  ).toBeVisible();
  const decisionItem = page
    .locator('li')
    .filter({ hasText: decisionPrompt });
  await expect(decisionItem).toBeVisible();
  await expect(decisionItem.getByText('open', { exact: true })).toBeVisible();
  await decisionItem.getByLabel('Outcome').selectOption('approved');
  await decisionItem.getByLabel('Note').fill('Approved in browser E2E.');
  await decisionItem.getByRole('button', { name: 'Record decision' }).click();
  await expect(
    page.getByRole('heading', { name: 'Decision inbox' }),
  ).toBeVisible();
  await expect
    .poll(async () => {
      const response = await getJson<{
        items: Array<{ decision: { prompt: string; status: string; outcome?: string | null } }>;
      }>(page, '/api/operations/decisions?status=recorded');
      const found = response.items.find(
        (item) => item.decision.prompt === decisionPrompt,
      );
      return found ? `${found.decision.status}:${found.decision.outcome}` : '';
    })
    .toBe('recorded:approved');

  // Work item page shows the recorded decision and timeline.
  await page.goto(
    `${harness.network.baseURL}/operations/work-items/${encodeURIComponent(workItem.workItemId)}`,
  );
  await expect(page.getByRole('heading', { name: workItemTitle })).toBeVisible();
  await expect(page.getByRole('heading', { name: 'Details' })).toBeVisible();
  await expect(page.getByRole('heading', { name: 'Decisions' })).toBeVisible();
  await expect(page.getByText(decisionPrompt).first()).toBeVisible();
  await expect(page.getByText('Approved in browser E2E.').first()).toBeVisible();

  // Operations today shows the seeded client, operation and attention sections.
  await page.goto(`${harness.network.baseURL}/operations`);
  await expect(
    page.getByRole('heading', { name: 'Operations today' }),
  ).toBeVisible();
  await expect(page.getByRole('region', { name: 'Attention now' })).toBeVisible();
  await expect(page.getByText(partyName).first()).toBeVisible();
  await expect(page.getByRole('link', { name: operationTitle })).toBeVisible();

  // Reports: summary tables, saved view and export preview.
  await page.goto(`${harness.network.baseURL}/operations/reports`);
  await expect(
    page.getByRole('heading', { name: 'Operations reports' }),
  ).toBeVisible();
  await expect(
    page.getByRole('table', { name: 'Current operations counts' }),
  ).toBeVisible();
  await expect(
    page.getByRole('table', { name: 'Open and overdue work by age' }),
  ).toBeVisible();
  await page.getByLabel('Name', { exact: true }).fill(viewName);
  await page.getByLabel('View type').selectOption('work_items');
  await page.getByLabel('Share with this organization').check();
  await page.getByRole('button', { name: 'Save view' }).click();
  await expect(
    page.getByRole('button', { name: `Delete ${viewName}` }),
  ).toBeVisible();
  await page.getByLabel('Dataset').selectOption('operations');
  await page.getByLabel('Format').selectOption('json');
  const reportDownload = page.waitForEvent('download').catch(() => null);
  await page.getByRole('button', { name: 'Export', exact: true }).click();
  await expect(page.getByLabel('Export preview')).toContainText(
    operation.operationId,
  );
  await reportDownload;

  // Rules and failures page exposes the failure/outbox and event sections.
  await page.goto(`${harness.network.baseURL}/operations/rules`);
  await expect(
    page.getByRole('heading', { name: 'Rules and failures' }),
  ).toBeVisible();
  await expect(
    page.getByRole('heading', { name: 'Rules and versions' }),
  ).toBeVisible();
  await expect(
    page.getByRole('heading', { name: 'Rule runs and action results' }),
  ).toBeVisible();
  await expect(
    page.getByRole('heading', { name: 'Failures and outbox' }),
  ).toBeVisible();
  await expect(
    page.getByRole('heading', { name: 'Recent events' }),
  ).toBeVisible();

  // Seed an inbound rejection and a failed outbound action on one connection.
  const connection = await postJson<{
    connectionId: string;
    name: string;
    status: string;
  }>(
    page,
    '/api/operations/integrations/connections',
    {
      name: `E2E webhook ${suffix}`,
      adapterKind: 'signed_webhook',
      secretReference: 'vault://integrations/e2e-hook',
      status: 'active',
      config: { endpointUrl: 'https://example.test/hook' },
    },
    idempotencyKey('connection'),
  );
  const endpoint = await postJson<{ endpointId: string; name: string }>(
    page,
    '/api/operations/integrations/endpoints',
    {
      connectionId: connection.connectionId,
      name: `E2E inbound ${suffix}`,
      mappingType: 'work_item.create',
      mappingConfig: { kind: 'task', priority: 'high' },
      status: 'active',
      maxBodyBytes: 4096,
      rateLimitPerMinute: 10,
      replayWindowSeconds: 120,
    },
    idempotencyKey('endpoint'),
  );
  await postJson(
    page,
    `/api/operations/integrations/connections/${encodeURIComponent(connection.connectionId)}/grants`,
    {
      granteeType: 'endpoint',
      granteeId: endpoint.endpointId,
      operations: ['inbound.receive'],
      status: 'active',
    },
    idempotencyKey('grant-inbound'),
  );
  await postJson(
    page,
    `/api/operations/integrations/connections/${encodeURIComponent(connection.connectionId)}/grants`,
    {
      granteeType: 'rule',
      granteeId: 'rule_e2e',
      operations: ['notification.deliver'],
      status: 'active',
    },
    idempotencyKey('grant-rule'),
  );

  const inboundStatus = await page.evaluate(async (path) => {
    const response = await fetch(path, {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: '{}',
    });
    return response.status;
  }, `/api/operations/integrations/inbound/${encodeURIComponent(endpoint.endpointId)}`);
  expect(inboundStatus).toBe(401);

  const action = await postJson<{ actionId: string; status: string }>(
    page,
    '/api/operations/integrations/actions',
    {
      connectionId: connection.connectionId,
      operation: 'notification.deliver',
      ruleId: 'rule_e2e',
      idempotencyKey: idempotencyKey('action-payload'),
      payload: {
        conditionKey: 'overdue',
        attentionType: 'deadline',
        severity: 'high',
        ruleId: 'rule_e2e',
      },
    },
    idempotencyKey('action-request'),
  );
  await apiRequest(
    page,
    `/api/operations/integrations/connections/${encodeURIComponent(connection.connectionId)}`,
    'PATCH',
    { status: 'disabled' },
    idempotencyKey('disable-connection'),
  );

  await expect
    .poll(async () => {
      const overview = await getJson<{
        actions: Array<{ actionId: string; status: string }>;
      }>(page, '/api/operations/integrations');
      return overview.actions.find((item) => item.actionId === action.actionId)
        ?.status;
    })
    .toBe('failed');

  await page.goto(`${harness.network.baseURL}/operations/integrations`);
  await expect(page.getByRole('heading', { name: 'Integrations' })).toBeVisible();
  const outbox = page.getByRole('region', { name: 'Action outbox' });
  await expect(outbox).toBeVisible();
  const actionRow = outbox.locator('tr').filter({ hasText: action.actionId });
  await expect(actionRow).toContainText('failed');
  await expect(actionRow.getByRole('button', { name: 'Retry' })).toBeVisible();
  const receipts = page.getByRole('region', { name: 'Inbound receipts' });
  await expect(receipts).toContainText(/rejected/i);
  const connections = page.getByRole('region', {
    name: 'Integration connections',
  });
  await expect(connections).toContainText(connection.name);
  await expect(connections).toContainText('disabled');
  await expect(connections.getByRole('button', { name: 'Enable' })).toBeVisible();
});
