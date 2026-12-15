import { useEffect, useState } from 'react';
import { api, ApiError, type HostInfo, type Readiness } from '../api/client';
import { errorState, type ErrorState } from '../components/Feedback';
import { readinessText } from './format';

export function useHostStatus() {
  const [info, setInfo] = useState<HostInfo | null>(null);
  const [readiness, setReadiness] = useState<Readiness | null>(null);
  const [infoError, setInfoError] = useState<ErrorState | null>(null);
  const [readinessError, setReadinessError] = useState<ErrorState | null>(null);
  const [readinessRequiresSignIn, setReadinessRequiresSignIn] = useState(false);
  const [busy, setBusy] = useState(true);
  const [attempt, setAttempt] = useState(0);

  const retry = () => setAttempt((current) => current + 1);

  useEffect(() => {
    let active = true;
    setBusy(true);
    setInfoError(null);
    setReadinessError(null);
    setReadinessRequiresSignIn(false);

    const load = async () => {
      try {
        const nextInfo = await api.info();
        if (!active) {
          return;
        }
        setInfo(nextInfo);
      } catch (cause) {
        if (!active) {
          return;
        }
        setInfo(null);
        setInfoError(errorState(cause, retry));
        setBusy(false);
        return;
      }

      try {
        const nextReadiness = await api.readiness();
        if (!active) {
          return;
        }
        setReadiness(nextReadiness);
        setReadinessError(null);
      } catch (cause) {
        if (!active) {
          return;
        }
        setReadiness(null);
        setReadinessError(errorState(cause, retry));
        setReadinessRequiresSignIn(
          cause instanceof ApiError && (cause.status === 401 || cause.status === 403),
        );
      } finally {
        if (active) {
          setBusy(false);
        }
      }
    };

    void load();
    return () => {
      active = false;
    };
  }, [attempt]);

  const readinessLabel = readiness
    ? readinessText(readiness)
    : readinessRequiresSignIn
      ? 'Sign in to check readiness.'
      : readinessError
        ? 'Readiness is unavailable.'
        : busy
          ? 'Checking…'
          : 'Unknown';

  return {
    info,
    readiness,
    readinessLabel,
    infoError,
    readinessError,
    busy,
    retry,
  };
}
