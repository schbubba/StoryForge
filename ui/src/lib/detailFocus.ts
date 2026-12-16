export function focusDetailElement(
  element: HTMLElement | null,
  smooth = true,
) {
  if (!element) {
    return;
  }
  const reducedMotion =
    typeof window !== 'undefined' &&
    typeof window.matchMedia === 'function' &&
    window.matchMedia('(prefers-reduced-motion: reduce)').matches;
  element.focus({ preventScroll: true });
  if (typeof element.scrollIntoView === 'function') {
    element.scrollIntoView({
      block: 'start',
      behavior: reducedMotion || !smooth ? 'auto' : 'smooth',
    });
  }
}
