import AxeBuilder from '@axe-core/playwright';
import type { Page } from '@playwright/test';
import { expect, test } from './support/harness';
import { signIn } from './support/auth';
import { idempotencyKey, postJson } from './support/browser-api';

type Violation = {
  id: string;
  impact?: string | null;
  help: string;
  nodes: Array<{ target: string[]; failureSummary?: string }>;
};

async function scan(page: Page, label: string): Promise<string[]> {
  const results = await new AxeBuilder({ page })
    .withTags(['wcag2a', 'wcag2aa', 'wcag21a', 'wcag21aa', 'wcag22aa'])
    .analyze();
  const blocking = (results.violations as Violation[]).filter(
    (violation) =>
      violation.impact === 'serious' || violation.impact === 'critical',
  );

  return blocking.map((violation) => {
    const nodes = violation.nodes
      .slice(0, 4)
      .map((node) => `${node.target.join(' ')} (${node.failureSummary ?? ''})`)
      .join(' | ');
    return `${label}: [${violation.impact}] ${violation.id} - ${violation.help} :: ${nodes}`;
  });
}

async function waitForPage(page: Page, heading: string | RegExp): Promise<void> {
  await expect(
    page.getByRole('heading', { level: 1, name: heading }).first(),
  ).toBeVisible();
  // Allow page data requests to settle before the scan.
  await page.waitForTimeout(400);
}

async function startApprovalRun(
  page: Page,
  base: string,
  projectId: string,
): Promise<string> {
  await page.goto(`${base}/`);
  await waitForPage(page, 'Workflows');
  await page.getByRole('button', { name: /E2E approval workflow/i }).click();
  await expect(
    page.getByRole('heading', { level: 2, name: /E2E approval workflow/i }),
  ).toBeVisible();
  await page.getByLabel('Project').selectOption(projectId);
  await page
    .locator('#workflow-input-brief-topic')
    .fill('Accessibility approval flow');
  await page.getByRole('button', { name: 'Start run' }).click();
  await expect(page).toHaveURL(/\/runs\/[^/]+$/);
  const runId = page.url().split('/').pop()!;
  await expect(page.getByRole('heading', { name: 'Approval needed' })).toBeVisible();
  return runId;
}

async function scanPages(
  page: Page,
  base: string,
  runId: string,
): Promise<string[]> {
  const findings: string[] = [];

  await page.goto(`${base}/`);
  await waitForPage(page, 'Workflows');
  findings.push(...(await scan(page, 'workflows catalog')));

  await page.getByRole('button', { name: /E2E approval workflow/i }).click();
  await expect(
    page.getByRole('heading', { level: 2, name: /E2E approval workflow/i }),
  ).toBeVisible();
  await page.waitForTimeout(250);
  findings.push(...(await scan(page, 'workflow detail')));

  await page.goto(`${base}/workflow-builder`);
  await waitForPage(page, 'Workflow builder');
  findings.push(...(await scan(page, 'workflow builder')));

  await page.getByRole('button', { name: 'Create draft' }).click();
  const deleteDraftButton = page.getByRole('button', { name: 'Delete draft' });
  await expect(deleteDraftButton).toBeVisible();
  await deleteDraftButton.click();
  const deleteDialog = page.getByRole('dialog', { name: 'Delete draft?' });
  await expect(deleteDialog).toBeVisible();
  findings.push(...(await scan(page, 'workflow builder delete dialog')));
  await deleteDialog.getByRole('button', { name: 'Cancel' }).click();
  await expect(deleteDialog).toBeHidden();
  // Remove the scan draft so later specs start with a clean draft list.
  await deleteDraftButton.click();
  const confirmDeleteDialog = page.getByRole('dialog', { name: 'Delete draft?' });
  await expect(confirmDeleteDialog).toBeVisible();
  await confirmDeleteDialog.getByRole('button', { name: 'Delete draft' }).click();
  await expect(confirmDeleteDialog).toBeHidden();

  await page.goto(`${base}/projects`);
  await waitForPage(page, 'Projects');
  findings.push(...(await scan(page, 'projects list')));

  await page.goto(`${base}/runs`);
  await waitForPage(page, 'Runs');
  findings.push(...(await scan(page, 'runs list')));

  await page.goto(`${base}/runs/${encodeURIComponent(runId)}`);
  await expect(page.getByRole('heading', { name: 'Run details' })).toBeVisible();
  await page.waitForTimeout(400);
  findings.push(...(await scan(page, 'run detail')));

  await page.goto(`${base}/approvals`);
  await waitForPage(page, 'Approvals');
  const pendingApproval = page.locator('.approval-select').first();
  if ((await pendingApproval.count()) > 0) {
    await pendingApproval.click();
    await page.waitForTimeout(250);
  }
  findings.push(...(await scan(page, 'approvals inbox')));

  await page.goto(`${base}/operations`);
  await waitForPage(page, 'Operations today');
  findings.push(...(await scan(page, 'operations today')));

  await page.goto(`${base}/organizations`);
  await waitForPage(page, 'Organizations');
  findings.push(...(await scan(page, 'organizations')));

  await page.goto(`${base}/settings`);
  await waitForPage(page, 'Settings');
  await expect(
    page.getByRole('heading', { name: 'Partial host backups' }),
  ).toBeVisible();
  findings.push(...(await scan(page, 'settings')));
  return findings;
}

test('key pages have no serious or critical WCAG 2.2 AA violations in light and dark themes', async ({
  page,
  harness,
}) => {
  await signIn(page, harness);
  const project = await postJson<{ projectId: string }>(page, '/api/projects', {
    name: 'Accessibility project',
    description: 'Fixture used for accessibility scans.',
  });
  await postJson(
    page,
    '/api/operations/definition-samples/import',
    { sampleKey: 'professional-services', version: 'v1' },
    idempotencyKey('a11y-import-sample'),
  );
  const party = await postJson<{ partyId: string }>(
    page,
    '/api/operations/parties',
    { displayName: 'Accessibility client', kind: 'organization' },
    idempotencyKey('a11y-party'),
  );
  await postJson(
    page,
    '/api/operations',
    {
      operationTypeKey: 'engagement',
      title: 'Accessibility engagement',
      priority: 'high',
      partyId: party.partyId,
      fields: {
        engagement_summary: 'Accessibility scan fixture',
        service_line: 'advisory',
      },
    },
    idempotencyKey('a11y-operation'),
  );

  const runId = await startApprovalRun(
    page,
    harness.network.baseURL,
    project.projectId,
  );

  const findings: string[] = [];
  await page.emulateMedia({ colorScheme: 'light' });
  findings.push(
    ...(await scanPages(page, harness.network.baseURL, runId)),
  );

  await page.goto(`${harness.network.baseURL}/projects/${project.projectId}`);
  await waitForPage(page, 'Accessibility project');
  findings.push(...(await scan(page, 'project detail (light)')));

  await page.emulateMedia({ colorScheme: 'dark' });
  findings.push(...(await scanPages(page, harness.network.baseURL, runId)));
  await page.goto(`${harness.network.baseURL}/projects/${project.projectId}`);
  await waitForPage(page, 'Accessibility project');
  findings.push(...(await scan(page, 'project detail (dark)')));

  expect(findings, findings.join('\n')).toEqual([]);
});

test('keyboard focus, dialogs and form errors are accessible', async ({
  page,
  harness,
}) => {
  await signIn(page, harness);
  const suffix = Date.now().toString(36);
  const organizationName = `Accessibility org ${suffix}`;
  const created = await postJson<{ organizationId: string; name: string }>(
    page,
    '/api/organizations',
    { name: organizationName, description: 'Dialog accessibility check.' },
  );
  expect(created.organizationId).toBeTruthy();

  await page.goto(`${harness.network.baseURL}/organizations`);
  await waitForPage(page, 'Organizations');

  // The skip link is the first tab stop and moves focus to the main content.
  await page.evaluate(() => {
    (document.activeElement as HTMLElement | null)?.blur();
  });
  await page.keyboard.press('Tab');
  const skipLink = page.getByRole('link', { name: 'Skip to main content' });
  await expect(skipLink).toBeFocused();
  await page.keyboard.press('Enter');
  await expect(page.locator('#main-content')).toBeFocused();

  // A confirmation dialog is labelled, traps focus and returns focus on Escape.
  const disableButton = page.getByRole('button', {
    name: 'Disable organization',
    exact: true,
  });
  await expect(disableButton).toBeVisible();
  await disableButton.focus();
  await page.keyboard.press('Enter');
  const dialog = page.getByRole('dialog', {
    name: `Disable ${organizationName}?`,
  });
  await expect(dialog).toBeVisible();
  await expect(dialog).toHaveAttribute('aria-modal', 'true');
  expect(
    await dialog.evaluate((element) => element.contains(document.activeElement)),
  ).toBe(true);

  const dialogFindings = await scan(page, 'organization confirmation dialog');
  expect(dialogFindings, dialogFindings.join('\n')).toEqual([]);

  await page.keyboard.press('Escape');
  await expect(dialog).toBeHidden();
  await expect(disableButton).toBeFocused();

  // A required field surfaces its error through an accessible alert.
  const project = await postJson<{ projectId: string }>(page, '/api/projects', {
    name: `Accessibility form project ${suffix}`,
  });
  await page.goto(`${harness.network.baseURL}/`);
  await waitForPage(page, 'Workflows');
  await page.getByRole('button', { name: /E2E approval workflow/i }).click();
  await expect(
    page.getByRole('heading', { level: 2, name: /E2E approval workflow/i }),
  ).toBeVisible();
  await page.getByLabel('Project').selectOption(project.projectId);
  await page.getByRole('button', { name: 'Start run' }).click();
  await expect(page.getByRole('alert').first()).toContainText(/topic|required/i);

  // Focus-visible outline is present on keyboard focus.
  await page.keyboard.press('Tab');
  await expect
    .poll(async () =>
      page.evaluate(() => {
        const active = document.activeElement as HTMLElement | null;
        if (!active) {
          return 'missing';
        }
        const style = getComputedStyle(active);
        return `${style.outlineStyle}:${style.outlineWidth}`;
      }),
    )
    .not.toBe('none:0px');

  // Reduced-motion preference is honoured by the stylesheet.
  await page.emulateMedia({ reducedMotion: 'reduce' });
  await expect
    .poll(async () =>
      page.evaluate(() => {
        const button = document.querySelector('button');
        return button
          ? getComputedStyle(button).transitionDuration
          : 'missing';
      }),
    )
    .toBe('0s');
});

test('key pages do not overflow horizontally at mobile, tablet and desktop widths', async ({
  page,
  harness,
}) => {
  await signIn(page, harness);
  const routes: Array<{ path: string; heading: string }> = [
    { path: '/', heading: 'Workflows' },
    { path: '/workflow-builder', heading: 'Workflow builder' },
    { path: '/projects', heading: 'Projects' },
    { path: '/runs', heading: 'Runs' },
    { path: '/approvals', heading: 'Approvals' },
    { path: '/operations', heading: 'Operations today' },
    { path: '/organizations', heading: 'Organizations' },
    { path: '/settings', heading: 'Settings' },
  ];
  const failures: string[] = [];
  for (const width of [320, 360, 768, 1280]) {
    await page.setViewportSize({ width, height: 900 });
    for (const route of routes) {
      await page.goto(`${harness.network.baseURL}${route.path}`);
      await waitForPage(page, route.heading);
      const overflow = await page.evaluate(() => ({
        scrollWidth: document.documentElement.scrollWidth,
        innerWidth: window.innerWidth,
      }));
      if (overflow.scrollWidth > overflow.innerWidth + 1) {
        failures.push(
          `${route.path} at ${width}px: scrollWidth ${overflow.scrollWidth} > ${overflow.innerWidth}`,
        );
      }
    }
  }
  expect(failures, failures.join('\n')).toEqual([]);
});
