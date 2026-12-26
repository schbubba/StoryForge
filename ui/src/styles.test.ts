import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import { describe, expect, it } from 'vitest';

const css = readFileSync(resolve(process.cwd(), 'src/styles.css'), 'utf8');

function variables(block: string) {
  const result = new Map<string, string>();
  for (const match of block.matchAll(/(--[\w-]+):\s*(#[0-9a-fA-F]{6});/g)) {
    result.set(match[1], match[2]);
  }
  return result;
}

function luminance(hex: string) {
  const value = hex.slice(1);
  const channels = [0, 2, 4].map((offset) =>
    parseInt(value.slice(offset, offset + 2), 16) / 255,
  );
  const linear = channels.map((channel) =>
    channel <= 0.04045
      ? channel / 12.92
      : ((channel + 0.055) / 1.055) ** 2.4,
  );
  return linear[0] * 0.2126 + linear[1] * 0.7152 + linear[2] * 0.0722;
}

function contrast(first: string, second: string) {
  const one = luminance(first);
  const two = luminance(second);
  return (Math.max(one, two) + 0.05) / (Math.min(one, two) + 0.05);
}

function expectContrast(
  theme: Map<string, string>,
  foreground: string,
  backgrounds: string[],
  minimum: number,
) {
  const color = theme.get(foreground);
  expect(color, foreground).toBeDefined();
  for (const background of backgrounds) {
    const surface = theme.get(background);
    expect(surface, background).toBeDefined();
    expect(
      contrast(color as string, surface as string),
      `${foreground} on ${background}`,
    ).toBeGreaterThanOrEqual(minimum);
  }
}

describe('responsive and accessibility styles', () => {
  it('provides visible focus, reduced motion, scrollable tables and touch targets', () => {
    expect(css).toMatch(
      /:where\(a, button, input, textarea, select, \[tabindex\]\):focus-visible\s*\{[^}]*outline:\s*3px solid var\(--focus\)/,
    );
    expect(css).toMatch(
      /@media \(prefers-reduced-motion: reduce\)[\s\S]*transition:\s*none !important[\s\S]*animation:\s*none !important/,
    );
    expect(css).toMatch(/\.table-wrap\s*\{[^}]*overflow-x:\s*auto/);
    expect(css).toMatch(/@media \(pointer: coarse\)[\s\S]*min-height:\s*2\.75rem[\s\S]*\.table a[\s\S]*min-height:\s*2\.75rem[\s\S]*\.scopes label,\s*\.field\.inline\s*\{[^}]*min-height:\s*2\.75rem/);
  });

  it('provides compact primary navigation on narrow screens', () => {
    expect(css).toMatch(/\.nav-menu-toggle\s*\{[^}]*display:\s*none/);
    expect(css).toMatch(
      /@media \(max-width: 800px\)[\s\S]*\.nav-menu-toggle\s*\{[^}]*display:\s*inline-flex/,
    );
    expect(css).toMatch(
      /\.primary-nav nav\[data-open='true'\]\s*\{[^}]*display:\s*flex/,
    );
  });

  it('provides responsive calendar grids and coarse-pointer targets', () => {
    expect(css).toMatch(/@media \(max-width: 900px\)[\s\S]*\.calendar-filters-toggle[\s\S]*display:\s*inline-flex/);
    expect(css).toMatch(/@media \(max-width: 600px\)[\s\S]*\.calendar-grid-row[\s\S]*flex-direction:\s*column/);
    expect(css).toMatch(/@media \(pointer: coarse\)[\s\S]*\.calendar-entry[\s\S]*min-height:\s*2\.75rem/);
    expect(css).toMatch(/\.calendar-layout[\s\S]*grid-template-columns/);
  });

  it('meets contrast targets in light and dark themes', () => {
    const lightBlock = css.match(/:root\s*\{([\s\S]*?)\}/)?.[1];
    const darkBlock = css.match(
      /@media \(prefers-color-scheme: dark\)\s*\{\s*:root\s*\{([\s\S]*?)\}\s*\}/,
    )?.[1];
    expect(lightBlock).toBeDefined();
    expect(darkBlock).toBeDefined();
    const light = variables(lightBlock as string);
    const dark = variables(darkBlock as string);
    for (const theme of [light, dark]) {
      const surfaces = ['--bg', '--panel'];
      expectContrast(theme, '--text', surfaces, 4.5);
      expectContrast(theme, '--muted', surfaces, 4.5);
      expectContrast(theme, '--accent', surfaces, 4.5);
      expectContrast(theme, '--danger', surfaces, 4.5);
      expectContrast(theme, '--warning', surfaces, 4.5);
      expectContrast(theme, '--neutral', surfaces, 4.5);
      expectContrast(theme, '--waiting-text', ['--waiting-bg'], 4.5);
      expectContrast(theme, '--accent-text', ['--accent'], 4.5);
      expectContrast(theme, '--control-line', surfaces, 3);
      expectContrast(theme, '--focus', surfaces, 3);
    }
  });
});
