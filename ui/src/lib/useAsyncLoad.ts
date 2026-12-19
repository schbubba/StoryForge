import { useEffect, useRef, useState } from 'react';
import { errorState, type ErrorState } from '../components/Feedback';

export function useAlive() {
  const alive = useRef(true);
  useEffect(() => {
    alive.current = true;
    return () => {
      alive.current = false;
    };
  }, []);
  return alive;
}

/**
 * Loads one settings resource. A reload keeps the last data visible while it
 * fetches a new copy and lets an earlier response expire.
 */
export function useAsyncLoad<T>(
  load: () => Promise<T>,
  enabled = true,
) {
  const [data, setData] = useState<T | null>(null);
  const [error, setError] = useState<ErrorState | null>(null);
  const [busy, setBusy] = useState(enabled);
  const [reloadToken, setReloadToken] = useState(0);
  const alive = useAlive();
  const request = useRef(0);
  const loadRef = useRef(load);
  loadRef.current = load;

  useEffect(() => {
    const id = ++request.current;
    setError(null);
    if (!enabled) {
      setBusy(false);
      return;
    }
    setBusy(true);
    loadRef
      .current()
      .then((next) => {
        if (!alive.current || id !== request.current) {
          return;
        }
        setData(next);
        setBusy(false);
      })
      .catch((cause: unknown) => {
        if (!alive.current || id !== request.current) {
          return;
        }
        setError(errorState(cause, () => setReloadToken((value) => value + 1)));
        setBusy(false);
      });
  }, [alive, enabled, reloadToken]);

  return {
    data,
    setData,
    error,
    busy,
    reload: () => setReloadToken((value) => value + 1),
  };
}
