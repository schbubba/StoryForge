import { expect, test } from './support/harness';
import { signIn } from './support/auth';
import { apiRequest, getJson, postJson } from './support/browser-api';

test('organization setup checklist, member invite/create, switching and lifecycle confirmations work', async ({
  page,
  browser,
  harness,
}) => {
  await signIn(page, harness);
  const suffix = Date.now().toString(36);
  const organizationName = `E2E organization ${suffix}`;
  const inviteLogin = `invite-${suffix}`;
  const memberLogin = `member-${suffix}`;
  const memberDisplayName = `E2E Member ${suffix}`;

  // Invite an existing local user from another organization so the invitation target exists.
  await postJson(
    page,
    '/api/organizations/org_local/users',
    {
      displayName: `E2E Invitee ${suffix}`,
      loginName: inviteLogin,
      password: 'Invitee password 2026',
      roles: ['viewer'],
    },
    `create-invitee-${suffix}`,
  );

  await page.getByRole('link', { name: 'Organizations', exact: true }).click();
  await expect(
    page.getByRole('heading', { name: 'Organizations', exact: true }),
  ).toBeVisible();

  await page.getByLabel('Organization name').fill(organizationName);
  await page
    .getByLabel('Description', { exact: true })
    .fill('Organization created by the browser E2E suite.');
  await page.getByRole('button', { name: 'Create organization' }).click();
  await expect(
    page.getByText('Organization created. It is now the active organization.'),
  ).toBeVisible();

  const createdOrganization = await expect
    .poll(async () => {
      const list = await getJson<
        Array<{ organizationId: string; name: string; status: string }>
      >(page, '/api/organizations');
      return list.find((item) => item.name === organizationName) ?? null;
    })
    .not.toBeNull()
    .then(async () => {
      const list = await getJson<
        Array<{ organizationId: string; name: string; status: string }>
      >(page, '/api/organizations');
      return list.find((item) => item.name === organizationName)!;
    });
  expect(createdOrganization.status).toBe('active');

  await expect(page.getByRole('heading', { name: 'Organization profile' })).toBeVisible();
  const checklist = page.getByRole('region', {
    name: 'Organization setup',
    exact: true,
  });
  await expect(checklist).toBeVisible();
  await expect(checklist.getByText('The profile description is set.')).toBeVisible();
  await expect(
    checklist.getByRole('link', { name: 'Open organization profile' }),
  ).toHaveAttribute('href', '#profile-heading');
  await expect(
    checklist.getByText('Invite a teammate or create a local user for the organization.'),
  ).toBeVisible();
  await expect(
    checklist.getByRole('link', { name: 'Open Settings' }),
  ).toHaveAttribute('href', '/settings');
  await expect(
    checklist.getByRole('link', { name: 'Open Workflows' }),
  ).toHaveAttribute('href', '/');

  await checklist.getByRole('button', { name: 'Dismiss checklist' }).click();
  await expect(
    page.getByText('The setup checklist is hidden for this organization.'),
  ).toBeVisible();
  await page.getByRole('button', { name: 'Show onboarding checklist' }).click();
  await expect(checklist.getByRole('button', { name: 'Dismiss checklist' })).toBeVisible();

  // Invite a member and create a local user with the member form.
  await page.getByLabel('Invite login name').fill(inviteLogin);
  await page.getByRole('button', { name: 'Invite member' }).click();
  await expect(page.getByText('Invitation created.')).toBeVisible();
  const invitationsSection = page.getByRole('region', {
    name: 'Member invitations',
    exact: true,
  });
  await expect(invitationsSection.getByText(new RegExp(`${inviteLogin}.*pending`))).toBeVisible();

  await page.getByLabel('Display name', { exact: true }).fill(memberDisplayName);
  await page.getByLabel('Login name', { exact: true }).fill(memberLogin);
  await page.getByLabel('Password', { exact: true }).fill('Member password 2026');
  await page.getByLabel('New user role').selectOption('viewer');
  await page.getByRole('button', { name: 'Create local user' }).click();
  await expect
    .poll(async () => {
      const result = await getJson<{
        members: Array<{ loginName?: string | null }>;
      }>(page, `/api/organizations/${createdOrganization.organizationId}/members`);
      return result.members.some((member) => member.loginName === memberLogin);
    })
    .toBe(true);
  const membersSection = page.getByRole('region', {
    name: 'Members and roles',
    exact: true,
  });
  await expect(membersSection.getByText(memberDisplayName)).toBeVisible();

  // Ownership transfer confirmation can be cancelled without changing the owner.
  const originalOwner = await getJson<{ ownerUserId: string }>(
    page,
    `/api/organizations/${createdOrganization.organizationId}`,
  );
  const ownershipSection = page.getByRole('region', {
    name: 'Transfer ownership',
    exact: true,
  });
  const ownershipSelects = ownershipSection.locator('select');
  await ownershipSelects.nth(0).selectOption({ label: memberDisplayName });
  await ownershipSelects.nth(1).selectOption('viewer');
  await ownershipSection
    .getByRole('button', { name: 'Transfer ownership' })
    .click();
  const transferDialog = page.getByRole('dialog', {
    name: `Transfer ownership of ${organizationName}?`,
  });
  await expect(transferDialog).toContainText(
    `${memberDisplayName} becomes the organization owner`,
  );
  await expect(transferDialog).toContainText(
    'The current owner gets the role “viewer”.',
  );
  await transferDialog.getByRole('button', { name: 'Cancel' }).click();
  await expect(transferDialog).toBeHidden();
  await expect
    .poll(async () => {
      const current = await getJson<{ ownerUserId: string }>(
        page,
        `/api/organizations/${createdOrganization.organizationId}`,
      );
      return current.ownerUserId;
    })
    .toBe(originalOwner.ownerUserId);

  // Switch to the local organization and back using the active organization action.
  const organizationsSection = page.getByRole('region', {
    name: 'Your organizations',
    exact: true,
  });
  const localRow = organizationsSection
    .locator('li')
    .filter({ hasText: 'Local organization' });
  await localRow.getByRole('button', { name: 'Make active' }).click();
  await expect(
    page.getByText('Active organization changed to Local organization.'),
  ).toBeVisible();
  const newRow = organizationsSection
    .locator('li')
    .filter({ hasText: organizationName });
  await newRow.getByRole('button', { name: 'Make active' }).click();
  await expect(
    page.getByText(`Active organization changed to ${organizationName}.`),
  ).toBeVisible();

  // Lifecycle confirmation: cancel, disable, enable and remove.
  await page.getByRole('button', { name: 'Disable organization' }).click();
  let dialog = page.getByRole('dialog', {
    name: `Disable ${organizationName}?`,
  });
  await expect(dialog).toBeVisible();
  await expect(dialog).toContainText('Members will lose access to this organization');
  await expect(dialog).toContainText('Projects, workflows, runs, artifacts, invitations');
  await dialog.getByRole('button', { name: 'Cancel' }).click();
  await expect(dialog).toBeHidden();

  await page.getByRole('button', { name: 'Disable organization' }).click();
  dialog = page.getByRole('dialog', { name: `Disable ${organizationName}?` });
  await dialog.getByRole('button', { name: 'Disable organization' }).click();
  await expect(page.getByText('Organization disabled.')).toBeVisible();
  await expect(
    page.getByText('Organization disabled', { exact: true }),
  ).toBeVisible();
  await expect
    .poll(async () => {
      const list = await getJson<Array<{ organizationId: string; status: string }>>(
        page,
        '/api/organizations',
      );
      return list.find((item) => item.organizationId === createdOrganization.organizationId)
        ?.status;
    })
    .toBe('disabled');

  await page.getByRole('button', { name: 'Enable organization' }).click();
  dialog = page.getByRole('dialog', { name: `Enable ${organizationName}?` });
  await expect(dialog).toContainText('Members regain access with their existing roles');
  await dialog.getByRole('button', { name: 'Enable organization' }).click();
  await expect(page.getByText('Organization enabled.')).toBeVisible();

  // A non-owner member confirms leave and loses access to the organization.
  const memberContext = await browser.newContext({ ignoreHTTPSErrors: true });
  const memberPage = await memberContext.newPage();
  await signIn(
    memberPage,
    harness,
    'Member password 2026',
    memberLogin,
  );
  const memberOrganizations = await getJson<
    Array<{ organizationId: string; isActive?: boolean }>
  >(memberPage, '/api/organizations');
  if (
    !memberOrganizations.some(
      (item) =>
        item.organizationId === createdOrganization.organizationId &&
        item.isActive,
    )
  ) {
    await apiRequest(
      memberPage,
      '/api/organizations/active',
      'PUT',
      { organizationId: createdOrganization.organizationId },
    );
  }
  await memberPage.goto(`${harness.network.baseURL}/organizations`);
  await expect(
    memberPage.getByRole('heading', { name: 'Organizations', exact: true }),
  ).toBeVisible();
  const leaveButton = memberPage.getByRole('button', {
    name: 'Leave organization',
  });
  await expect(leaveButton).toBeVisible();
  await leaveButton.click();
  let leaveDialog = memberPage.getByRole('dialog', {
    name: `Leave ${organizationName}?`,
  });
  await expect(leaveDialog).toContainText(
    'You will lose access to this organization',
  );
  await leaveDialog.getByRole('button', { name: 'Cancel' }).click();
  await expect(leaveDialog).toBeHidden();
  await leaveButton.click();
  leaveDialog = memberPage.getByRole('dialog', {
    name: `Leave ${organizationName}?`,
  });
  await leaveDialog
    .getByRole('button', { name: 'Leave organization' })
    .click();
  await expect(
    memberPage.getByText(`You left ${organizationName}.`),
  ).toBeVisible();
  await expect
    .poll(async () => {
      const result = await getJson<{
        members: Array<{ loginName?: string | null }>;
      }>(
        page,
        `/api/organizations/${createdOrganization.organizationId}/members`,
      );
      return result.members.some((member) => member.loginName === memberLogin);
    })
    .toBe(false);
  await memberContext.close();

  await page.getByRole('button', { name: 'Remove organization' }).click();
  dialog = page.getByRole('dialog', { name: `Remove ${organizationName}?` });
  await expect(dialog).toContainText('cannot be undone from this page');
  await expect(dialog).toContainText('Ownership of projects and work assigned to members');
  await dialog.getByRole('button', { name: 'Remove organization' }).click();
  await expect(page.getByText('Organization removed.')).toBeVisible();
  await expect
    .poll(async () => {
      const list = await getJson<Array<{ organizationId: string }>>(
        page,
        '/api/organizations',
      );
      return list.some((item) => item.organizationId === createdOrganization.organizationId);
    })
    .toBe(false);
  await expect(page.getByLabel('Active organization')).toHaveValue('org_local');
});
