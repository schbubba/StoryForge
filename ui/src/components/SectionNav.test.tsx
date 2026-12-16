import { afterEach, describe, expect, it, vi } from 'vitest';
import { render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { MemoryRouter, useLocation } from 'react-router-dom';
import { SectionNav } from './SectionNav';

afterEach(() => {
  vi.unstubAllGlobals();
  try {
    window.history.replaceState(
      null,
      '',
      `${window.location.pathname}${window.location.search}`,
    );
  } catch {
    // Ignore environments that do not allow history updates.
  }
});

function LocationPath() {
  const location = useLocation();
  return (
    <p data-testid="location-path">
      {location.pathname}
      {location.search}
      {location.hash}
    </p>
  );
}

function renderSections() {
  render(
    <MemoryRouter initialEntries={['/test?x=1']}>
      <div>
        <SectionNav
          label="Test sections"
          items={[
            { id: 'section-one', label: 'First section' },
            { id: 'section-two', label: 'Second section' },
          ]}
        />
        <LocationPath />
        <h2 id="section-one" tabIndex={-1}>
          First heading
        </h2>
        <h2 id="section-two" tabIndex={-1}>
          Second heading
        </h2>
      </div>
    </MemoryRouter>,
  );
}

describe('SectionNav', () => {
  it('renders labelled anchor links and focuses the target heading', async () => {
    vi.stubGlobal(
      'matchMedia',
      vi.fn(() => ({ matches: false })),
    );
    const scrollIntoView = vi.fn();
    const original = Element.prototype.scrollIntoView;
    Element.prototype.scrollIntoView = scrollIntoView;
    try {
      renderSections();

      const nav = screen.getByRole('navigation', { name: 'Test sections' });
      const first = screen.getByRole('link', { name: 'First section' });
      expect(first).toHaveAttribute('href', '#section-one');
      expect(nav).toContainElement(first);

      await userEvent.click(first);

      expect(screen.getByRole('heading', { name: 'First heading' })).toHaveFocus();
      expect(scrollIntoView).toHaveBeenCalledWith({
        block: 'start',
        behavior: 'auto',
      });
      expect(screen.getByTestId('location-path')).toHaveTextContent(
        '/test?x=1#section-one',
      );
    } finally {
      if (original) {
        Element.prototype.scrollIntoView = original;
      } else {
        Reflect.deleteProperty(Element.prototype, 'scrollIntoView');
      }
    }
  });

  it('uses instant behavior when reduced motion is requested', async () => {
    vi.stubGlobal(
      'matchMedia',
      vi.fn(() => ({ matches: true })),
    );
    const scrollIntoView = vi.fn();
    const original = Element.prototype.scrollIntoView;
    Element.prototype.scrollIntoView = scrollIntoView;
    try {
      renderSections();

      await userEvent.click(
        screen.getByRole('link', { name: 'Second section' }),
      );

      expect(screen.getByRole('heading', { name: 'Second heading' })).toHaveFocus();
      expect(scrollIntoView).toHaveBeenCalledWith({
        block: 'start',
        behavior: 'auto',
      });
    } finally {
      if (original) {
        Element.prototype.scrollIntoView = original;
      } else {
        Reflect.deleteProperty(Element.prototype, 'scrollIntoView');
      }
    }
  });
});
