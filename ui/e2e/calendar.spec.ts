import { expect, test } from './support/harness';
import { signIn } from './support/auth';
import { postJson } from './support/browser-api';
import {
  expectAxePass,
  expectNoHorizontalOverflow,
  expectNoOverflowAt200PercentZoom,
  waitForPage,
} from './support/a11y';

test('calendar views, event flows, filters, keyboard navigation and responsive reflow work end to end', async ({
  page,
  harness,
}) => {
  await signIn(page, harness);
  const base = harness.network.baseURL;
  const suffix = Date.now().toString(36);
  const calendar = await postJson<{ calendarId: string }>(
    page,
    '/api/calendar/calendars',
    {
      name: `E2E Calendar ${suffix}`,
      timeZone: 'UTC',
      scope: 'personal',
    },
  );
  const today = await page.evaluate(() => new Date().toISOString().slice(0, 10));
  const tomorrow = await page.evaluate(() => {
    const date = new Date();
    date.setUTCDate(date.getUTCDate() + 1);
    return date.toISOString().slice(0, 10);
  });

  await page.goto(`${base}/calendar?view=agenda&date=${today}`);
  await waitForPage(page, 'Calendar');
  const viewTabs = page.getByRole('group', { name: 'Calendar view' });
  await expect(page.getByRole('region', { name: 'Agenda view' })).toBeVisible();
  await expect(page.getByText(/Display time zone:/)).toBeVisible();

  // Day, week, month and agenda views.
  await viewTabs.getByRole('button', { name: 'Day', exact: true }).click();
  await expect(page.getByRole('region', { name: 'Day view' })).toBeVisible();
  await viewTabs.getByRole('button', { name: 'Week', exact: true }).click();
  await expect(page.getByRole('region', { name: 'Week view' })).toBeVisible();
  await expectAxePass(page, 'calendar week view (light)');
  await viewTabs.getByRole('button', { name: 'Month', exact: true }).click();
  await expect(page.getByRole('region', { name: 'Month view' })).toBeVisible();
  await expectAxePass(page, 'calendar month view (light)');

  // Month grid keyboard navigation and Escape to the agenda.
  const dayButtons = page
    .getByRole('region', { name: 'Month view' })
    .locator('[data-calendar-day]');
  await dayButtons.nth(0).focus();
  await expect(dayButtons.nth(0)).toBeFocused();
  await page.keyboard.press('ArrowRight');
  await expect(dayButtons.nth(1)).toBeFocused();
  await page.keyboard.press('Escape');
  await expect(page.getByRole('region', { name: 'Agenda view' })).toBeVisible();
  await expect(page.getByRole('heading', { level: 2, name: 'Agenda' })).toBeFocused();
  await expect(page).toHaveURL(/view=agenda/);

  // Operational overlay filter changes URL and requests.
  const commitmentsToggle = page.getByRole('checkbox', { name: 'Commitments' });
  await expect(commitmentsToggle).toBeChecked();
  await commitmentsToggle.click();
  await expect.poll(() => new URL(page.url()).searchParams.get('sources') ?? '').not.toContain('commitment');
  await commitmentsToggle.click();
  await expect.poll(() => new URL(page.url()).searchParams.get('sources')).toBeNull();

  // Create a recurring all-day event through the form.
  const recurrenceTitle = `E2E Recurrence ${suffix}`;
  await page.getByRole('button', { name: 'New event' }).click();
  let dialog = page.getByRole('dialog', { name: 'New event' });
  await expect(dialog).toBeVisible();
  await dialog.getByLabel('Calendar').selectOption(calendar.calendarId);
  await dialog.getByLabel('Title').fill(recurrenceTitle);
  await dialog.getByLabel('All day').check();
  await dialog.getByLabel('Start date').fill(today);
  await dialog.getByLabel('End date (exclusive)').fill(tomorrow);
  await dialog.getByLabel('Repeat').selectOption('WEEKLY');
  await dialog.getByLabel('End repeat').selectOption('count');
  await dialog.getByLabel('Occurrences').fill('3');
  await dialog.getByRole('button', { name: 'Create event' }).click();
  await expect(dialog).toBeHidden();
  await expect(page.getByText('Event created.').first()).toBeVisible();

  const createdEntry = page
    .getByRole('button', {
      name: new RegExp(`^${recurrenceTitle}, Native event, Confirmed`),
    })
    .first();
  await expect(createdEntry).toBeVisible();

  // Accessibility scans for the populated calendar in light and dark themes.
  await viewTabs.getByRole('button', { name: 'Month', exact: true }).click();
  await expect(page.getByRole('region', { name: 'Month view' })).toBeVisible();
  await expectAxePass(page, 'calendar month view with event (light)');
  await viewTabs.getByRole('button', { name: 'Agenda', exact: true }).click();
  await expect(page.getByRole('region', { name: 'Agenda view' })).toBeVisible();
  await expectAxePass(page, 'calendar agenda with event (light)');
  await page.emulateMedia({ colorScheme: 'dark' });
  await expectAxePass(page, 'calendar agenda with event (dark)');
  await page.emulateMedia({ colorScheme: 'light' });

  // Edit one occurrence.
  await createdEntry.click();
  let panel = page.getByRole('complementary', { name: 'Entry details' });
  await expect(panel.getByRole('heading', { name: recurrenceTitle })).toBeVisible();
  await panel.getByRole('button', { name: 'Edit event' }).click();
  dialog = page.getByRole('dialog', { name: 'Edit occurrence' });
  await expect(dialog).toBeVisible();
  await expect(dialog.getByRole('radio', { name: 'This occurrence only' })).toBeChecked();
  await expect(
    dialog.getByRole('radio', { name: 'All occurrences in this series' }),
  ).toBeVisible();
  const occurrenceTitle = `E2E Occurrence ${suffix}`;
  await dialog.getByLabel('Title').fill(occurrenceTitle);
  await dialog.getByRole('button', { name: 'Save occurrence' }).click();
  await expect(dialog).toBeHidden();
  await expect(page.getByText('Occurrence updated.').first()).toBeVisible();
  const occurrenceEntry = page
    .getByRole('button', {
      name: new RegExp(`^${occurrenceTitle}, Native event, Confirmed`),
    })
    .first();
  await expect(occurrenceEntry).toBeVisible();

  // Edit the whole series.
  await occurrenceEntry.click();
  await expect(panel.getByRole('heading', { name: occurrenceTitle })).toBeVisible();
  await panel.getByRole('button', { name: 'Edit event' }).click();
  dialog = page.getByRole('dialog', { name: 'Edit occurrence' });
  await expect(dialog).toBeVisible();
  await dialog.getByRole('radio', { name: 'All occurrences in this series' }).check();
  dialog = page.getByRole('dialog', { name: 'Edit event' });
  await expect(dialog).toBeVisible();
  const seriesTitle = `E2E Series ${suffix}`;
  await dialog.getByLabel('Title').fill(seriesTitle);
  await dialog.getByRole('button', { name: 'Save event' }).click();
  await expect(dialog).toBeHidden();
  await expect(page.getByText('Event updated.').first()).toBeVisible();
  await expect(occurrenceEntry).toBeVisible();

  // Cancel the whole series with confirmation.
  await occurrenceEntry.click();
  await expect(panel.getByRole('heading', { name: occurrenceTitle })).toBeVisible();
  await panel.getByRole('button', { name: 'Edit event' }).click();
  dialog = page.getByRole('dialog', { name: 'Edit occurrence' });
  await expect(dialog).toBeVisible();
  await dialog.getByRole('radio', { name: 'All occurrences in this series' }).check();
  dialog = page.getByRole('dialog', { name: 'Edit event' });
  await expect(dialog).toBeVisible();
  await dialog.getByRole('button', { name: 'Cancel series' }).click();
  await expect(dialog.getByRole('heading', { name: 'Cancel the whole series?' })).toBeVisible();
  await dialog.getByRole('button', { name: 'Yes, cancel' }).click();
  await expect(dialog).toBeHidden();
  await expect(page.getByText('Series cancelled.').first()).toBeVisible();

  // Create a simple event and cancel it from the detail panel.
  const cancelTitle = `E2E Cancel ${suffix}`;
  await page.getByRole('button', { name: 'New event' }).click();
  dialog = page.getByRole('dialog', { name: 'New event' });
  await dialog.getByLabel('Calendar').selectOption(calendar.calendarId);
  await dialog.getByLabel('Title').fill(cancelTitle);
  await dialog.getByLabel('All day').check();
  await dialog.getByLabel('Start date').fill(today);
  await dialog.getByLabel('End date (exclusive)').fill(tomorrow);
  await dialog.getByRole('button', { name: 'Create event' }).click();
  await expect(dialog).toBeHidden();
  await expect(page.getByText('Event created.').first()).toBeVisible();

  const cancelEntry = page.getByRole('button', {
    name: new RegExp(`^${cancelTitle}, Native event, Confirmed`),
  });
  await expect(cancelEntry).toBeVisible();
  await cancelEntry.click();
  panel = page.getByRole('complementary', { name: 'Entry details' });
  await expect(panel.getByRole('heading', { name: cancelTitle })).toBeVisible();
  await panel.getByRole('button', { name: 'Cancel event' }).click();
  const confirmDialog = page.getByRole('dialog', { name: 'Cancel this event?' });
  await expect(confirmDialog).toBeVisible();
  await confirmDialog.getByRole('button', { name: 'Cancel event' }).click();
  await expect(confirmDialog).toBeHidden();
  await expect(page.getByText('Event cancelled.').first()).toBeVisible();

  // Desktop reflow and 200% zoom checks.
  await expectNoHorizontalOverflow(page, 'calendar desktop');
  await expectNoOverflowAt200PercentZoom(page, 'calendar');

  // Reduced motion removes transitions.
  await page.emulateMedia({ reducedMotion: 'reduce' });
  const transitionDuration = await page
    .getByRole('button', { name: 'Today' })
    .evaluate((element) => getComputedStyle(element).transitionDuration);
  expect(transitionDuration.split(',')[0].trim()).toBe('0s');
  await page.emulateMedia({ reducedMotion: 'no-preference' });

  // Narrow width defaults to agenda, reflows the month view and opens the filter sheet.
  await page.setViewportSize({ width: 360, height: 800 });
  await page.goto(`${base}/calendar`);
  await waitForPage(page, 'Calendar');
  await expect(page.getByRole('region', { name: 'Agenda view' })).toBeVisible();
  const mobileViewTabs = page.getByRole('group', { name: 'Calendar view' });
  await expect(
    mobileViewTabs.getByRole('button', { name: 'Agenda', exact: true }),
  ).toHaveAttribute('aria-pressed', 'true');
  await expectNoHorizontalOverflow(page, 'calendar mobile agenda');
  const filtersToggle = page.getByRole('button', { name: 'Filters' });
  await expect(filtersToggle).toBeVisible();
  await filtersToggle.click();
  await expect(
    page.getByRole('complementary', { name: 'Calendar filters' }),
  ).toBeVisible();
  await expectNoHorizontalOverflow(page, 'calendar mobile filters');
  await mobileViewTabs
    .getByRole('button', { name: 'Month', exact: true })
    .click();
  await expect(page.getByRole('region', { name: 'Month view' })).toBeVisible();
  await expectNoHorizontalOverflow(page, 'calendar mobile month');
});
