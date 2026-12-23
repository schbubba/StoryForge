import { createHash } from 'node:crypto';
import type { Locator, Page } from '@playwright/test';
import { expect, test } from './support/harness';
import { signIn } from './support/auth';
import { getJson, postJson } from './support/browser-api';

type ApiServiceIdentity = {
  serviceIdentityId: string;
  name: string;
  description?: string | null;
  status: string;
  roles: string[];
  tokens: Array<{
    tokenId: string;
    prefix: string;
    scopes: string[];
    revokedAt?: string | null;
  }>;
};

async function findIdentity(
  page: Page,
  name: string,
): Promise<ApiServiceIdentity> {
  const list = await getJson<ApiServiceIdentity[]>(
    page,
    '/api/organizations/org_local/service-identities',
  );
  const found = list.find((item) => item.name === name);
  expect(found, `service identity ${name} should exist`).toBeDefined();
  return found!;
}

async function readTokenAndDismiss(
  panel: Locator,
  auditEventType?: string,
): Promise<{
  tokenLength: number;
  fingerprint: string;
  text: string;
  leaks: { url: boolean; body: boolean; storage: boolean; audit: boolean };
}> {
  let token = '';
  let text = '';
  try {
    await panel.waitFor({ state: 'visible' });
    token = (await panel.locator('code.secret-value').innerText()).trim();
    const visibleText = await panel.innerText();
    text = token ? visibleText.replaceAll(token, '[redacted]') : visibleText;
  } finally {
    const dismiss = panel.getByRole('button', { name: 'Dismiss token' });
    if (await dismiss.isVisible().catch(() => false)) {
      await dismiss.click();
    }
    await expect(panel).toHaveCount(0);
  }
  const page = panel.page();
  let audit = false;
  if (auditEventType) {
    const events = await getJson<{ items: unknown[] }>(
      page,
      `/api/audit/events?eventType=${auditEventType}`,
    );
    audit = JSON.stringify(events).includes(token);
  }
  const body = await page
    .locator('body')
    .innerText()
    .catch(() => '');
  const storage = await page.evaluate(() =>
    JSON.stringify({
      local: { ...localStorage },
      session: { ...sessionStorage },
    }),
  );
  return {
    tokenLength: token.length,
    fingerprint: createHash('sha256').update(token).digest('hex'),
    text,
    leaks: {
      url: page.url().includes(token),
      body: body.includes(token),
      storage: storage.includes(token),
      audit,
    },
  };
}

test('service identity create, token reveal, edits, project roles, rotate and revoke work from Organizations', async ({
  page,
  harness,
}) => {
  await signIn(page, harness);
  const suffix = Date.now().toString(36);
  const agentName = `E2E Agent ${suffix}`;
  const identityName = `E2E Runner ${suffix}`;
  const projectName = `E2E SI project ${suffix}`;

  const project = await postJson<{ projectId: string }>(page, '/api/projects', {
    name: projectName,
  });
  await postJson(page, '/api/organizations/org_local/agents', {
    name: agentName,
    description: 'Agent for the service identity routing check.',
    instructions: 'Use this agent for browser E2E routing checks.',
    roles: ['viewer'],
    tokenName: 'e2e-agent-token',
  });

  await page
    .getByRole('link', { name: 'Organizations', exact: true })
    .click();
  await expect(
    page.getByRole('heading', { name: 'Organizations', exact: true }),
  ).toBeVisible();

  const section = page.getByRole('region', {
    name: 'Service identities',
    exact: true,
  });
  await expect(section).toBeVisible();

  // An agent-linked identity is read-only here and routes to the Agents section.
  await expect(
    section.getByText('Status: active — Managed by agent', { exact: true }),
  ).toBeVisible();
  await expect(
    section.getByRole('button', {
      name: `Select service identity ${agentName}`,
      exact: true,
    }),
  ).toHaveCount(0);
  await expect(
    section.getByText('This service identity belongs to agent', {
      exact: false,
    }),
  ).toBeVisible();
  await section
    .getByRole('link', { name: 'Open the Agents section', exact: true })
    .last()
    .click();
  await expect(page).toHaveURL(/#agents$/);
  await expect(
    page.getByRole('region', { name: 'Agents', exact: true }),
  ).toBeVisible();
  await expect(
    page.getByRole('heading', { name: 'Agents', exact: true }),
  ).toBeFocused();
  await expect(page.locator('#agents')).toBeInViewport();

  // Create an independent identity with organization role and token scopes.
  await section
    .getByLabel('New service identity name', { exact: true })
    .fill(identityName);
  await section
    .getByLabel('New service identity description', { exact: true })
    .fill('Created by the browser E2E suite.');
  const createRoles = section.getByRole('group', {
    name: 'New service identity organization roles',
    exact: true,
  });
  await createRoles.getByLabel('viewer', { exact: true }).check();
  const createScopes = section.getByRole('group', {
    name: 'New token scopes',
    exact: true,
  });
  await createScopes.getByLabel('approve', { exact: true }).check();
  await section
    .getByRole('button', { name: 'Create service identity', exact: true })
    .click();
  const tokenPanel = section.locator('.one-time-token');
  const initialResult = await readTokenAndDismiss(
    tokenPanel,
    'service_identity.created',
  );
  await expect(
    section.getByText('Service identity created.', { exact: true }),
  ).toBeVisible();
  expect(initialResult.text).toContain('Copy this token now. It is shown once.');
  expect(initialResult.text).toContain('read, run, approve');
  expect(initialResult.tokenLength).toBeGreaterThan(10);
  expect(initialResult.leaks).toEqual({
    url: false,
    body: false,
    storage: false,
    audit: false,
  });
  await expect(tokenPanel).toHaveCount(0);

  const createdIdentity = await findIdentity(page, identityName);
  const identityId = createdIdentity.serviceIdentityId;
  expect(createdIdentity.status).toBe('active');
  expect(createdIdentity.description).toBe('Created by the browser E2E suite.');
  expect(createdIdentity.roles).toEqual(['viewer']);
  expect(createdIdentity.tokens).toHaveLength(1);
  expect(createdIdentity.tokens[0].scopes).toEqual(
    expect.arrayContaining(['read', 'run', 'approve']),
  );
  const initialPrefix = createdIdentity.tokens[0].prefix;

  // Edit profile and organization roles.
  await section
    .getByRole('textbox', {
      name: 'Service identity description',
      exact: true,
    })
    .fill('Updated by the browser E2E suite.');
  await section
    .getByRole('button', { name: 'Save service identity', exact: true })
    .click();
  await expect(
    section.getByText('Service identity saved.', { exact: true }),
  ).toBeVisible();
  const editedIdentity = await findIdentity(page, identityName);
  expect(editedIdentity.description).toBe('Updated by the browser E2E suite.');

  const editRoles = section.getByRole('group', {
    name: 'Service identity organization roles',
    exact: true,
  });
  await editRoles.getByLabel('contributor', { exact: true }).check();
  await section
    .getByRole('button', { name: 'Save roles', exact: true })
    .click();
  await expect(
    section.getByText('Service identity roles saved.', { exact: true }),
  ).toBeVisible();
  const roleUpdatedIdentity = await findIdentity(page, identityName);
  expect(roleUpdatedIdentity.roles).toContain('contributor');

  // Assign a project role.
  const projectSelect = section.getByRole('combobox', {
    name: 'Project',
    exact: true,
  });
  await expect(section.getByRole('option', { name: projectName })).toBeAttached();
  await projectSelect.selectOption(project.projectId);
  const projectRoles = section.getByRole('group', {
    name: 'Project roles',
    exact: true,
  });
  await expect(projectRoles).toBeVisible();
  await projectRoles.getByLabel('viewer', { exact: true }).check();
  await section
    .getByRole('button', { name: 'Save project roles', exact: true })
    .click();
  await expect(
    section.getByText('Project roles saved.', { exact: true }),
  ).toBeVisible();
  const projectMembers = await getJson<{
    members: Array<{ principalId: string; roles: string[] }>;
  }>(page, `/api/projects/${project.projectId}/members`);
  const projectMember = projectMembers.members.find(
    (member) => member.principalId === identityId,
  );
  expect(projectMember?.roles).toContain('viewer');

  // Rotate the token and reveal the replacement once.
  await section
    .getByRole('button', { name: 'Rotate token', exact: true })
    .click();
  const rotatedResult = await readTokenAndDismiss(
    tokenPanel,
    'service_identity.token.rotated',
  );
  await expect(
    section.getByText('Service identity token rotated.', { exact: true }),
  ).toBeVisible();
  expect(rotatedResult.tokenLength).toBeGreaterThan(10);
  expect(rotatedResult.fingerprint).not.toBe(initialResult.fingerprint);
  expect(rotatedResult.leaks).toEqual({
    url: false,
    body: false,
    storage: false,
    audit: false,
  });
  await expect(tokenPanel).toHaveCount(0);
  const rotatedIdentity = await findIdentity(page, identityName);
  const activeToken = rotatedIdentity.tokens.find((token) => !token.revokedAt);
  expect(activeToken?.prefix).not.toBe(initialPrefix);
  expect(activeToken?.scopes).toEqual(
    expect.arrayContaining(['read', 'run', 'approve']),
  );

  // Revoke after confirmation; the identity stays visible for audit but is read-only.
  await section
    .getByRole('button', { name: 'Revoke service identity', exact: true })
    .click();
  const dialog = page.getByRole('dialog');
  await expect(dialog).toContainText('also revokes all of its tokens immediately');
  await dialog
    .getByRole('button', { name: 'Yes, revoke service identity', exact: true })
    .click();
  await expect(
    section.getByText('Service identity revoked.', { exact: true }),
  ).toBeVisible();
  await expect(
    section.getByText('Revoked service identities cannot be changed.', {
      exact: true,
    }),
  ).toBeVisible();
  const revokedIdentity = await findIdentity(page, identityName);
  expect(revokedIdentity.status).toBe('revoked');
  expect(revokedIdentity.tokens.every((token) => token.revokedAt != null)).toBe(
    true,
  );
});
