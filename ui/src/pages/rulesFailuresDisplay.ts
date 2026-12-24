import type { RuleTriggerDefinition } from '../api/operationsApi';
import { formatDateTime } from './operations/shared';

export function triggerSummary(definition: RuleTriggerDefinition): string {
  if (definition.kind === 'event') {
    return `Event ${definition.eventType ?? '—'} from ${definition.source ?? 'any source'}`;
  }
  if (definition.fixedAt) {
    return `Fixed at ${formatDateTime(definition.fixedAt)}`;
  }
  if (definition.intervalSeconds) {
    return `Every ${definition.intervalSeconds}s${definition.timeZone ? ` (${definition.timeZone})` : ''}`;
  }
  if (definition.daysOfWeek?.length || definition.localTime) {
    return `Weekly ${(definition.daysOfWeek ?? []).join(', ') || '—'} at ${definition.localTime ?? '—'}${definition.timeZone ? ` (${definition.timeZone})` : ''}`;
  }
  if (definition.reference) {
    const offset = definition.offsetSeconds ?? 0;
    return `${offset >= 0 ? '+' : ''}${offset}s from ${definition.reference}${definition.referenceId ? ` (${definition.referenceId})` : ''}`;
  }
  return definition.kind;
}

export function errorText(cause: unknown, fallback: string): string {
  return cause instanceof Error ? cause.message : fallback;
}

export function ruleLabel(
  ruleNames: ReadonlyMap<string, string>,
  ruleId: string,
  version?: number,
): string {
  const name = ruleNames.get(ruleId) ?? ruleId;
  return version ? `${name} v${version}` : name;
}
