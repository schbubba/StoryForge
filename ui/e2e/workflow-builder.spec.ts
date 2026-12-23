import fs from 'node:fs';
import { expect, test } from './support/harness';
import { signIn } from './support/auth';
import { getJson, postJson } from './support/browser-api';

test('workflow builder authors, tests, exports, publishes, imports and deletes a draft', async ({
  page,
  harness,
}, testInfo) => {
  await signIn(page, harness);
  const suffix = Date.now().toString(36);
  const workflowId = `e2e-text-${suffix}`;
  const workflowName = `E2E text workflow ${suffix}`;
  const project = await postJson<{ projectId: string; name: string }>(
    page,
    '/api/projects',
    { name: `Builder project ${suffix}`, description: 'Created for the builder draft test.' },
  );

  await page.goto(`${harness.network.baseURL}/workflow-builder`);
  await expect(
    page.getByRole('heading', { name: 'Workflow builder' }),
  ).toBeVisible();
  await expect(page.getByLabel('Starter template')).toHaveValue('text-generation');
  await page.getByRole('button', { name: 'Create draft' }).click();
  await expect(
    page.getByRole('heading', { name: 'Text generation workflow' }),
  ).toBeVisible();

  await page.locator('#builder-wf-id').fill(workflowId);
  await page.locator('#builder-wf-name').fill(workflowName);
  await page
    .locator('#builder-wf-description')
    .fill('Browser E2E workflow created from the text-generation starter.');

  await page.getByRole('button', { name: 'Save draft' }).click();
  await expect(page.getByText('Draft saved.', { exact: true })).toBeVisible();
  const draftsAfterSave = await getJson<Array<{ draftId: string; id: string }>>(
    page,
    '/api/workflow-builder/drafts',
  );
  const savedDraftId = draftsAfterSave.find((item) => item.id === workflowId)?.draftId;
  expect(savedDraftId).toBeTruthy();

  await page.getByRole('button', { name: 'Validate', exact: true }).click();
  await expect(page.getByText('Validation passed', { exact: false }).first()).toBeVisible();
  await expect(page.getByText('The draft can be published.', { exact: false }).first()).toBeVisible();

  // Draft test run: select the project and supply typed test input.
  await page.getByLabel('Project').last().selectOption(project.projectId);
  await page
    .locator('#builder-test-input-brief')
    .fill(JSON.stringify({ topic: 'Browser E2E', details: 'Deterministic mock run' }));
  await page.getByRole('button', { name: 'Start draft test run' }).click();
  await expect(page.getByText(/Draft test run started for/)).toBeVisible();
  const testRunLink = page.getByRole('link', { name: /Open test run/i }).first();
  const testRunHref = await testRunLink.getAttribute('href');
  expect(testRunHref).toMatch(/^\/runs\//);
  const testRunId = testRunHref!.split('/').pop()!;
  await expect
    .poll(async () => (await getJson<{ status: string }>(page, `/api/runs/${testRunId}`)).status)
    .toBe('succeeded');
  await testRunLink.click();
  await expect(page).toHaveURL(new RegExp(`/runs/${testRunId}$`));
  await expect(page.getByRole('heading', { name: 'Run details' })).toBeVisible();
  await expect(page.getByRole('region', { name: 'Run details' })).toContainText('Succeeded');
  await page.goto(
    `${harness.network.baseURL}/workflow-builder?draft=${encodeURIComponent(savedDraftId!)}`,
  );
  await expect(page.locator('#builder-wf-id')).toHaveValue(workflowId);

  // Export the draft, then re-import the exported archive.
  const draftDownloadPromise = page.waitForEvent('download');
  await page.getByRole('button', { name: 'Export zip' }).click();
  const draftDownload = await draftDownloadPromise;
  const exportedPath = testInfo.outputPath('exported-draft.zip');
  await draftDownload.saveAs(exportedPath);
  expect(fs.statSync(exportedPath).size).toBeGreaterThan(0);
  expect(draftDownload.suggestedFilename()).toMatch(/\.zip$/);

  await page.getByLabel('Workflow package zip archive').setInputFiles({
    name: 'broken.zip',
    mimeType: 'application/zip',
    buffer: Buffer.from('this is not a zip archive'),
  });
  await page.getByRole('button', { name: 'Import as draft' }).click();
  await expect(page.getByRole('alert').first()).toContainText(
    /archive|zip|package/i,
  );
  await expect(page.locator('#builder-wf-id')).toHaveValue(workflowId);

  await page.getByLabel('Workflow package zip archive').setInputFiles({
    name: `exported-${suffix}.zip`,
    mimeType: 'application/zip',
    buffer: fs.readFileSync(exportedPath),
  });
  await page.getByRole('button', { name: 'Import as draft' }).click();
  await expect(page.getByText(/Imported .* as a draft/i)).toBeVisible();
  let draftsAfterImport: Array<{ draftId: string; id: string }> = [];
  await expect
    .poll(async () => {
      draftsAfterImport = await getJson<Array<{ draftId: string; id: string }>>(
        page,
        '/api/workflow-builder/drafts',
      );
      return draftsAfterImport.filter((item) => item.id === workflowId).length;
    })
    .toBe(2);
  const importedDraftId = draftsAfterImport.find(
    (item) => item.draftId !== savedDraftId,
  )?.draftId;
  expect(importedDraftId).toBeTruthy();

  // An unsaved edit is guarded when switching drafts, and Cancel keeps the edit.
  await page.locator('#builder-wf-name').fill(`${workflowName} unsaved`);
  await page.locator('.builder-draft-list button:not([aria-current="true"])').click();
  const discardDialog = page.getByRole('dialog', {
    name: 'Discard unsaved changes?',
  });
  await expect(discardDialog).toBeVisible();
  await discardDialog.getByRole('button', { name: 'Cancel' }).click();
  await expect(discardDialog).toBeHidden();
  await expect(page.locator('#builder-wf-name')).toHaveValue(
    `${workflowName} unsaved`,
  );

  // Publish and inspect the immutable version; later draft deletion must not remove it.
  await page.getByRole('button', { name: 'Publish version' }).click();
  await expect(
    page.getByText(new RegExp(`Published ${workflowId}@1\\.0\\.0`)).first(),
  ).toBeVisible();
  await page.getByRole('button', { name: 'Refresh versions' }).click();
  const versionsSection = page.getByRole('region', { name: 'Published versions' });
  await expect(
    versionsSection.getByText(new RegExp(`${workflowId}@1\\.0\\.0`)),
  ).toBeVisible();
  await versionsSection.getByRole('button', { name: 'View version' }).click();
  await expect(versionsSection.getByText('Package path', { exact: true })).toBeVisible();
  const versionDownloadPromise = page.waitForEvent('download');
  await versionsSection.getByRole('button', { name: 'Export version' }).click();
  const versionDownload = await versionDownloadPromise;
  expect(versionDownload.suggestedFilename()).toMatch(/\.zip$/);
  const published = await getJson<{ id: string; version: string }>(
    page,
    `/api/workflows/${workflowId}/1.0.0`,
  );
  expect(published.id).toBe(workflowId);

  await page.getByRole('button', { name: 'Delete draft' }).click();
  const deleteDialog = page.getByRole('dialog', { name: 'Delete draft?' });
  await expect(deleteDialog).toBeVisible();
  await deleteDialog.getByRole('button', { name: 'Delete draft' }).click();
  await expect(
    page.getByText('Draft deleted. Published workflow versions are unchanged.'),
  ).toBeVisible();
  await expect
    .poll(async () => {
      const drafts = await getJson<Array<{ draftId: string }>>(
        page,
        '/api/workflow-builder/drafts',
      );
      return drafts.some((item) => item.draftId === importedDraftId);
    })
    .toBe(false);
  const versionsAfterDelete = await getJson<Array<{ id: string; version: string }>>(
    page,
    `/api/workflow-builder/versions/${workflowId}`,
  );
  expect(
    versionsAfterDelete.some((item) => item.id === workflowId && item.version === '1.0.0'),
  ).toBe(true);
});

test('workflow builder copies a v1 package, reports invalid blank validation, and deletes drafts', async ({
  page,
  harness,
}) => {
  await signIn(page, harness);
  await page.goto(`${harness.network.baseURL}/workflow-builder`);
  await expect(
    page.getByRole('heading', { name: 'Workflow builder' }),
  ).toBeVisible();

  await page.getByLabel('Or copy a published package').selectOption('example-story@1.0.0');
  await page.getByRole('button', { name: 'Create draft' }).click();
  await expect(
    page.getByRole('heading', { name: 'Example story pipeline' }),
  ).toBeVisible();
  await expect(page.getByLabel('Workflow schema')).toHaveValue('storyforge.workflow/v1');
  await expect(page.getByText(/Schema v1 does not allow/)).toHaveCount(0);

  await page.getByRole('button', { name: 'Validate', exact: true }).click();
  await expect(page.getByText('Validation passed', { exact: false }).first()).toBeVisible();

  const copiedId = await page.locator('#builder-wf-id').inputValue();
  expect(copiedId).toBe('example-story');
  const copies = await getJson<Array<{ name: string; id: string }>>(
    page,
    '/api/workflow-builder/drafts',
  );
  expect(copies.some((item) => item.id === copiedId)).toBe(true);

  await page.getByRole('button', { name: 'Delete draft' }).click();
  const copyDialog = page.getByRole('dialog', { name: 'Delete draft?' });
  await copyDialog.getByRole('button', { name: 'Delete draft' }).click();
  await expect(
    page.getByText('Draft deleted. Published workflow versions are unchanged.'),
  ).toBeVisible();

  await page.getByLabel('Or copy a published package').selectOption('');
  await page.getByLabel('Starter template').selectOption('blank');
  await page.getByRole('button', { name: 'Create draft' }).click();
  await expect(
    page.getByRole('heading', { name: 'Untitled workflow' }),
  ).toBeVisible();
  await page.getByRole('button', { name: 'Validate', exact: true }).click();
  await expect(page.getByText('Validation failed', { exact: false }).first()).toBeVisible();
});
