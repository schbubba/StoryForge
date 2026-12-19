import { render, screen } from '@testing-library/react';
import { describe, expect, it } from 'vitest';
import { BrandHeading, BrandMark } from './BrandMark';

describe('BrandMark', () => {
  it('renders a decorative emblem by default', () => {
    const { container } = render(<BrandMark />);
    const image = container.querySelector('img');
    expect(image).toHaveAttribute('src', '/brand/storyforge-emblem.svg');
    expect(image).toHaveAttribute('alt', '');
    expect(image).toHaveAttribute('aria-hidden', 'true');
  });

  it('names a meaningful hammer mark', () => {
    render(<BrandMark variant="hammer" size={48} label="StoryForge" />);
    const image = screen.getByRole('img', { name: 'StoryForge' });
    expect(image).toHaveAttribute('src', '/brand/storyforge-hammer.svg');
    expect(image).toHaveAttribute('width', '48');
    expect(image).toHaveAttribute('height', '48');
    expect(image).not.toHaveAttribute('aria-hidden');
  });

  it('wraps framed marks in a decorative tile', () => {
    const { container } = render(<BrandMark variant="hammer" framed="lg" />);
    const tile = container.firstElementChild;
    const image = container.querySelector('img');
    expect(tile).toHaveClass('brand-mark-tile', 'brand-mark-tile-lg');
    expect(tile).toHaveAttribute('aria-hidden', 'true');
    expect(image).toHaveAttribute('src', '/brand/storyforge-hammer.svg');
    expect(image).not.toHaveAttribute('width');
    expect(image).not.toHaveAttribute('height');
  });

  it('keeps a framed labeled mark accessible', () => {
    render(<BrandMark variant="hammer" framed="sm" label="StoryForge" />);
    const image = screen.getByRole('img', { name: 'StoryForge' });
    expect(image).not.toHaveAttribute('aria-hidden');
    expect(image.parentElement).not.toHaveAttribute('aria-hidden');
  });

  it('pairs a framed mark with an auth heading', () => {
    render(<BrandHeading title="First setup" />);
    expect(
      screen.getByRole('heading', { name: 'First setup' }),
    ).toBeInTheDocument();
    expect(
      screen.getByRole('heading', { name: 'First setup' }).previousElementSibling,
    ).toHaveClass('brand-mark-tile-lg');
  });
});
