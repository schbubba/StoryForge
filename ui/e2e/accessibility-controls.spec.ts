import {
  expect,
  settingsTest as test,
  TEST_OWNER_PASSWORD,
} from './support/harness';
import { signInAt } from './support/auth';
import { apiRequest, getJson } from './support/browser-api';
import {
  expectAxePass,
  expectConfirmationDialog,
  expectKeyboardActivation,
  expectNoOverflowAt200PercentZoom,
  waitForPage,
} from './support/a11y';

test('sign-in validation, focus order and layout are accessible in light and dark themes', async ({
  page,
  settingsHarness,
}) => {
  const base = settingsHarness.baseURL;
  await page.goto(`${base}/`);
  await expect(
    page.getByRole('heading', { level: 1, name: 'StoryForge', exact: true }),
  ).toBeVisible();
  await expect(page.getByRole('region', { name: 'Host' })).toBeVisible();
  await page.waitForTimeout(400);

  await expectAxePass(page, 'sign-in page (light)');
  await page.emulateMedia({ colorScheme: 'dark' });
  await expectAxePass(page, 'sign-in page (dark)');
  await page.emulateMedia({ colorScheme: 'light' });

  await page.evaluate(() => {
    (document.activeElement as HTMLElement | null)?.blur();
  });
  await page.keyboard.press('Tab');
  await expect(page.getByLabel('Owner name')).toBeFocused();
  await page.keyboard.press('Tab');
  const password = page.getByLabel('Password', { exact: true });
  await expect(password).toBeFocused();
  await page.keyboard.press('Tab');
  await expect(page.getByRole('button', { name: 'Sign in' })).toBeFocused();

  await password.focus();
  await page.keyboard.press('Enter');
  const alert = page.getByRole('alert');
  await expect(alert).toContainText('Enter the password.');
  await expectAxePass(page, 'sign-in required password alert');
  await expectNoOverflowAt200PercentZoom(page, 'sign-in page');

  await password.fill('wrong password value');
  await page.keyboard.press('Enter');
  await expect(alert).toContainText('The name or password is wrong.');

  await password.fill(TEST_OWNER_PASSWORD);
  await page.keyboard.press('Enter');
  await expect(
    page.getByRole('navigation', { name: 'Primary navigation' }),
  ).toBeVisible();
});

test('settings password, API token and device controls are accessible by keyboard and axe', async ({
  page,
  browser,
  settingsHarness,
}) => {
  const base = settingsHarness.baseURL;
  await signInAt(page, base);
  await page.goto(`${base}/settings`);
  await waitForPage(page, 'Settings');

  const providersSection = page.getByRole('region', { name: 'Providers' });
  await expect(providersSection.getByRole('article').first()).toBeVisible();
  const connectionsSection = page.getByRole('region', { name: 'Connections' });
  await expect(
    connectionsSection.getByText('Installation default').first(),
  ).toBeVisible();

  await expectAxePass(page, 'settings page with all panels (light)');
  await page.emulateMedia({ colorScheme: 'dark' });
  await expectAxePass(page, 'settings page with all panels (dark)');
  await page.emulateMedia({ colorScheme: 'light' });
  await expectNoOverflowAt200PercentZoom(page, 'settings page');

  // Change password: required and length alerts, then change and restore.
  const passwordSection = page.getByRole('region', {
    name: 'Change password',
  });
  const changePassword = passwordSection.getByRole('button', {
    name: 'Change password',
  });
  await expectKeyboardActivation(page, changePassword);
  await expect(passwordSection.getByRole('alert')).toContainText(
    'Enter your current password.',
  );
  await expectAxePass(page, 'password validation alert');
  await passwordSection
    .getByLabel('Current password')
    .fill(TEST_OWNER_PASSWORD);
  await passwordSection
    .getByLabel('New password (12 or more characters)')
    .fill('short');
  await passwordSection
    .getByLabel('Confirm new password')
    .fill('short');
  await expectKeyboardActivation(page, changePassword);
  await expect(passwordSection.getByRole('alert')).toContainText(
    'The new password must be at least 12 characters.',
  );
  const temporaryPassword = 'Temporary accessibility password 2026';
  let passwordChanged = false;
  try {
    await passwordSection
      .getByLabel('New password (12 or more characters)')
      .fill(temporaryPassword);
    await passwordSection
      .getByLabel('Confirm new password')
      .fill(temporaryPassword);
    await expectKeyboardActivation(page, changePassword);
    await expect(
      passwordSection
        .getByRole('status')
        .filter({ hasText: 'Password changed.' }),
    ).toBeVisible();
    passwordChanged = true;
  } finally {
    // Restore the owner password even if an assertion above fails, so later
    // tests in the shared worker can still sign in. Cleared fields also show
    // the change succeeded when the status assertion did not get that far.
    const currentValue = await passwordSection
      .getByLabel('Current password')
      .inputValue();
    if (passwordChanged || currentValue === '') {
      await passwordSection
        .getByLabel('Current password')
        .fill(temporaryPassword);
      await passwordSection
        .getByLabel('New password (12 or more characters)')
        .fill(TEST_OWNER_PASSWORD);
      await passwordSection
        .getByLabel('Confirm new password')
        .fill(TEST_OWNER_PASSWORD);
      await expectKeyboardActivation(page, changePassword);
      await expect(
        passwordSection
          .getByRole('status')
          .filter({ hasText: 'Password changed.' }),
      ).toBeVisible();
      await expect(passwordSection.getByLabel('Current password')).toHaveValue(
        '',
      );
    }
  }

  // API tokens: validation alerts, one-time token, checkbox keyboard use and
  // the revoke confirmation dialog.
  const tokensSection = page.getByRole('region', { name: 'API tokens' });
  const createToken = tokensSection.getByRole('button', {
    name: 'Create API token',
  });
  await expectKeyboardActivation(page, createToken);
  await expect(tokensSection.getByRole('alert')).toContainText(
    'Enter a token name.',
  );
  await expectAxePass(page, 'API token validation alert');
  const tokenName = `Accessibility token ${Date.now().toString(36)}`;
  await tokensSection.getByLabel('Token name').fill(tokenName);
  const expiresInput = tokensSection.getByLabel(
    'Expires in days (optional, default 90)',
  );
  await expiresInput.fill('0');
  await expectKeyboardActivation(page, createToken);
  await expect(tokensSection.getByRole('alert')).toContainText(
    'Token expiry must be between 1 and 3650 days.',
  );
  await expiresInput.fill('');

  const runScope = tokensSection.getByLabel('Start and cancel runs');
  await runScope.focus();
  await page.keyboard.press('Space');
  await expect(runScope).toBeChecked();
  const approveScope = tokensSection.getByLabel('Approve runs and revisions');
  await approveScope.focus();
  await page.keyboard.press('Space');
  await expect(approveScope).toBeChecked();
  const adminScope = tokensSection.getByLabel('Admin access to the host');
  await adminScope.focus();
  await page.keyboard.press('Space');
  await expect(adminScope).toBeChecked();
  await expect(runScope).toBeChecked();
  await expect(approveScope).toBeChecked();
  await expect(runScope).toBeDisabled();
  await expect(approveScope).toBeDisabled();
  await page.keyboard.press('Space');
  await expect(adminScope).not.toBeChecked();
  await expect(runScope).toBeEnabled();

  await expectKeyboardActivation(page, createToken);
  const tokenPanel = tokensSection.locator('.one-time-token');
  await expect(tokenPanel).toBeVisible();
  await expect(tokenPanel).toContainText(
    'Copy this token now. It is shown once.',
  );
  await expectAxePass(page, 'API token one-time panel');
  await expectKeyboardActivation(
    page,
    tokenPanel.getByRole('button', { name: 'Dismiss token' }),
  );
  await expect(tokenPanel).toHaveCount(0);

  const revokeToken = tokensSection.getByRole('button', {
    name: `Revoke token ${tokenName}`,
  });
  await expectConfirmationDialog(page, {
    opener: revokeToken,
    dialogName: 'Revoke API token',
    confirmName: 'Revoke token',
    scanLabel: 'revoke API token dialog',
  });
  await expect(
    tokensSection
      .getByRole('status')
      .filter({ hasText: `Token ${tokenName} revoked.` }),
  ).toBeVisible();

  // Device access: scopes, pairing panel and device revoke dialog.
  const devicesSection = page.getByRole('region', { name: 'Devices' });
  const runDevice = devicesSection.getByLabel('Run workflows');
  await runDevice.focus();
  await page.keyboard.press('Space');
  await expect(runDevice).not.toBeChecked();
  await page.keyboard.press('Space');
  await expect(runDevice).toBeChecked();
  const approveDevice = devicesSection.getByLabel('Approve runs');
  await approveDevice.focus();
  await page.keyboard.press('Space');
  await expect(approveDevice).toBeChecked();
  await page.keyboard.press('Space');
  await expect(approveDevice).not.toBeChecked();
  const adminDevice = devicesSection.getByLabel('Admin access');
  await adminDevice.focus();
  await page.keyboard.press('Space');
  await expect(adminDevice).toBeChecked();
  await expect(runDevice).toBeChecked();
  await expect(approveDevice).toBeChecked();
  await expect(runDevice).toBeDisabled();
  await page.keyboard.press('Space');
  await expect(adminDevice).not.toBeChecked();
  await expect(runDevice).toBeEnabled();

  const pairButton = devicesSection.getByRole('button', {
    name: 'Pair a device',
  });
  await expect(pairButton).toBeEnabled();
  await expectKeyboardActivation(page, pairButton);
  const pairing = devicesSection.locator('.pairing');
  await expect(pairing).toBeVisible();
  await expect(
    pairing.getByRole('img', { name: 'Pairing QR code' }),
  ).toBeVisible();
  await expect(pairing).toContainText('Fingerprint');
  await expectAxePass(page, 'device pairing panel');
  await expectNoOverflowAt200PercentZoom(page, 'device pairing panel');

  const grant = await apiRequest<{
    code: string;
    fingerprint: string;
    url: string;
  }>(page, '/api/auth/pairing-codes', 'POST', {
    scopes: ['read', 'run'],
    deviceName: 'Accessibility tablet',
  });
  const deviceContext = await browser.newContext({ ignoreHTTPSErrors: true });
  try {
    const pairResponse = await deviceContext.request.post(grant.url, {
      form: {
        code: grant.code,
        deviceName: 'Accessibility tablet',
        fingerprint: grant.fingerprint,
      },
      maxRedirects: 0,
    });
    expect(pairResponse.status()).toBe(302);
  } finally {
    await deviceContext.close();
  }

  await page.reload();
  await waitForPage(page, 'Settings');
  const deviceRow = devicesSection
    .locator('li')
    .filter({ hasText: 'Accessibility tablet' });
  await expect(deviceRow).toContainText('read, run');
  const revokeDevice = deviceRow.getByRole('button', { name: 'Revoke' });
  await expectConfirmationDialog(page, {
    opener: revokeDevice,
    dialogName: 'Revoke device',
    confirmName: 'Revoke device',
    scanLabel: 'revoke device dialog',
  });
  await expect(deviceRow).toContainText('revoked');
});

test('provider and connection controls are accessible by keyboard and axe', async ({
  page,
  settingsHarness,
}) => {
  const base = settingsHarness.baseURL;
  await signInAt(page, base);
  await page.goto(`${base}/settings`);
  await waitForPage(page, 'Settings');

  const providersSection = page.getByRole('region', { name: 'Providers' });
  const anthropic = providersSection.getByRole('article', {
    name: 'anthropic',
    exact: true,
  });
  await expect(anthropic).toBeVisible();
  const connectionsSection = page.getByRole('region', { name: 'Connections' });
  await expect(
    connectionsSection.getByRole('article').filter({
      hasText: 'Installation default',
    }),
  ).not.toHaveCount(0);

  await expectAxePass(page, 'providers and connections panels (light)');
  await page.emulateMedia({ colorScheme: 'dark' });
  await expectAxePass(page, 'providers and connections panels (dark)');
  await page.emulateMedia({ colorScheme: 'light' });
  await expectNoOverflowAt200PercentZoom(
    page,
    'providers and connections panels',
  );

  // Provider credential validation, save, remove dialog and endpoint saves.
  const saveProviderKey = anthropic.getByRole('button', {
    name: 'Save API key for anthropic',
  });
  await expectKeyboardActivation(page, saveProviderKey);
  await expect(providersSection.getByRole('alert')).toContainText(
    'Enter an API key for anthropic to save.',
  );
  await expectAxePass(page, 'provider credential validation alert');
  const providerKey = anthropic.getByLabel('New API key for anthropic');
  await providerKey.fill('sk-test-accessibility-key');
  let releaseSave: (() => void) | undefined;
  const saveGate = new Promise<void>((resolve) => {
    releaseSave = resolve;
  });
  const credentialRoute =
    '**/api/settings/providers/anthropic/credential';
  const holdCredential = async (route: { continue: () => Promise<void> }) => {
    await saveGate;
    await route.continue();
  };
  await page.route(credentialRoute, holdCredential);
  await providerKey.press('Enter');
  const savingKey = anthropic.getByRole('button', {
    name: 'Saving… API key for anthropic',
  });
  await expect(savingKey).toBeVisible();
  await expect(savingKey).toHaveText('Saving…');
  await expectAxePass(page, 'provider key saving state');
  releaseSave?.();
  await expect(
    providersSection
      .getByRole('status')
      .filter({ hasText: 'API key saved for anthropic.' }),
  ).toBeVisible();
  await page.unroute(credentialRoute, holdCredential);
  await expect(
    anthropic.getByText('API key set', { exact: true }),
  ).toBeVisible();
  await expect(
    anthropic.getByText('Source: managed', { exact: true }),
  ).toBeVisible();

  const removeProviderKey = anthropic.getByRole('button', {
    name: 'Remove API key for anthropic',
  });
  await expect(removeProviderKey).toBeEnabled();
  await expectConfirmationDialog(page, {
    opener: removeProviderKey,
    dialogName: 'Remove managed API key',
    confirmName: 'Remove API key',
    scanLabel: 'remove managed API key dialog',
  });
  await expect(
    providersSection
      .getByRole('status')
      .filter({ hasText: 'Managed API key removed for anthropic.' }),
  ).toBeVisible();
  await expect(
    anthropic.getByText('API key not set', { exact: true }),
  ).toBeVisible();

  const saveEndpoint = anthropic.getByRole('button', {
    name: 'Save endpoint for anthropic',
  });
  await expectKeyboardActivation(page, saveEndpoint);
  await expect(providersSection.getByRole('alert')).toContainText(
    'Enter an endpoint URL to save.',
  );
  const endpointInput = anthropic.getByLabel(
    'Endpoint URL for anthropic (optional)',
  );
  await endpointInput.fill('not-a-url');
  await expectKeyboardActivation(page, saveEndpoint);
  await expect(providersSection.getByRole('alert')).toContainText(
    'baseUrl must be an absolute http or https URL.',
  );
  await endpointInput.fill(settingsHarness.runtimeUrl);
  await expectKeyboardActivation(page, saveEndpoint);
  await expect(
    providersSection
      .getByRole('status')
      .filter({ hasText: 'Endpoint saved for anthropic.' }),
  ).toBeVisible();

  // Connection creation, credential save and remove dialog.
  const connectionLabel = `Accessibility connection ${Date.now().toString(36)}`;
  const createConnection = connectionsSection.getByRole('button', {
    name: 'Create connection',
  });
  await expectKeyboardActivation(page, createConnection);
  await expect(connectionsSection.getByRole('alert')).toContainText(
    'Enter a service kind and label.',
  );
  await expectAxePass(page, 'connection validation alert');
  await connectionsSection.getByLabel('Service kind').fill('inference:openai');
  await connectionsSection
    .getByLabel('Label', { exact: true })
    .fill(connectionLabel);
  await connectionsSection
    .getByLabel('Account label')
    .fill('Accessibility account');
  await expectKeyboardActivation(page, createConnection);
  await expect(
    connectionsSection
      .getByRole('status')
      .filter({
        hasText: `Connection ${connectionLabel} created. Set its credential before use.`,
      }),
  ).toBeVisible();

  const connectionList = await getJson<{
    connections: Array<{ connectionId: string; label: string }>;
  }>(page, '/api/connections');
  const connectionId = connectionList.connections.find(
    (connection) => connection.label === connectionLabel,
  )!.connectionId;
  const connectionArticle = connectionsSection.getByRole('article', {
    name: connectionLabel,
    exact: true,
  });
  const saveConnectionKey = connectionArticle.getByRole('button', {
    name: `Save API key for ${connectionId}`,
  });
  await expectKeyboardActivation(page, saveConnectionKey);
  await expect(connectionsSection.getByRole('alert')).toContainText(
    `Enter an API key for ${connectionId} to save.`,
  );
  const connectionKey = connectionArticle.getByLabel(
    `New API key for ${connectionId}`,
  );
  await connectionKey.fill('sk-test-connection-key');
  await connectionKey.press('Enter');
  await expect(
    connectionArticle.getByText('Credential set', { exact: true }),
  ).toBeVisible();
  await expect(
    connectionsSection
      .getByRole('status')
      .filter({ hasText: `API key saved for ${connectionId}.` }),
  ).toBeVisible();

  const removeConnectionKey = connectionArticle.getByRole('button', {
    name: `Remove API key for ${connectionId}`,
  });
  await expect(removeConnectionKey).toBeVisible();
  await expectConfirmationDialog(page, {
    opener: removeConnectionKey,
    dialogName: 'Remove connection credential',
    confirmName: 'Remove API key',
    scanLabel: 'remove connection credential dialog',
  });
  await expect(
    connectionArticle.getByText('Credential not set', { exact: true }),
  ).toBeVisible();
  await expect(
    connectionsSection
      .getByRole('status')
      .filter({ hasText: `API key removed for ${connectionId}.` }),
  ).toBeVisible();
  await expectAxePass(page, 'providers and connections after changes');
});

test('organization service identity and agent controls are accessible by keyboard and axe', async ({
  page,
  settingsHarness,
}) => {
  const base = settingsHarness.baseURL;
  await signInAt(page, base);
  await page.goto(`${base}/organizations`);
  await waitForPage(page, 'Organizations');
  const suffix = Date.now().toString(36);
  const identityName = `Accessibility identity ${suffix}`;
  const agentName = `Triage agent ${suffix}`;

  const identities = page.getByRole('region', { name: 'Service identities' });
  await expect(
    identities.getByRole('heading', { name: 'Create service identity' }),
  ).toBeVisible();
  const createIdentity = identities.getByRole('button', {
    name: 'Create service identity',
  });
  await expectKeyboardActivation(page, createIdentity);
  await expect(identities.getByRole('alert')).toContainText(
    'A service identity name is required.',
  );
  await expectAxePass(page, 'service identity validation alert');
  await identities
    .getByLabel('New service identity name')
    .fill(identityName);
  await identities
    .getByLabel('New service identity description')
    .fill('Created by accessibility E2E.');
  await identities
    .getByRole('group', { name: 'New service identity organization roles' })
    .getByLabel('manager', { exact: true })
    .check();
  await identities
    .getByRole('group', { name: 'New token scopes' })
    .getByLabel('approve', { exact: true })
    .check();
  await identities.getByLabel('New token name (optional)').fill('CI token');
  await expectKeyboardActivation(page, createIdentity);
  const identityTokenPanel = identities.locator('.one-time-token');
  await expect(identityTokenPanel).toBeVisible();
  await expect(identityTokenPanel).toContainText(
    'Copy this token now. It is shown once.',
  );
  await expect(identityTokenPanel).toContainText('read, run, approve');
  await expectAxePass(page, 'service identity created with token panel');
  await expectNoOverflowAt200PercentZoom(page, 'service identity token panel');
  await expectKeyboardActivation(
    page,
    identityTokenPanel.getByRole('button', { name: 'Dismiss token' }),
  );
  await expect(identityTokenPanel).toHaveCount(0);
  await expect(
    identities
      .getByRole('status')
      .filter({ hasText: 'Service identity created.' }),
  ).toBeVisible();
  await identities
    .getByRole('textbox', { name: 'Service identity description', exact: true })
    .fill('Updated by accessibility E2E.');
  const saveIdentity = identities.getByRole('button', {
    name: 'Save service identity',
  });
  await expectKeyboardActivation(page, saveIdentity);
  await expect(
    identities
      .getByRole('status')
      .filter({ hasText: 'Service identity saved.' }),
  ).toBeVisible();

  const rotateIdentityToken = identities.getByRole('button', {
    name: 'Rotate token',
  });
  await expectKeyboardActivation(page, rotateIdentityToken);
  const rotatedIdentityTokenPanel = identities.locator('.one-time-token');
  await expect(rotatedIdentityTokenPanel).toBeVisible();
  await expect(
    rotatedIdentityTokenPanel,
  ).toContainText('Copy this token now. It is shown once.');
  await expect(
    identities
      .getByRole('status')
      .filter({ hasText: 'Service identity token rotated.' }),
  ).toBeVisible();
  await expectAxePass(page, 'service identity rotated token panel (light)');
  await page.emulateMedia({ colorScheme: 'dark' });
  await expectAxePass(page, 'service identity rotated token panel (dark)');
  await page.emulateMedia({ colorScheme: 'light' });
  await expectKeyboardActivation(
    page,
    rotatedIdentityTokenPanel.getByRole('button', { name: 'Dismiss token' }),
  );
  await expect(rotatedIdentityTokenPanel).toHaveCount(0);

  const agents = page.getByRole('region', { name: 'Agents' });
  await expect(
    agents.getByRole('heading', { name: 'Create agent', exact: true }),
  ).toBeVisible();
  const createAgent = agents.getByRole('button', { name: 'Create agent' });
  await expectKeyboardActivation(page, createAgent);
  await expect(agents.getByRole('alert')).toContainText(
    'An agent name is required.',
  );
  await expectAxePass(page, 'agent validation alert');
  await agents.getByLabel('New agent name').fill(agentName);
  await agents
    .getByLabel('New agent description')
    .fill('Agent for accessibility checks.');
  await agents
    .getByLabel('New agent instructions')
    .fill('Triage incoming work carefully.');
  await agents
    .getByRole('group', { name: 'New agent organization roles' })
    .getByLabel('manager', { exact: true })
    .check();
  await expectKeyboardActivation(page, createAgent);
  const agentTokenPanel = agents.locator('.one-time-token');
  await expect(agentTokenPanel).toBeVisible();
  await expect(agentTokenPanel).toContainText(
    'Copy this token now. It is shown once.',
  );
  await expect(
    agents.getByRole('status').filter({ hasText: 'Agent created.' }),
  ).toBeVisible();
  await expectAxePass(page, 'agent created with token panel');
  await expectKeyboardActivation(
    page,
    agentTokenPanel.getByRole('button', { name: 'Dismiss token' }),
  );
  await expect(agentTokenPanel).toHaveCount(0);
  await expect(
    agents.getByRole('heading', { name: 'Agent details' }),
  ).toBeVisible();
  await page.emulateMedia({ colorScheme: 'dark' });
  await expectAxePass(
    page,
    'organizations service identity and agent panels (dark)',
  );
  await page.emulateMedia({ colorScheme: 'light' });
  await expectNoOverflowAt200PercentZoom(
    page,
    'organizations service identities and agents',
  );

  const revokeIdentity = identities.getByRole('button', {
    name: 'Revoke service identity',
  });
  await expectConfirmationDialog(page, {
    opener: revokeIdentity,
    dialogName: 'Revoke this service identity?',
    confirmName: 'Yes, revoke service identity',
    scanLabel: 'revoke service identity dialog',
  });
  await expect(
    identities
      .getByRole('status')
      .filter({ hasText: 'Service identity revoked.' }),
  ).toBeVisible();
  await expect(
    identities.getByText('Revoked service identities cannot be changed.', {
      exact: true,
    }),
  ).toBeVisible();

  await agents
    .getByRole('textbox', { name: 'Agent description', exact: true })
    .fill('Updated by accessibility E2E.');
  const saveAgent = agents.getByRole('button', { name: 'Save agent' });
  await expectKeyboardActivation(page, saveAgent);
  await expect(
    agents.getByRole('status').filter({ hasText: 'Agent saved.' }),
  ).toBeVisible();

  const rotateAgentToken = agents.getByRole('button', {
    name: 'Rotate token',
  });
  await expectKeyboardActivation(page, rotateAgentToken);
  const rotatedTokenPanel = agents.locator('.one-time-token');
  await expect(rotatedTokenPanel).toBeVisible();
  await expect(
    agents
      .getByRole('status')
      .filter({ hasText: 'Agent token rotated.' }),
  ).toBeVisible();
  await expectAxePass(page, 'agent rotated token panel (light)');
  await page.emulateMedia({ colorScheme: 'dark' });
  await expectAxePass(page, 'agent rotated token panel (dark)');
  await page.emulateMedia({ colorScheme: 'light' });
  await expectKeyboardActivation(
    page,
    rotatedTokenPanel.getByRole('button', { name: 'Dismiss token' }),
  );
  await expect(rotatedTokenPanel).toHaveCount(0);

  const disableAgent = agents.getByRole('button', { name: 'Disable agent' });
  await expectKeyboardActivation(page, disableAgent);
  await expect(
    agents.getByRole('status').filter({ hasText: 'Agent disabled.' }),
  ).toBeVisible();
  await expect(
    agents.getByRole('button', { name: 'Enable agent' }),
  ).toBeVisible();

  const revokeAgent = agents.getByRole('button', { name: 'Revoke agent' });
  await expectConfirmationDialog(page, {
    opener: revokeAgent,
    dialogName: 'Revoke this agent?',
    confirmName: 'Yes, revoke agent',
    scanLabel: 'revoke agent dialog',
  });
  await expect(
    agents.getByRole('status').filter({ hasText: 'Agent revoked.' }),
  ).toBeVisible();
  await expect(agents.getByRole('button', { name: 'Save agent' })).toHaveCount(
    0,
  );
  await expect(
    agents.getByRole('button', { name: 'Rotate token' }),
  ).toHaveCount(0);
  await expect(
    agents.getByRole('button', { name: 'Revoke agent' }),
  ).toHaveCount(0);
});
