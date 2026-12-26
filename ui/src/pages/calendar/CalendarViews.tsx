import type { KeyboardEvent, ReactNode } from 'react';
import type { PlatformCalendarEntry } from '../../api/calendarApi';
import { EmptyState } from '../../components/Feedback';
import {
  entriesOnDateKey,
  formatDateKey,
  formatEntryWhen,
  sortEntries,
  type CalendarView,
} from '../../lib/calendarDates';
import { sourceLabel, statusLabel } from './calendarDisplay';

interface EntryButtonProps {
  entry: PlatformCalendarEntry;
  displayTimeZone: string;
  selected: boolean;
  compact?: boolean;
  onSelect: (entryId: string) => void;
}

export function EntryButton({
  entry,
  displayTimeZone,
  selected,
  compact = false,
  onSelect,
}: EntryButtonProps) {
  const busy = entry.visibility === 'busy';
  const operational = entry.entryType !== 'native_event';
  const title = busy ? 'Busy' : entry.title;
  const when = formatEntryWhen(entry, displayTimeZone);
  const whenText = compact ? when.split(' · ').slice(-1)[0] : when;
  const source = sourceLabel(entry.entryType);
  const status = statusLabel(entry.status);
  const label = compact
    ? `${title}, ${source}, ${status}${busy ? ', Private' : ''}, ${whenText}${operational ? ', Operations record' : ''}`
    : `${title}, ${source}, ${status}${busy ? ', Private · Busy' : ''}${operational ? ', Operations record' : ''}, ${when}`;
  return (
    <button
      type="button"
      className={`calendar-entry${compact ? ' calendar-entry-compact' : ''}${selected ? ' selected' : ''}${busy ? ' calendar-entry-busy' : ''}${operational ? ' calendar-entry-operational' : ''}`}
      aria-label={label}
      aria-pressed={selected}
      onClick={() => onSelect(entry.entryId)}
    >
      <span className="calendar-entry-title">{title}</span>{' '}
      {!compact && (
        <span className="calendar-entry-meta">
          <span className="badge calendar-source-badge">{source}</span>{' '}
          <span className={`badge calendar-status-badge status-${entry.status}`}>
            {status}
          </span>{' '}
          {busy && <span className="badge">Private · Busy</span>}{' '}
          {operational && (
            <span className="calendar-owner-cue">Operations record</span>
          )}{' '}
        </span>
      )}
      {compact && (
        <span className="calendar-entry-meta">
          <span className="badge calendar-source-badge">{source}</span>{' '}
          <span className={`badge calendar-status-badge status-${entry.status}`}>
            {status}
          </span>{' '}
          {busy && <span className="badge">Private</span>}{' '}
        </span>
      )}
      <span className="calendar-entry-when small muted">{whenText}</span>
    </button>
  );
}

function EntryList({
  entries,
  displayTimeZone,
  selectedEntryId,
  onSelectEntry,
}: {
  entries: PlatformCalendarEntry[];
  displayTimeZone: string;
  selectedEntryId: string | null;
  onSelectEntry: (entryId: string) => void;
}) {
  if (entries.length === 0) {
    return <EmptyState>No entries in this range.</EmptyState>;
  }
  return (
    <ul className="calendar-agenda-list">
      {entries.map((entry) => (
        <li key={entry.entryId}>
          <EntryButton
            entry={entry}
            displayTimeZone={displayTimeZone}
            selected={selectedEntryId === entry.entryId}
            onSelect={onSelectEntry}
          />
        </li>
      ))}
    </ul>
  );
}

function handleGridKeyDown(
  event: KeyboardEvent<HTMLDivElement>,
  dayCount: number,
  allowVertical: boolean,
  onEscapeToAgenda: () => void,
) {
  const target = event.target as HTMLElement;
  if (!target.dataset.calendarDay) {
    return;
  }
  if (event.key === 'Escape') {
    event.preventDefault();
    onEscapeToAgenda();
    return;
  }
  const index = Number(target.dataset.index);
  if (Number.isNaN(index)) {
    return;
  }
  let nextIndex: number | null = null;
  if (event.key === 'ArrowRight') {
    nextIndex = index + 1;
  } else if (event.key === 'ArrowLeft') {
    nextIndex = index - 1;
  } else if (allowVertical && event.key === 'ArrowDown') {
    nextIndex = index + 7;
  } else if (allowVertical && event.key === 'ArrowUp') {
    nextIndex = index - 7;
  } else if (event.key === 'Home') {
    nextIndex = index - (index % 7);
  } else if (event.key === 'End') {
    nextIndex = index - (index % 7) + 6;
  }
  if (nextIndex === null || nextIndex < 0 || nextIndex >= dayCount) {
    return;
  }
  event.preventDefault();
  const next = event.currentTarget.querySelector<HTMLButtonElement>(
    `[data-calendar-day][data-index="${nextIndex}"]`,
  );
  next?.focus();
}

interface CalendarViewsProps {
  entries: PlatformCalendarEntry[];
  view: CalendarView;
  selectedDateKey: string;
  dayKeys: string[];
  startDateKey: string;
  displayTimeZone: string;
  selectedEntryId: string | null;
  onSelectEntry: (entryId: string) => void;
  onSelectDate: (dateKey: string) => void;
  onEscapeToAgenda: () => void;
}

export function CalendarViews({
  entries,
  view,
  selectedDateKey,
  dayKeys,
  startDateKey,
  displayTimeZone,
  selectedEntryId,
  onSelectEntry,
  onSelectDate,
  onEscapeToAgenda,
}: CalendarViewsProps) {
  const renderGridCell = (
    dayKey: string,
    index: number,
    maxEntries?: number,
  ): ReactNode => {
    const dayEntries = entriesOnDateKey(entries, dayKey, displayTimeZone);
    const visible =
      maxEntries === undefined ? dayEntries : dayEntries.slice(0, maxEntries);
    const remaining = dayEntries.length - visible.length;
    const inMonth = dayKey.slice(0, 7) === selectedDateKey.slice(0, 7);
    const monthLayout = maxEntries !== undefined;
    const weekday = formatDateKey(dayKey, { weekday: 'short' });
    const dayNumber = formatDateKey(dayKey, {
      month: monthLayout ? undefined : 'short',
      day: 'numeric',
    });
    const monthName = formatDateKey(dayKey, { month: 'long' });
    const year = formatDateKey(dayKey, { year: 'numeric' });
    const countText = `${dayEntries.length} ${dayEntries.length === 1 ? 'entry' : 'entries'}`;
    const dayLabel = monthLayout
      ? `${weekday}, ${dayNumber} ${monthName} ${year}, ${countText}${dayKey === selectedDateKey ? ', selected date' : ''}`
      : `${weekday}, ${dayNumber}, ${year}, ${countText}${dayKey === selectedDateKey ? ', selected date' : ''}`;
    return (
      <div
        role="gridcell"
        key={dayKey}
        className={`calendar-day-cell${dayKey === selectedDateKey ? ' selected' : ''}${monthLayout && !inMonth ? ' outside-month' : ''}`}
      >
        <button
          type="button"
          className="calendar-day-button"
          data-calendar-day="true"
          data-index={index}
          aria-label={dayLabel}
          aria-current={dayKey === selectedDateKey ? 'date' : undefined}
          onClick={() => onSelectDate(dayKey)}
        >
          <span className="calendar-weekday">{weekday}</span>{' '}
          <span className="calendar-day-number">{dayNumber}</span>
        </button>
        <div className="calendar-cell-entries">
          {visible.map((entry) => (
            <EntryButton
              key={entry.entryId}
              entry={entry}
              displayTimeZone={displayTimeZone}
              selected={selectedEntryId === entry.entryId}
              compact
              onSelect={onSelectEntry}
            />
          ))}
          {remaining > 0 && (
            <p className="calendar-more small muted">
              +{remaining} more {remaining === 1 ? 'entry' : 'entries'}
            </p>
          )}
        </div>
      </div>
    );
  };

  if (view === 'day') {
    const date = formatDateKey(selectedDateKey, {
      weekday: 'long',
      month: 'long',
      day: 'numeric',
      year: 'numeric',
    });
    const dayEntries = entriesOnDateKey(
      entries,
      selectedDateKey,
      displayTimeZone,
    );
    return (
      <section className="card calendar-view" aria-label="Day view">
        <h2>{date}</h2>
        {dayEntries.length === 0 ? (
          <EmptyState>No entries on this day.</EmptyState>
        ) : (
          <ul className="calendar-agenda-list">
            {dayEntries.map((entry) => (
              <li key={entry.entryId}>
                <EntryButton
                  entry={entry}
                  displayTimeZone={displayTimeZone}
                  selected={selectedEntryId === entry.entryId}
                  onSelect={onSelectEntry}
                />
              </li>
            ))}
          </ul>
        )}
      </section>
    );
  }

  if (view === 'week') {
    const start = formatDateKey(dayKeys[0], {
      weekday: 'long',
      month: 'long',
      day: 'numeric',
      year: 'numeric',
    });
    const end = formatDateKey(dayKeys[dayKeys.length - 1], {
      month: 'long',
      day: 'numeric',
      year: 'numeric',
    });
    return (
      <section className="card calendar-view" aria-label="Week view">
        <h2>
          Week of {start} – {end}
        </h2>
        <p className="small muted calendar-keyboard-hint">
          Arrow keys move between days. Press Escape to go to the agenda.
        </p>
        <div
          className="calendar-grid calendar-week-grid"
          role="grid"
          aria-label="Week calendar"
          onKeyDown={(event) =>
            handleGridKeyDown(event, dayKeys.length, false, onEscapeToAgenda)
          }
        >
          <div className="calendar-grid-row" role="row">
            {dayKeys.map((dayKey, index) => renderGridCell(dayKey, index))}
          </div>
        </div>
      </section>
    );
  }

  if (view === 'month') {
    const monthLabel = formatDateKey(`${selectedDateKey.slice(0, 7)}-01`, {
      month: 'long',
      year: 'numeric',
    });
    const sorted = sortEntries(entries, displayTimeZone);
    const rowCount = Math.ceil(dayKeys.length / 7);
    return (
      <section className="card calendar-view" aria-label="Month view">
        <h2>{monthLabel}</h2>
        <p className="small muted calendar-keyboard-hint">
          Arrow keys move between days. Press Escape to go to the agenda.
        </p>
        <div
          className="calendar-grid calendar-month-grid"
          role="grid"
          aria-label={`Month calendar for ${monthLabel}`}
          onKeyDown={(event) =>
            handleGridKeyDown(event, dayKeys.length, true, onEscapeToAgenda)
          }
        >
          {Array.from({ length: rowCount }, (_, rowIndex) => (
            <div className="calendar-grid-row" role="row" key={rowIndex}>
              {dayKeys
                .slice(rowIndex * 7, rowIndex * 7 + 7)
                .map((dayKey, columnIndex) =>
                  renderGridCell(dayKey, rowIndex * 7 + columnIndex, 3),
                )}
            </div>
          ))}
        </div>
        <div className="calendar-month-agenda">
          <h3>Entries in this month view</h3>
          <EntryList
            entries={sorted}
            displayTimeZone={displayTimeZone}
            selectedEntryId={selectedEntryId}
            onSelectEntry={onSelectEntry}
          />
        </div>
      </section>
    );
  }

  const rangeStart = formatDateKey(startDateKey, {
    month: 'short',
    day: 'numeric',
    year: 'numeric',
  });
  const rangeEnd = formatDateKey(
    dayKeys[dayKeys.length - 1] ?? startDateKey,
    { month: 'short', day: 'numeric', year: 'numeric' },
  );
  return (
    <section className="card calendar-view" aria-label="Agenda view">
      <h2 id="calendar-agenda-heading" tabIndex={-1}>
        Agenda
      </h2>
      <p className="small muted">
        {rangeStart} – {rangeEnd}
      </p>
      <EntryList
        entries={sortEntries(entries, displayTimeZone)}
        displayTimeZone={displayTimeZone}
        selectedEntryId={selectedEntryId}
        onSelectEntry={onSelectEntry}
      />
    </section>
  );
}
