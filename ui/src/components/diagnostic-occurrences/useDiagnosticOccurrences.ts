import {
  useEffect,
  useMemo,
  useRef,
  useState,
  type ChangeEvent,
  type FormEvent,
} from 'react';
import {
  api,
  type DiagnosticOccurrence,
} from '../../api/client';
import {
  diagnosticSince,
  groupOccurrencesByFingerprint,
  isDebugSeverity,
  isVisibleOccurrence,
  type DiagnosticFingerprintGroup,
} from '../../lib/diagnostics';
import { errorState, messageError, type ErrorState } from '../Feedback';
import {
  DIAGNOSTIC_PAGE_LIMIT,
  INITIAL_DIAGNOSTIC_FILTERS,
  type DiagnosticFilters,
} from './types';

export interface DiagnosticOccurrencesController {
  draft: DiagnosticFilters;
  applied: DiagnosticFilters;
  items: DiagnosticOccurrence[] | null;
  pageItems: DiagnosticOccurrence[];
  groups: DiagnosticFingerprintGroup[];
  total: number;
  offset: number;
  runtimeUnavailable: boolean;
  loading: boolean;
  error: ErrorState | null;
  selectedId: string | null;
  detail: DiagnosticOccurrence | null;
  detailLoading: boolean;
  detailError: ErrorState | null;
  applyFilters: (event: FormEvent<HTMLFormElement>) => void;
  resetFilters: () => void;
  refresh: () => void;
  updateDraft: (
    key: keyof DiagnosticFilters,
  ) => (event: ChangeEvent<HTMLInputElement | HTMLSelectElement>) => void;
  openDetail: (occurrenceId: string) => Promise<void>;
  closeDetail: () => void;
  loadPage: (nextOffset: number) => void;
}

export function useDiagnosticOccurrences(): DiagnosticOccurrencesController {
  const alive = useRef(true);
  const listRequest = useRef(0);
  const detailRequest = useRef(0);
  const [draft, setDraft] = useState<DiagnosticFilters>(
    INITIAL_DIAGNOSTIC_FILTERS,
  );
  const [applied, setApplied] = useState<DiagnosticFilters>(
    INITIAL_DIAGNOSTIC_FILTERS,
  );
  const [items, setItems] = useState<DiagnosticOccurrence[] | null>(null);
  const [total, setTotal] = useState(0);
  const [offset, setOffset] = useState(0);
  const [runtimeUnavailable, setRuntimeUnavailable] = useState(false);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState<ErrorState | null>(null);
  const [selectedId, setSelectedId] = useState<string | null>(null);
  const [detail, setDetail] = useState<DiagnosticOccurrence | null>(null);
  const [detailLoading, setDetailLoading] = useState(false);
  const [detailError, setDetailError] = useState<ErrorState | null>(null);

  const groups = useMemo(
    () => groupOccurrencesByFingerprint(items ?? []),
    [items],
  );

  const closeDetail = () => {
    detailRequest.current += 1;
    setSelectedId(null);
    setDetail(null);
    setDetailError(null);
    setDetailLoading(false);
  };

  const load = async (filters: DiagnosticFilters, nextOffset: number) => {
    if (!alive.current) {
      return;
    }
    const request = ++listRequest.current;
    setLoading(true);
    setError(null);
    closeDetail();
    try {
      const page = await api.listDiagnosticOccurrences({
        since: diagnosticSince(filters.range),
        severity: filters.severity,
        category: filters.category,
        boundary: filters.boundary,
        workflow: filters.workflow,
        run: filters.run,
        step: filters.step,
        provider: filters.provider,
        integration: filters.integration,
        fingerprint: filters.fingerprint,
        limit: DIAGNOSTIC_PAGE_LIMIT,
        offset: nextOffset,
      });
      if (!alive.current || request !== listRequest.current) {
        return;
      }
      const rawItems = Array.isArray(page?.items) ? page.items : [];
      const visible = rawItems.filter(isVisibleOccurrence);
      setItems(visible);
      setTotal(
        typeof page?.total === 'number' && Number.isFinite(page.total)
          ? page.total
          : visible.length,
      );
      setOffset(
        typeof page?.offset === 'number' && Number.isFinite(page.offset)
          ? page.offset
          : nextOffset,
      );
      setRuntimeUnavailable(page?.runtimeUnavailable === true);
    } catch (cause) {
      if (alive.current && request === listRequest.current) {
        setError(errorState(cause, () => void load(filters, nextOffset)));
      }
    } finally {
      if (alive.current && request === listRequest.current) {
        setLoading(false);
      }
    }
  };

  useEffect(() => {
    alive.current = true;
    void load(INITIAL_DIAGNOSTIC_FILTERS, 0);
    return () => {
      alive.current = false;
      listRequest.current += 1;
      detailRequest.current += 1;
    };
    // Initial load only; later loads use the current applied filters.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, []);

  const openDetail = async (occurrenceId: string) => {
    if (!alive.current) {
      return;
    }
    const request = ++detailRequest.current;
    setSelectedId(occurrenceId);
    setDetail(null);
    setDetailError(null);
    setDetailLoading(true);
    try {
      const response = await api.getDiagnosticOccurrence(occurrenceId);
      if (!alive.current || request !== detailRequest.current) {
        return;
      }
      const record = ((response as unknown as { occurrence?: DiagnosticOccurrence })
        .occurrence ?? response) as DiagnosticOccurrence;
      if (
        !record ||
        typeof record !== 'object' ||
        isDebugSeverity(record.severity)
      ) {
        setDetailError(
          messageError('Debug records are not shown in this view.'),
        );
        return;
      }
      setDetail(record);
    } catch (cause) {
      if (alive.current && request === detailRequest.current) {
        setDetailError(
          errorState(cause, () => void openDetail(occurrenceId)),
        );
      }
    } finally {
      if (alive.current && request === detailRequest.current) {
        setDetailLoading(false);
      }
    }
  };

  const applyFilters = (event: FormEvent<HTMLFormElement>) => {
    event.preventDefault();
    const next = { ...draft };
    setApplied(next);
    setOffset(0);
    void load(next, 0);
  };

  const resetFilters = () => {
    setDraft(INITIAL_DIAGNOSTIC_FILTERS);
    setApplied(INITIAL_DIAGNOSTIC_FILTERS);
    setOffset(0);
    void load(INITIAL_DIAGNOSTIC_FILTERS, 0);
  };

  const refresh = () => {
    void load(applied, offset);
  };

  const updateDraft = (key: keyof DiagnosticFilters) => (
    event: ChangeEvent<HTMLInputElement | HTMLSelectElement>,
  ) => {
    setDraft((current) => ({ ...current, [key]: event.target.value }));
  };

  const loadPage = (nextOffset: number) => {
    void load(applied, nextOffset);
  };

  return {
    draft,
    applied,
    items,
    pageItems: items ?? [],
    groups,
    total,
    offset,
    runtimeUnavailable,
    loading,
    error,
    selectedId,
    detail,
    detailLoading,
    detailError,
    applyFilters,
    resetFilters,
    refresh,
    updateDraft,
    openDetail,
    closeDetail,
    loadPage,
  };
}
