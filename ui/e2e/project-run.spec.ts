import { expect, test } from './support/harness';
import { signIn } from './support/auth';
import { getJson } from './support/browser-api';

test('project upload, approval run, artifact review and export gate work end to end', async ({
  page,
  harness,
}) => {
  await signIn(page, harness);
  const suffix = Date.now().toString(36);
  const projectName = `E2E project ${suffix}`;

  await page.getByRole('link', { name: 'Projects', exact: true }).click();
  await expect(page.getByRole('heading', { name: 'Projects' })).toBeVisible();
  await page.getByLabel('Name', { exact: true }).fill(projectName);
  await page
    .getByLabel('Description', { exact: true })
    .fill('Browser E2E project for upload, runs, approvals and export.');
  await page.getByRole('button', { name: 'Create project' }).click();
  await page.getByRole('link', { name: projectName }).click();
  await expect(page).toHaveURL(/\/projects\/[^/]+$/);
  const projectId = page.url().split('/').pop()!;
  await expect(page.getByRole('heading', { name: projectName })).toBeVisible();

  // A rejected upload shows an actionable error and leaves the project usable.
  const uploadsSection = page.getByRole('region', {
    name: 'Uploads',
    exact: true,
  });
  await uploadsSection.scrollIntoViewIfNeeded();
  await uploadsSection.getByLabel('Choose file').setInputFiles({
    name: 'blocked.exe',
    mimeType: 'application/octet-stream',
    buffer: Buffer.from('not allowed'),
  });
  await uploadsSection.getByRole('button', { name: 'Upload file' }).click();
  await expect(uploadsSection.getByRole('alert')).toContainText(
    /file type is not supported/i,
  );

  const uploadName = `brief-${suffix}.txt`;
  await uploadsSection.getByLabel('Choose file').setInputFiles({
    name: uploadName,
    mimeType: 'text/plain',
    buffer: Buffer.from('Client onboarding brief for the browser test.'),
  });
  await uploadsSection.getByRole('button', { name: 'Upload file' }).click();
  await expect(
    uploadsSection.getByRole('status').filter({ hasText: 'Uploaded' }),
  ).toContainText(uploadName);
  await expect(page.getByText(uploadName).first()).toBeVisible();

  // Start the test approval workflow from the catalog and submit a typed input.
  await page.getByRole('navigation', { name: 'Primary navigation' })
    .getByRole('link', { name: 'Workflows', exact: true })
    .click();
  await expect(page.getByRole('heading', { name: 'Workflows' })).toBeVisible();
  await page.getByRole('button', { name: /E2E approval workflow/i }).click();
  await expect(
    page.getByRole('heading', { name: 'E2E approval workflow' }),
  ).toBeVisible();
  await page.getByLabel('Project').selectOption(projectId);

  // Required input validation failure is visible before a run starts.
  await page.getByRole('button', { name: 'Start run' }).click();
  await expect(page.getByRole('alert').first()).toContainText(/topic|required/i);

  await page.locator('#workflow-input-brief-topic').fill('Browser approval flow');
  await page.getByRole('button', { name: 'Start run' }).click();
  await expect(page).toHaveURL(/\/runs\/[^/]+$/);
  const runId = page.url().split('/').pop()!;
  await expect(page.getByRole('heading', { name: 'Approval needed' })).toBeVisible();
  await expect(page.getByText('Approve the draft before completion?')).toBeVisible();

  await page.getByLabel('Note (optional)').fill('Approved by browser E2E.');
  await page.getByRole('button', { name: 'Approve', exact: true }).click();
  await expect
    .poll(async () => (await getJson<{ status: string }>(page, `/api/runs/${runId}`)).status)
    .toBe('succeeded');
  await page.reload();
  await expect(page.getByRole('region', { name: 'Run details' })).toContainText('Succeeded');

  // Return to the project: export is gated until an artifact version is approved.
  await page.goto(`${harness.network.baseURL}/projects/${projectId}`);
  await expect(page.getByRole('heading', { name: projectName })).toBeVisible();
  const exportSection = page.getByRole('region', {
    name: 'Export',
    exact: true,
  });
  await expect(
    exportSection.getByRole('heading', {
      name: 'Export blocked by the review gate',
    }),
  ).toBeVisible();
  await expect(
    exportSection.getByText(/has no decision/i).first(),
  ).toBeVisible();

  await page.locator('#project-artifacts').scrollIntoViewIfNeeded();
  const artifactsSection = page.getByRole('region', {
    name: 'Artifacts',
    exact: true,
  });
  const versionButtons = artifactsSection.getByRole('button', {
    name: 'Version 1',
    exact: true,
  });
  await expect(versionButtons.first()).toBeVisible();
  const versionCount = await versionButtons.count();
  expect(versionCount).toBeGreaterThanOrEqual(1);
  const detail = page.getByRole('region', { name: 'Artifact detail' });
  for (let index = 0; index < versionCount; index += 1) {
    await artifactsSection
      .getByRole('button', { name: 'Version 1', exact: true })
      .nth(index)
      .click();
    await expect(detail).toBeVisible();
    await expect(detail.getByText('Review, ratings and revisions')).toBeVisible();
    const approveRadio = detail.getByLabel('Approve', { exact: true });
    if ((await approveRadio.count()) === 0) {
      continue;
    }
    await approveRadio.check();
    await detail
      .getByLabel('Decision note (optional)')
      .fill('Reviewed in browser E2E.');
    await detail.getByRole('button', { name: 'Record decision' }).click();
    const approveDialog = page.getByRole('dialog', {
      name: 'Approve artifact version?',
    });
    await expect(approveDialog).toBeVisible();
    await approveDialog.getByRole('button', { name: 'Approve artifact' }).click();
    await expect(approveDialog).toBeHidden();
  }

  await expect(
    exportSection.getByRole('button', { name: 'Export project' }),
  ).toBeVisible();
  await exportSection.getByRole('button', { name: 'Export project' }).click();
  await expect(exportSection.getByRole('heading', { name: 'Export completed' })).toBeVisible();
  await expect(exportSection.getByRole('link', { name: 'Download export' })).toBeVisible();

  // Project run history reflects the completed run.
  await page.locator('#project-runs').scrollIntoViewIfNeeded();
  const runsSection = page.locator('#project-runs').locator('..');
  await expect(runsSection.getByRole('link', { name: runId })).toBeVisible();
  await expect(runsSection.getByText('Succeeded').first()).toBeVisible();
});
