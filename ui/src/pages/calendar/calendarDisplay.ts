import type {
  PlatformCalendarEntriesResponse,
  PlatformCalendarSourceStatus,
} from '../../api/calendarApi';

const SOURCE_LABELS: Record<string, string> = {
  native_event: 'Native event',
  commitment: 'Commitment',
  work_item: 'Work item',
  decision: 'Decision',
  reservation: 'Reservation',
  automation_trigger: 'Automation schedule',
};

const STATUS_LABELS: Record<string, string> = {
  confirmed: 'Confirmed',
  tentative: 'Tentative',
  cancelled: 'Cancelled',
  canceled: 'Cancelled',
  scheduled: 'Scheduled',
  active: 'Active',
  open: 'Open',
  pending: 'Pending',
  in_progress: 'In progress',
  blocked: 'Blocked',
  completed: 'Completed',
  complete: 'Completed',
  done: 'Done',
  fulfilled: 'Fulfilled',
  no_show: 'No-show',
  held: 'Held',
  expired: 'Expired',
  due: 'Due',
  overdue: 'Overdue',
  at_risk: 'At risk',
  failed: 'Failed',
  fired: 'Fired',
  skipped: 'Skipped',
  ok: 'OK',
  forbidden: 'No access',
  unavailable: 'Unavailable',
  truncated: 'Truncated',
};

export const OPERATIONAL_SOURCE_OPTIONS = [
  { type: 'commitment', label: 'Commitments', permission: 'operations.read' },
  { type: 'work_item', label: 'Work items', permission: 'operations.read' },
  { type: 'decision', label: 'Decisions', permission: 'operations.read' },
  { type: 'reservation', label: 'Reservations', permission: 'operations.read' },
  {
    type: 'automation_trigger',
    label: 'Automation schedules',
    permission: 'operations.rules.read',
  },
] as const;

export function sourceLabel(sourceType: string): string {
  return SOURCE_LABELS[sourceType] ?? sourceType.replace(/_/g, ' ');
}

export function statusLabel(status: string): string {
  if (!status) {
    return 'Unknown';
  }
  if (STATUS_LABELS[status]) {
    return STATUS_LABELS[status];
  }
  const text = status.replace(/_/g, ' ');
  return text.charAt(0).toUpperCase() + text.slice(1);
}

export function categoryLabel(category: string): string {
  if (!category) {
    return 'Entry';
  }
  const text = category.replace(/_/g, ' ');
  return text.charAt(0).toUpperCase() + text.slice(1);
}

const ACTION_LABELS: Record<string, string> = {
  open: 'Open in Operations',
  edit_in_calendar: 'Edit event',
  edit_in_owner: 'Edit in Operations',
  fulfill_commitment: 'Fulfill commitment',
  cancel_commitment: 'Cancel commitment',
  complete_work_item: 'Complete work item',
  cancel_work_item: 'Cancel work item',
  assign_work_item: 'Assign work item in Operations',
  decide: 'Record decision in Operations',
  confirm_reservation: 'Confirm reservation',
  move_reservation: 'Move reservation in Operations',
  cancel_reservation: 'Cancel reservation',
  fulfill_reservation: 'Fulfill reservation',
  mark_no_show: 'Mark no-show',
  retry_trigger: 'Retry trigger',
  toggle_trigger: 'Toggle trigger in Operations',
};

export const DIRECT_OWNER_ACTIONS = new Set<string>([
  'fulfill_commitment',
  'cancel_commitment',
  'complete_work_item',
  'cancel_work_item',
  'confirm_reservation',
  'cancel_reservation',
  'fulfill_reservation',
  'mark_no_show',
  'retry_trigger',
]);

export const OWNER_LINK_ACTIONS = new Set<string>([
  'open',
  'edit_in_owner',
  'assign_work_item',
  'decide',
  'move_reservation',
  'toggle_trigger',
]);

export const SUCCESS_MESSAGES: Record<string, string> = {
  fulfill_commitment: 'Commitment fulfilled.',
  cancel_commitment: 'Commitment cancelled.',
  complete_work_item: 'Work item completed.',
  cancel_work_item: 'Work item cancelled.',
  confirm_reservation: 'Reservation confirmed.',
  cancel_reservation: 'Reservation cancelled.',
  fulfill_reservation: 'Reservation fulfilled.',
  mark_no_show: 'Reservation marked as no-show.',
  retry_trigger: 'Trigger retry requested.',
};

export function actionLabel(action: string): string {
  return ACTION_LABELS[action] ?? action.replace(/_/g, ' ');
}

export function sourceStatusSummary(
  statuses: PlatformCalendarSourceStatus[],
): string[] {
  return statuses
    .filter((item) => item.status !== 'ok')
    .map((item) => `${sourceLabel(item.source)}: ${statusLabel(item.status)}`);
}

export function partialResultMessage(
  response: PlatformCalendarEntriesResponse,
): string | null {
  const details = sourceStatusSummary(response.sourceStatus);
  if (details.length === 0 && !response.truncated) {
    return null;
  }
  const parts = [...details];
  if (response.truncated && !details.some((item) => item.includes('Truncated'))) {
    parts.push('Results were truncated');
  }
  return `Some calendar sources are incomplete. ${parts.join('; ')}.`;
}
