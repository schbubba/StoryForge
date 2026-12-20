import { useId } from 'react';
import { ErrorNotice, LoadingState } from './Feedback';
import { DiagnosticDetailPane } from './diagnostic-occurrences/DiagnosticDetailPane';
import { DiagnosticFilterForm } from './diagnostic-occurrences/DiagnosticFilterForm';
import { DiagnosticGroups } from './diagnostic-occurrences/DiagnosticGroups';
import { DiagnosticOccurrenceList } from './diagnostic-occurrences/DiagnosticOccurrenceList';
import { DIAGNOSTIC_PAGE_LIMIT } from './diagnostic-occurrences/types';
import { useDiagnosticOccurrences } from './diagnostic-occurrences/useDiagnosticOccurrences';

export function DiagnosticOccurrencesPanel() {
  const idPrefix = useId();
  const {
    draft,
    items,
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
  } = useDiagnosticOccurrences();

  return (
    <section className="card" aria-labelledby="diagnostics-occurrences-heading">
      <h2 id="diagnostics-occurrences-heading" tabIndex={-1}>
        Errors and warnings
      </h2>
      <p className="muted small">
        Recent stored errors and warnings from the host and runtime. Debug
        records are not shown. Values are redacted by the host.
      </p>

      <DiagnosticFilterForm
        idPrefix={idPrefix}
        draft={draft}
        loading={loading}
        onUpdateDraft={updateDraft}
        onApply={applyFilters}
        onReset={resetFilters}
        onRefresh={refresh}
      />

      {runtimeUnavailable && (
        <p className="notice notice-warning" role="status">
          Runtime diagnostics are unavailable. Showing host records only.
        </p>
      )}
      {error !== null && <ErrorNotice error={error} />}
      {items === null && loading && (
        <LoadingState label="Loading errors and warnings…" />
      )}

      {items !== null && (
        <>
          <DiagnosticGroups groups={groups} />
          <DiagnosticOccurrenceList
            pageItems={items}
            total={total}
            offset={offset}
            loading={loading}
            onOpenDetail={(occurrenceId) => void openDetail(occurrenceId)}
            onPrevious={() =>
              loadPage(Math.max(0, offset - DIAGNOSTIC_PAGE_LIMIT))
            }
            onNext={() => loadPage(offset + DIAGNOSTIC_PAGE_LIMIT)}
          />
        </>
      )}

      {selectedId !== null && (
        <DiagnosticDetailPane
          detail={detail}
          loading={detailLoading}
          error={detailError}
          onClose={closeDetail}
        />
      )}
    </section>
  );
}
