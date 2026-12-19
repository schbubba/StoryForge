import { useEffect, useRef, useState } from 'react';
import { useSearchParams } from 'react-router-dom';
import { api } from '../api/client';
import { hasPermission } from '../lib/permissions';
import type {
  ApprovalOutcome,
  ApprovedDecision,
  ClosedApproval,
} from '../components/ApprovalOutcome';
import { ApprovalQueueCard } from '../components/ApprovalQueueCard';
import { ApprovalWorkspace } from '../components/ApprovalWorkspace';
import {
  BusyButton,
  EmptyState,
  ErrorNotice,
  LoadingState,
  errorState,
  type ErrorState,
} from '../components/Feedback';
import { PageHeader } from '../components/PageHeader';
import {
  approvalId,
  loadApprovalQueue,
  type ApprovalItem,
} from '../lib/approvals';

export function ApprovalsPage() {
  const [searchParams, setSearchParams] = useSearchParams();
  const [items, setItems] = useState<ApprovalItem[]>([]);
  const [selectedId, setSelectedId] = useState<string | null>(null);
  const [outcome, setOutcome] = useState<ApprovalOutcome | null>(null);
  const [loading, setLoading] = useState(true);
  const [loadError, setLoadError] = useState<ErrorState | null>(null);
  const [notice, setNotice] = useState<string | null>(null);
  const [scopes, setScopes] = useState<string[] | null>(null);
  const [permissions, setPermissions] = useState<string[] | null>(null);
  const alive = useRef(true);
  const loadRequest = useRef(0);
  const selectedIdRef = useRef<string | null>(null);
  const searchRef = useRef(searchParams);
  const reviewPaneRef = useRef<HTMLDivElement>(null);
  const focusReview = useRef(false);
  selectedIdRef.current = selectedId;
  searchRef.current = searchParams;

  useEffect(() => {
    if (selectedId && focusReview.current) {
      focusReview.current = false;
      reviewPaneRef.current?.focus();
    }
  }, [selectedId]);

  const clearSelectionQuery = () => {
    const next = new URLSearchParams(searchRef.current.toString());
    next.delete('run');
    next.delete('step');
    if (next.toString() !== searchRef.current.toString()) {
      setSearchParams(next, { replace: true });
    }
  };

  const select = (item: ApprovalItem) => {
    const id = approvalId(item.approval.runId, item.approval.stepId);
    selectedIdRef.current = id;
    focusReview.current = true;
    setSelectedId(id);
    setOutcome(null);
    setNotice(null);
    const next = new URLSearchParams(searchRef.current.toString());
    next.set('run', item.approval.runId);
    next.set('step', item.approval.stepId);
    searchRef.current = next;
    setSearchParams(next, { replace: true });
  };

  const loadQueue = async () => {
    if (!alive.current) {
      return;
    }
    const request = ++loadRequest.current;
    setLoading(true);
    try {
      const result = await loadApprovalQueue();
      if (!alive.current || request !== loadRequest.current) {
        return;
      }
      setLoadError(null);
      setItems(result.items);
      const messages: string[] = [];
      if (result.staleCount > 0) {
        messages.push(
          `${result.staleCount} waiting approval${
            result.staleCount === 1 ? '' : 's'
          } changed or closed and ${
            result.staleCount === 1 ? 'was' : 'were'
          } removed from the queue.`,
        );
      }
      if (result.unavailableCount > 0) {
        messages.push(
          `${result.unavailableCount} approval${
            result.unavailableCount === 1 ? '' : 's'
          } could not be loaded. Refresh to try again.`,
        );
      }

      const currentSelected = selectedIdRef.current;
      if (currentSelected) {
        const stillWaiting = result.items.some(
          (item) =>
            approvalId(item.approval.runId, item.approval.stepId) ===
            currentSelected,
        );
        if (!stillWaiting) {
          setSelectedId(null);
          clearSelectionQuery();
          messages.push(
            'This approval is no longer waiting. It may have been decided or closed.',
          );
        }
      } else {
        const runParam = searchRef.current.get('run');
        const stepParam = searchRef.current.get('step');
        if (runParam && stepParam) {
          const match = result.items.find(
            (item) =>
              item.approval.runId === runParam &&
              item.approval.stepId === stepParam,
          );
          if (match) {
            setSelectedId(
              approvalId(match.approval.runId, match.approval.stepId),
            );
            setOutcome(null);
          } else {
            messages.push(
              'That approval is no longer waiting. It may have been decided or closed.',
            );
          }
        }
      }
      setNotice(messages.length > 0 ? messages.join(' ') : null);
    } catch (cause) {
      if (alive.current && request === loadRequest.current) {
        setLoadError(errorState(cause, () => void loadQueue()));
      }
    } finally {
      if (alive.current && request === loadRequest.current) {
        setLoading(false);
      }
    }
  };

  useEffect(() => {
    alive.current = true;
    let active = true;
    void loadQueue();
    api
      .me()
      .then((identity) => {
        if (active) {
          setScopes(Array.isArray(identity.scopes) ? identity.scopes : null);
          setPermissions(
            Array.isArray(identity.permissions) ? identity.permissions : null,
          );
        }
      })
      .catch(() => {
        // Keep approval controls when the session cannot be read.
      });
    return () => {
      active = false;
      alive.current = false;
      loadRequest.current += 1;
    };
    // The queue loads once on entry and on explicit refresh.
  }, []);

  const handleDecided = (result: ApprovedDecision) => {
    const id = approvalId(
      result.item.approval.runId,
      result.item.approval.stepId,
    );
    selectedIdRef.current = null;
    setSelectedId(null);
    setItems((current) =>
      current.filter(
        (item) =>
          approvalId(item.approval.runId, item.approval.stepId) !== id,
      ),
    );
    clearSelectionQuery();
    setNotice(null);
    setOutcome({ kind: 'decision', ...result });
  };

  const handleClosed = (result: ClosedApproval) => {
    const id = approvalId(
      result.item.approval.runId,
      result.item.approval.stepId,
    );
    selectedIdRef.current = null;
    setSelectedId(null);
    setItems((current) =>
      current.filter(
        (item) =>
          approvalId(item.approval.runId, item.approval.stepId) !== id,
      ),
    );
    clearSelectionQuery();
    setNotice(null);
    setOutcome({ kind: 'closed', ...result });
  };

  const canApprove =
    scopes === null ||
    hasPermission(permissions, scopes, 'approval.review', 'approve');
  const selectedItem =
    selectedId === null
      ? null
      : items.find(
          (item) =>
            approvalId(item.approval.runId, item.approval.stepId) ===
            selectedId,
        ) ?? null;

  return (
    <section className="page">
      <PageHeader
        title="Approvals"
        description="Waiting approvals across all projects, oldest first."
        actions={
          <BusyButton
            busy={loading}
            busyLabel="Refreshing…"
            onClick={() => void loadQueue()}
          >
            Refresh
          </BusyButton>
        }
      />

      {loadError !== null && (
        <ErrorNotice
          error={loadError}
          retryBusy={loading}
          retryBusyLabel="Refreshing…"
        />
      )}
      {notice !== null && (
        <div className="notice notice-warning" role="status">
          <p>{notice}</p>
        </div>
      )}

      {loading && items.length === 0 && loadError === null && (
        <LoadingState label="Loading approvals…" />
      )}
      {!loading && items.length === 0 && loadError === null && (
        <EmptyState>No approvals are waiting.</EmptyState>
      )}

      {(items.length > 0 || outcome !== null) && (
        <div className="approvals-layout">
          <ApprovalQueueCard
            items={items}
            selectedId={outcome === null ? selectedId : null}
            onSelect={select}
          />
          <ApprovalWorkspace
            ref={reviewPaneRef}
            outcome={outcome}
            selectedItem={selectedItem}
            canApprove={canApprove}
            scopes={scopes}
            permissions={permissions}
            onDismiss={() => setOutcome(null)}
            onDecided={handleDecided}
            onClosed={handleClosed}
          />
        </div>
      )}
    </section>
  );
}
