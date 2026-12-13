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
  approved: 'Approved',
  rejected: 'Rejected',
};

export function StatusBadge({ status }: StatusBadgeProps) {
  return (
    <span className={`badge badge-${status}`} title={status}>
      {labels[status] ?? status}
    </span>
  );
}
