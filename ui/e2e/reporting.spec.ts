import { expect, test } from './support/harness';
import { signIn } from './support/auth';
import {
  getJson,
  idempotencyKey,
  postJson,
} from './support/browser-api';
import { expectAxePass } from './support/a11y';

type GenerationRow = {
  generationId: string;
  reportKey: string;
  state: string;
  outputContentUrl?: string | null;
};

test('reporting templates, definitions, project preview, generation download, lineage and comparison work end to end', async ({
  page,
  harness,
}) => {
  await signIn(page, harness);
  const suffix = Date.now().toString(36);
  const templateKey = `e2e-template-${suffix}`;
  const reportKey = `e2e-report-${suffix}`;
  const projectName = `E2E reporting project ${suffix}`;
  const base = harness.network.baseURL;

  await postJson(
    page,
    '/api/operations/definition-samples/import',
    { sampleKey: 'professional-services', version: 'v1' },
    idempotencyKey('reporting-import-sample'),
  );
  const party = await postJson<{ partyId: string }>(
    page,
    '/api/operations/parties',
    { displayName: `E2E Reporting Client ${suffix}`, kind: 'organization' },
    idempotencyKey('reporting-party'),
  );
  await postJson(
    page,
    '/api/operations',
    {
      operationTypeKey: 'engagement',
      title: `E2E Reporting Operation ${suffix}`,
      priority: 'high',
      partyId: party.partyId,
      fields: {
        engagement_summary: 'Reporting browser E2E fixture',
        service_line: 'advisory',
      },
    },
    idempotencyKey('reporting-operation'),
  );
  const project = await postJson<{ projectId: string }>(
    page,
    '/api/projects',
    { name: projectName, description: 'Reporting browser E2E project.' },
    idempotencyKey('reporting-project'),
  );

  await page.goto(`${base}/reporting`);
  await expect(
    page.getByRole('heading', { level: 1, name: 'Reports' }),
  ).toBeVisible();
  const definitionsSection = page
    .getByRole('heading', { name: 'Report definitions' })
    .locator('..');
  const templatesSection = page
    .getByRole('heading', { name: 'Report templates' })
    .locator('..');

  // Template draft, publication, new version, archive and version selection.
  await templatesSection.getByRole('button', { name: 'New template' }).click();
  await page.getByLabel('Template key').fill(templateKey);
  await page.getByLabel('Title', { exact: true }).fill(`E2E template ${suffix}`);
  await page.getByRole('button', { name: 'Create draft' }).click();
  await expect(
    templatesSection.getByRole('heading', {
      name: `Edit ${templateKey} v1 (Draft)`,
    }),
  ).toBeVisible();
  await templatesSection
    .getByLabel('Header text (optional)')
    .fill(`E2E header ${suffix}`);
  await templatesSection.getByRole('button', { name: 'Save draft' }).click();
  await expect(
    page.getByText(`Saved draft ${templateKey} v1.`),
  ).toBeVisible();
  await templatesSection.getByRole('button', { name: 'Publish version' }).click();
  const publishTemplateDialog = page.getByRole('dialog', {
    name: 'Publish template version',
  });
  await expect(publishTemplateDialog).toBeVisible();
  await publishTemplateDialog.getByRole('button', { name: 'Publish' }).click();
  await expect(
    page.getByText(`Published ${templateKey} v1 (Published).`),
  ).toBeVisible();
  await templatesSection
    .getByRole('button', { name: 'New draft version from v1' })
    .click();
  await expect(
    templatesSection.getByRole('heading', {
      name: `New draft from ${templateKey} v1`,
    }),
  ).toBeVisible();
  await templatesSection
    .getByLabel('Footer text (optional)')
    .fill(`E2E footer ${suffix}`);
  await templatesSection
    .getByRole('button', { name: 'Save new draft version' })
    .click();
  await expect(
    page.getByText(`Saved draft ${templateKey} v2.`),
  ).toBeVisible();
  await templatesSection.getByRole('button', { name: 'Publish version' }).click();
  const publishTemplateV2 = page.getByRole('dialog', {
    name: 'Publish template version',
  });
  await publishTemplateV2.getByRole('button', { name: 'Publish' }).click();
  await expect(
    page.getByText(`Published ${templateKey} v2 (Published).`),
  ).toBeVisible();
  await templatesSection.getByRole('button', { name: 'Archive version' }).click();
  const archiveTemplateDialog = page.getByRole('dialog', {
    name: 'Archive template version',
  });
  await archiveTemplateDialog.getByRole('button', { name: 'Archive' }).click();
  await expect(
    page.getByText(`Archived ${templateKey} v2 (Archived).`),
  ).toBeVisible();
  await templatesSection.getByRole('button', { name: 'View v1' }).click();
  await expect(
    templatesSection.getByRole('heading', {
      name: `Edit ${templateKey} v1 (Published)`,
    }),
  ).toBeVisible();

  // Definition draft with catalog binding and field controls, then publish.
  await definitionsSection.getByRole('button', { name: 'New definition' }).click();
  await page.getByLabel('Report key').fill(reportKey);
  await definitionsSection
    .getByLabel('Title', { exact: true })
    .fill(`E2E report ${suffix}`);
  await definitionsSection.getByLabel('Scope').selectOption('project');
  await definitionsSection
    .getByLabel('Pinned template version')
    .selectOption(`${templateKey}:1`);
  await definitionsSection.getByLabel('Format').selectOption('xlsx');
  await definitionsSection.getByRole('button', { name: 'Create draft' }).click();
  await expect(
    definitionsSection.getByRole('heading', {
      name: `Edit ${reportKey} v1 (Draft)`,
    }),
  ).toBeVisible();
  await definitionsSection.getByRole('button', { name: 'Add binding' }).click();
  await definitionsSection.getByRole('button', { name: 'Add block' }).click();
  const blocks = definitionsSection.locator('.report-builder-section');
  await expect(blocks).toHaveCount(2);
  const tableBlock = blocks.nth(1);
  await tableBlock.getByLabel('Block kind').selectOption('table');
  await tableBlock.getByLabel('Block title').fill('Summary');
  await tableBlock.getByLabel('Binding').selectOption('binding_1');
  await tableBlock.getByRole('checkbox', { name: /Key \(key\)/ }).check();
  await expectAxePass(page, 'reporting page with draft definition');
  await definitionsSection.getByRole('button', { name: 'Save draft' }).click();
  await expect(
    page.getByText(`Saved draft ${reportKey} v1.`),
  ).toBeVisible();
  await definitionsSection.getByRole('button', { name: 'Publish version' }).click();
  const publishDefinitionDialog = page.getByRole('dialog', {
    name: 'Publish definition version',
  });
  await publishDefinitionDialog.getByRole('button', { name: 'Publish' }).click();
  await expect(
    page.getByText(`Published ${reportKey} v1 (Published).`),
  ).toBeVisible();

  // Project reporting: template override, preview, generation, download and lineage.
  await page.goto(`${base}/projects/${project.projectId}`);
  await expect(
    page.getByRole('heading', { level: 1, name: projectName }),
  ).toBeVisible();
  await page
    .getByRole('navigation', { name: 'Project sections' })
    .getByRole('link', { name: 'Reports' })
    .click();
  await expect(
    page.getByRole('heading', { name: 'Project template' }),
  ).toBeVisible();
  await page
    .getByLabel('Published organization template')
    .selectOption(`${templateKey}:1`);
  await page.getByRole('button', { name: 'Save project template' }).click();
  await expect(
    page.getByText(`Project template set to ${templateKey} v1.`),
  ).toBeVisible();

  await page
    .getByLabel('Published definition')
    .selectOption(`${reportKey}:1`);
  await page.getByRole('button', { name: 'Preview allowed data' }).click();
  await expect(
    page.getByRole('heading', { name: 'Allowed data preview' }),
  ).toBeVisible();
  await expect(
    page.getByText(
      'Preview data is bounded and redacts sensitive fields. It is not a generated document.',
    ),
  ).toBeVisible();
  await expectAxePass(page, 'project reporting preview');

  await page.getByRole('button', { name: 'Start generation' }).click();
  await expect(page.getByText(/Generation .* queued \(XLSX\)\./)).toBeVisible();
  const firstGeneration = await expect
    .poll(async () => {
      const rows = await getJson<GenerationRow[]>(
        page,
        `/api/projects/${project.projectId}/reporting/generations?limit=50`,
      );
      return (
        rows.find((row) => row.reportKey === reportKey && row.state === 'completed') ??
        null
      );
    })
    .not.toBeNull()
    .then(async () => {
      const rows = await getJson<GenerationRow[]>(
        page,
        `/api/projects/${project.projectId}/reporting/generations?limit=50`,
      );
      return rows.find(
        (row) => row.reportKey === reportKey && row.state === 'completed',
      )!;
    });
  const row = page.locator('tbody tr').filter({ hasText: firstGeneration.generationId });
  await expect(row).toBeVisible();
  const downloadLink = row.getByRole('link', { name: 'Download XLSX' });
  await expect(downloadLink).toHaveAttribute(
    'href',
    `/api/projects/${project.projectId}/reporting/generations/${firstGeneration.generationId}/download`,
  );
  const [download] = await Promise.all([
    page.waitForEvent('download'),
    downloadLink.click(),
  ]);
  expect(download.suggestedFilename()).toMatch(/\.xlsx$/);

  await row.getByRole('button', { name: 'View details' }).click();
  const detail = page.getByRole('region', { name: /Generation details/ });
  await expect(detail).toBeVisible();
  await expect(detail.getByText('Output SHA-256')).toBeVisible();
  await expect(detail.getByRole('heading', { name: 'Source lineage' })).toBeVisible();
  await expect(detail.getByText(/binding binding_1/)).toBeVisible();

  // A second generation enables version comparison.
  await page.getByRole('button', { name: 'Start generation' }).click();
  const secondGenerationId = await expect
    .poll(async () => {
      const rows = await getJson<GenerationRow[]>(
        page,
        `/api/projects/${project.projectId}/reporting/generations?limit=50`,
      );
      const completed = rows.filter(
        (row) => row.reportKey === reportKey && row.state === 'completed',
      );
      return completed.length >= 2 ? completed[0].generationId : '';
    })
    .not.toBe('')
    .then(async () => {
      const rows = await getJson<GenerationRow[]>(
        page,
        `/api/projects/${project.projectId}/reporting/generations?limit=50`,
      );
      return rows.find(
        (row) => row.reportKey === reportKey && row.state === 'completed',
      )!.generationId;
    });
  await page.getByLabel('Compare baseline').selectOption(firstGeneration.generationId);
  await page.getByLabel('Compare target').selectOption(secondGenerationId);
  const comparison = page.getByRole('table', {
    name: 'Report generation comparison',
  });
  await expect(comparison).toBeVisible();
  await expect(
    comparison.getByRole('rowheader', { name: 'Report version' }).locator('..'),
  ).toContainText(`${reportKey} v1`);
});
