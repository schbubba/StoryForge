interface StatusBadgeProps {
  status: string;
}

const labels: Record<string, string> = {
  queued: 'Queued',
  running: 'Running',
  waiting_for_approval: 'Waiting for approval',
  succeeded: 'Succeeded',
  failed: 'Failed',
  cancelled: 'Cancelled',
  skipped: 'Skipped',
  superseded: 'Superseded',
  approved: 'Approved',
  rejected: 'Rejected',
  changes_requested: 'Changes requested',
  partial: 'Partial',
  empty: 'Empty',
  requested: 'Pending',
  accepted: 'Accepted',
  rolled_back: 'Rolled back',
  completed: 'Completed',
  draft: 'Draft',
  published: 'Published',
  archived: 'Archived',
};

export function StatusBadge({ status }: StatusBadgeProps) {
  return (
    <span className={`badge badge-${status}`} title={status}>
      {labels[status] ?? status}
    </span>
  );
}
