import AxeBuilder from '@axe-core/playwright';
import { expect, type Locator, type Page } from '@playwright/test';

type Violation = {
  id: string;
  impact?: string | null;
  help: string;
  nodes: Array<{ target: string[]; failureSummary?: string }>;
};

export async function waitForPage(
  page: Page,
  heading: string | RegExp,
): Promise<void> {
  await expect(
    page.getByRole('heading', { level: 1, name: heading }).first(),
  ).toBeVisible();
  // Allow page data requests to settle before the scan.
  await page.waitForTimeout(400);
}

export async function scan(page: Page, label: string): Promise<string[]> {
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

export async function expectAxePass(page: Page, label: string): Promise<void> {
  const findings = await scan(page, label);
  expect(findings, findings.join('\n')).toEqual([]);
}

export async function expectStatusMessage(
  scope: Locator,
  text: string,
): Promise<void> {
  await expect(
    scope.getByRole('status').filter({ hasText: text }),
  ).toBeVisible();
}

export async function expectOneTimeTokenPanel(
  page: Page,
  scope: Locator,
  options: {
    scanLabel: string;
    extraText?: string;
    statusText?: string;
    darkScanLabel?: string;
    zoomLabel?: string;
  },
): Promise<void> {
  const panel = scope.locator('.one-time-token');
  await expect(panel).toBeVisible();
  await expect(panel).toContainText(
    'Copy this token now. It is shown once.',
  );
  if (options.extraText !== undefined) {
    await expect(panel).toContainText(options.extraText);
  }
  if (options.statusText !== undefined) {
    await expectStatusMessage(scope, options.statusText);
  }
  await expectAxePass(page, options.scanLabel);
  if (options.darkScanLabel !== undefined) {
    await page.emulateMedia({ colorScheme: 'dark' });
    await expectAxePass(page, options.darkScanLabel);
    await page.emulateMedia({ colorScheme: 'light' });
  }
  if (options.zoomLabel !== undefined) {
    await expectNoOverflowAt200PercentZoom(page, options.zoomLabel);
  }
  await expectKeyboardActivation(
    page,
    panel.getByRole('button', { name: 'Dismiss token' }),
  );
  await expect(panel).toHaveCount(0);
}

export async function expectNoHorizontalOverflow(
  page: Page,
  label: string,
): Promise<void> {
  const overflow = await page.evaluate(() => ({
    scrollWidth: document.documentElement.scrollWidth,
    innerWidth: window.innerWidth,
  }));
  expect(
    overflow.scrollWidth,
    `${label}: scrollWidth ${overflow.scrollWidth} > ${overflow.innerWidth}`,
  ).toBeLessThanOrEqual(overflow.innerWidth + 1);
}

// Chromium lays out a 200% browser zoom in a CSS viewport half the window
// width, so a 640x450 viewport represents 200% zoom on a 1280x900 window.
export async function expectNoOverflowAt200PercentZoom(
  page: Page,
  label: string,
): Promise<void> {
  const previous = page.viewportSize();
  await page.setViewportSize({ width: 640, height: 450 });
  try {
    await page.waitForTimeout(150);
    await expectNoHorizontalOverflow(page, `${label} at 200% zoom`);
    const clipped = await page.evaluate(() => {
      const selector =
        'a[href], button, input, select, textarea, [role="button"]';
      return Array.from(document.querySelectorAll(selector)).flatMap((node) => {
        if (!(node instanceof HTMLElement)) {
          return [];
        }
        const style = getComputedStyle(node);
        if (
          style.display === 'none' ||
          style.visibility === 'hidden' ||
          node.closest('[hidden], [aria-hidden="true"]') !== null
        ) {
          return [];
        }
        const rect = node.getBoundingClientRect();
        if (rect.width === 0 && rect.height === 0) {
          return [];
        }
        let parent = node.parentElement;
        while (parent !== null) {
          const parentStyle = getComputedStyle(parent);
          if (
            (parentStyle.overflowX === 'auto' ||
              parentStyle.overflowX === 'scroll') &&
            parent.scrollWidth > parent.clientWidth + 1
          ) {
            return [];
          }
          parent = parent.parentElement;
        }
        if (rect.left < -1 || rect.right > window.innerWidth + 1) {
          const text = (node.getAttribute('aria-label') ?? node.textContent ?? '')
            .trim()
            .replace(/\s+/g, ' ')
            .slice(0, 40);
          return [
            `${node.tagName.toLowerCase()} "${text}" [${Math.round(rect.left)}, ${Math.round(rect.right)}]`,
          ];
        }
        return [];
      });
    });
    expect(
      clipped,
      `${label} at 200% zoom: controls outside the viewport: ${clipped.join('; ')}`,
    ).toEqual([]);
  } finally {
    if (previous !== null) {
      await page.setViewportSize(previous);
    }
  }
}

export async function expectKeyboardActivation(
  page: Page,
  target: Locator,
  key: 'Enter' | 'Space' = 'Enter',
): Promise<void> {
  await expect(target).toBeEnabled();
  await target.focus();
  await expect(target).toBeFocused();
  await page.keyboard.press(key);
}

export async function expectConfirmationDialog(
  page: Page,
  options: {
    opener: Locator;
    dialogName: string;
    confirmName: string;
    scanLabel: string;
  },
): Promise<void> {
  await expectKeyboardActivation(page, options.opener);
  const dialog = page.getByRole('dialog', { name: options.dialogName });
  await expect(
    dialog.getByRole('button', { name: 'Cancel' }),
  ).toBeFocused();
  await expectAxePass(page, options.scanLabel);
  await expectDialogFocusAndEscape(page, dialog, options.opener);
  await expectKeyboardActivation(page, options.opener);
  await page.keyboard.press('Tab');
  await expect(
    dialog.getByRole('button', { name: options.confirmName }),
  ).toBeFocused();
  await page.keyboard.press('Enter');
  await expect(dialog).toBeHidden();
}

export async function expectDialogFocusAndEscape(
  page: Page,
  dialog: Locator,
  opener: Locator,
): Promise<void> {
  await expect(dialog).toBeVisible();
  await expect(dialog).toHaveAttribute('aria-modal', 'true');
  expect(
    await dialog.evaluate((element) => element.contains(document.activeElement)),
  ).toBe(true);
  await page.keyboard.press('Escape');
  await expect(dialog).toBeHidden();
  await expect(opener).toBeFocused();
}
