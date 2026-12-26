import { useEffect, useRef } from 'react';
import { focusDetailElement } from './detailFocus';

/**
 * Scrolls an owner-page record into view when a calendar deep link selects it.
 * The target id is fully composed here from trusted record ids.
 */
export function useDeepLinkFocus(targetId: string | null, ready: boolean) {
  const handled = useRef<string | null>(null);
  useEffect(() => {
    if (!targetId || !ready || handled.current === targetId) {
      return;
    }
    const element = document.getElementById(targetId);
    if (!element) {
      return;
    }
    handled.current = targetId;
    focusDetailElement(element, false);
  }, [targetId, ready]);
}
