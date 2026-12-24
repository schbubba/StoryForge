import { expect, type Page } from '@playwright/test';
import {
  TEST_OWNER_NAME,
  TEST_OWNER_PASSWORD,
  type E2eHarness,
} from './harness';

export async function signInAt(
  page: Page,
  baseURL: string,
  password = TEST_OWNER_PASSWORD,
  loginName = TEST_OWNER_NAME,
): Promise<void> {
  await page.goto(`${baseURL}/`);
  await page.getByLabel('Owner name').fill(loginName);
  await page.getByLabel('Password', { exact: true }).fill(password);
  await page.getByRole('button', { name: 'Sign in' }).click();
  await expect(
    page.getByRole('navigation', { name: 'Primary navigation' }),
  ).toBeVisible();
}

export async function signIn(
  page: Page,
  harness: E2eHarness,
  password = TEST_OWNER_PASSWORD,
  loginName = TEST_OWNER_NAME,
): Promise<void> {
  await signInAt(page, harness.network.baseURL, password, loginName);
}

export async function signOut(page: Page): Promise<void> {
  await page.getByRole('link', { name: 'Settings' }).click();
  await page.getByRole('button', { name: 'Sign out' }).click();
  await expect(page.getByRole('button', { name: 'Sign in' })).toBeVisible();
}
