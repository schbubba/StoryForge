import { useEffect, useState } from 'react';
import { api, type HostInfo } from '../api/client';
import { errorState, type ErrorState } from '../components/Feedback';
import { readinessSummaryText, readinessText } from './format';

export type HostStatus = {
  info: HostInfo | null;
  readinessLabel: string;
  infoError: ErrorState | null;
  readinessError: ErrorState | null;
  busy: boolean;
  retry: () => void;
};

export function useHostStatus({ full = false }: { full?: boolean } = {}): HostStatus {
  const [info, setInfo] = useState<HostInfo | null>(null);
  const [readinessLabel, setReadinessLabel] = useState<string | null>(null);
  const [infoError, setInfoError] = useState<ErrorState | null>(null);
  const [readinessError, setReadinessError] = useState<ErrorState | null>(null);
  const [busy, setBusy] = useState(true);
  const [attempt, setAttempt] = useState(0);

  const retry = () => setAttempt((current) => current + 1);

  useEffect(() => {
    let active = true;
    setBusy(true);
    setInfoError(null);
    setReadinessError(null);
    setReadinessLabel(null);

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
        const nextLabel = full
          ? readinessText(await api.readiness())
          : readinessSummaryText(await api.readinessSummary());
        if (!active) {
          return;
        }
        setReadinessLabel(nextLabel);
        setReadinessError(null);
      } catch (cause) {
        if (!active) {
          return;
        }
        setReadinessLabel(null);
        setReadinessError(errorState(cause, retry));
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
  }, [attempt, full]);

  const displayLabel =
    readinessLabel ??
    (readinessError
      ? 'Readiness is unavailable.'
      : busy
        ? 'Checking…'
        : 'Unknown');

  return {
    info,
    readinessLabel: displayLabel,
    infoError,
    readinessError,
    busy,
    retry,
  };
}
