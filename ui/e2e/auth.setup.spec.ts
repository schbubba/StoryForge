import { expect, test } from './support/harness';
import { signOut } from './support/auth';
import { TEST_OWNER_NAME, TEST_OWNER_PASSWORD } from './support/harness';

test('first-run setup creates the local owner and opens the empty catalog', async ({
  page,
  harness,
}) => {
  await page.goto(`${harness.local.baseURL}/setup`);
  await expect(
    page.getByRole('heading', { name: 'First setup' }),
  ).toBeVisible();
  await expect(page.getByLabel('Owner name')).toHaveValue('owner');

  await page.getByLabel('Setup token').fill(harness.local.setupToken);
  await page
    .getByLabel('Password (12 or more characters)')
    .fill('Local first-run password 2026');
  await page.getByRole('button', { name: 'Create the owner' }).click();

  await expect(page.getByRole('status')).toContainText('--mode network');
  await page.goto(`${harness.local.baseURL}/`);
  await expect(
    page.getByRole('navigation', { name: 'Primary navigation' }),
  ).toBeVisible();
  await expect(page.getByRole('heading', { name: 'Workflows' })).toBeVisible();
  await expect(
    page.getByRole('button', { name: /Example story pipeline/i }),
  ).toBeVisible();
});

test('Network mode signs in, reloads the session, rejects a wrong password and signs out', async ({
  page,
  harness,
}) => {
  await page.goto(`${harness.network.baseURL}/`);
  await expect(
    page.getByRole('heading', { name: 'StoryForge', exact: true }),
  ).toBeVisible();
  await expect(page.getByText('StoryForge 1.0.0', { exact: false })).toBeVisible();

  await page.getByLabel('Owner name').fill(TEST_OWNER_NAME);
  await page.getByLabel('Password', { exact: true }).fill('wrong password value');
  await page.getByRole('button', { name: 'Sign in' }).click();
  await expect(page.getByRole('alert')).toContainText(
    'The name or password is wrong.',
  );
  await expect(page.getByLabel('Owner name')).toHaveValue(TEST_OWNER_NAME);

  await page.getByLabel('Password', { exact: true }).fill(TEST_OWNER_PASSWORD);
  await page.getByRole('button', { name: 'Sign in' }).click();
  await expect(
    page.getByRole('navigation', { name: 'Primary navigation' }),
  ).toBeVisible();

  await page.reload();
  await expect(
    page.getByRole('navigation', { name: 'Primary navigation' }),
  ).toBeVisible();
  await expect(page.getByRole('heading', { name: 'Workflows' })).toBeVisible();

  await signOut(page);
  await page.reload();
  await expect(page.getByRole('button', { name: 'Sign in' })).toBeVisible();
});

