import { useCallback, useEffect, useState } from 'react';
import {
  calendarApi,
  type PlatformCalendar,
  type PlatformCalendarBinding,
  type PlatformCalendarConflict,
  type PlatformCalendarConnection,
  type PlatformCalendarFeed,
  type PlatformCalendarFeedPreview,
  type PlatformCalendarGoogleStart,
  type PlatformCalendarSyncStatus,
} from '../../api/calendarApi';
import { ErrorNotice, errorState, type ErrorState } from '../../components/Feedback';

const FEED_FIELDS = [
  { id: 'description', label: 'Description' },
  { id: 'location', label: 'Location' },
  { id: 'reminders', label: 'Reminders' },
];

interface CalendarSharingPanelProps {
  calendars: PlatformCalendar[];
  onClose: () => void;
}

export function CalendarSharingPanel({
  calendars,
  onClose,
}: CalendarSharingPanelProps) {
  const activeCalendars = calendars.filter((calendar) => calendar.status === 'active');
  const [feedCalendarId, setFeedCalendarId] = useState(activeCalendars[0]?.calendarId ?? '');
  const [connectionCalendarId, setConnectionCalendarId] = useState(
    activeCalendars[0]?.calendarId ?? '',
  );
  const [fields, setFields] = useState<string[]>(['title']);
  const [feeds, setFeeds] = useState<PlatformCalendarFeed[]>([]);
  const [preview, setPreview] = useState<PlatformCalendarFeedPreview | null>(null);
  const [issuedUrl, setIssuedUrl] = useState<string | null>(null);
  const [issuedFeedId, setIssuedFeedId] = useState<string | null>(null);
  const [connections, setConnections] = useState<PlatformCalendarConnection[]>([]);
  const [bindings, setBindings] = useState<Record<string, PlatformCalendarBinding[]>>({});
  const [syncStatus, setSyncStatus] = useState<PlatformCalendarSyncStatus | null>(null);
  const [conflicts, setConflicts] = useState<PlatformCalendarConflict[]>([]);
  const [googleStart, setGoogleStart] = useState<PlatformCalendarGoogleStart | null>(null);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<ErrorState | null>(null);
  const [notice, setNotice] = useState('');

  const load = useCallback(async () => {
    setBusy(true);
    setError(null);
    try {
      const [feedList, connectionList, status, conflictList] = await Promise.all([
        calendarApi.feeds(),
        calendarApi.connections(),
        calendarApi.syncStatus(),
        calendarApi.conflicts(),
      ]);
      setFeeds(feedList.feeds);
      setConnections(connectionList.connections);
      setSyncStatus(status);
      setConflicts(conflictList.conflicts);
      const entries = await Promise.all(
        connectionList.connections.map(async (connection) => [
          connection.connectionId,
          (await calendarApi.bindings(connection.connectionId)).bindings,
        ] as const),
      );
      setBindings(Object.fromEntries(entries));
    } catch (cause) {
      setError(errorState(cause, () => void load()));
    } finally {
      setBusy(false);
    }
  }, []);

  useEffect(() => {
    void load();
  }, [load]);

  useEffect(() => {
    if (!feedCalendarId && activeCalendars[0]) {
      setFeedCalendarId(activeCalendars[0].calendarId);
    }
    if (!connectionCalendarId && activeCalendars[0]) {
      setConnectionCalendarId(activeCalendars[0].calendarId);
    }
  }, [activeCalendars, connectionCalendarId, feedCalendarId]);

  const toggleField = (field: string) => {
    setFields((current) =>
      current.includes(field)
        ? current.filter((item) => item !== field)
        : [...current, field],
    );
  };

  async function previewFeed() {
    setBusy(true);
    setError(null);
    try {
      setPreview(await calendarApi.previewFeed(feedCalendarId, fields));
    } catch (cause) {
      setError(errorState(cause));
    } finally {
      setBusy(false);
    }
  }

  async function createFeed() {
    setBusy(true);
    setError(null);
    try {
      const created = await calendarApi.createFeed(feedCalendarId, fields);
      setIssuedUrl(created.feedUrl ?? null);
      setIssuedFeedId(created.feedId);
      setNotice('Feed created. Copy the URL now; it will not be shown again.');
      await load();
    } catch (cause) {
      setError(errorState(cause));
    } finally {
      setBusy(false);
    }
  }

  async function updateFeed(feed: PlatformCalendarFeed) {
    setBusy(true);
    setError(null);
    try {
      const updated = await calendarApi.updateFeed(
        feed.feedId,
        feed.fields,
        `"${feed.feedId}-v${feed.version}"`,
      );
      setIssuedUrl(null);
      setNotice(
        updated.feedUrl
          ? 'Feed updated. Expanding fields rotated the URL; use the new URL.'
          : 'Feed selection updated.',
      );
      await load();
    } catch (cause) {
      setError(errorState(cause));
    } finally {
      setBusy(false);
    }
  }

  async function rotateFeed(feed: PlatformCalendarFeed) {
    setBusy(true);
    setError(null);
    try {
      const rotated = await calendarApi.rotateFeed(
        feed.feedId,
        `"${feed.feedId}-v${feed.version}"`,
      );
      setIssuedUrl(rotated.feedUrl ?? null);
      setIssuedFeedId(rotated.feedId);
      setNotice('Feed token rotated. Existing subscribers must re-add the new URL.');
      await load();
    } catch (cause) {
      setError(errorState(cause));
    } finally {
      setBusy(false);
    }
  }

  async function revokeFeed(feed: PlatformCalendarFeed) {
    setBusy(true);
    setError(null);
    try {
      await calendarApi.revokeFeed(
        feed.feedId,
        `"${feed.feedId}-v${feed.version}"`,
      );
      if (issuedFeedId === feed.feedId) {
        setIssuedUrl(null);
      }
      setNotice('Feed revoked. Cached copies already downloaded may still remain.');
      await load();
    } catch (cause) {
      setError(errorState(cause));
    } finally {
      setBusy(false);
    }
  }

  async function copyIssuedUrl() {
    if (!issuedUrl) {
      return;
    }
    try {
      await navigator.clipboard.writeText(`${window.location.origin}${issuedUrl}`);
      setNotice('Feed URL copied.');
    } catch {
      setNotice('Could not copy automatically. Copy the URL below now.');
    }
  }

  async function startGoogle() {
    setBusy(true);
    setError(null);
    try {
      setGoogleStart(await calendarApi.startGoogleConnection('/calendar?tab=connections'));
      setNotice('Review the consent text, then continue to Google consent.');
    } catch (cause) {
      setError(errorState(cause));
    } finally {
      setBusy(false);
    }
  }

  async function connectBinding(connection: PlatformCalendarConnection) {
    setBusy(true);
    setError(null);
    try {
      await calendarApi.createBinding(connection.connectionId, connectionCalendarId);
      setNotice('A dedicated secondary Google calendar is bound.');
      await load();
    } catch (cause) {
      setError(errorState(cause));
    } finally {
      setBusy(false);
    }
  }

  async function syncNow(connection: PlatformCalendarConnection) {
    setBusy(true);
    setError(null);
    try {
      const result = await calendarApi.syncConnection(connection.connectionId);
      setNotice(
        result.skipped.length > 0
          ? `Sync ran. ${result.skipped.length} unsupported event(s) were skipped.`
          : 'Sync ran.',
      );
      await load();
    } catch (cause) {
      setError(errorState(cause));
    } finally {
      setBusy(false);
    }
  }

  async function pauseBinding(binding: PlatformCalendarBinding) {
    setBusy(true);
    setError(null);
    try {
      const next = binding.status === 'active' ? 'paused' : 'active';
      await calendarApi.updateBinding(
        binding.bindingId,
        next,
        `"${binding.bindingId}-v${binding.version}"`,
      );
      await load();
    } catch (cause) {
      setError(errorState(cause));
    } finally {
      setBusy(false);
    }
  }

  async function disconnect(connection: PlatformCalendarConnection) {
    setBusy(true);
    setError(null);
    try {
      await calendarApi.disconnectConnection(
        connection.connectionId,
        `"${connection.connectionId}-v${connection.version}"`,
      );
      setNotice(
        'Google connection disconnected. Sync stopped; copies in Google Calendar were not deleted.',
      );
      await load();
    } catch (cause) {
      setError(errorState(cause));
    } finally {
      setBusy(false);
    }
  }

  async function resolveConflict(
    conflict: PlatformCalendarConflict,
    resolution: 'local' | 'external',
  ) {
    setBusy(true);
    setError(null);
    try {
      await calendarApi.resolveConflict(
        conflict.conflictId,
        resolution,
        `"${conflict.conflictId}-v${conflict.version}"`,
      );
      setNotice(
        resolution === 'local'
          ? 'Conflict resolved with StoryForge; the change will sync to Google.'
          : 'Conflict resolved with Google; StoryForge now reflects the Google event.',
      );
      await load();
    } catch (cause) {
      setError(errorState(cause));
    } finally {
      setBusy(false);
    }
  }

  return (
    <section className="card calendar-sharing" role="dialog" aria-label="Sharing and sync">
      <div className="section-header">
        <h2>Sharing and sync</h2>
        <button type="button" onClick={onClose}>
          Close
        </button>
      </div>
      {error && <ErrorNotice error={error} title="Sharing request failed" />}
      {notice && (
        <p className="notice" role="status">
          {notice}
        </p>
      )}

      <section aria-labelledby="calendar-feeds-heading">
        <h3 id="calendar-feeds-heading">Calendar feeds</h3>
        <p>
          Anyone with the feed URL can read the published calendar. Published range:
          the past 30 days through the next 366 days. Stored-private events, meeting
          URLs, attendees and operational notes are excluded. Revoking stops future
          fetches but cannot erase cached copies.
        </p>
        <label>
          Calendar
          <select
            value={feedCalendarId}
            onChange={(event) => setFeedCalendarId(event.target.value)}
          >
            {activeCalendars.map((calendar) => (
              <option key={calendar.calendarId} value={calendar.calendarId}>
                {calendar.name}
              </option>
            ))}
          </select>
        </label>
        <fieldset>
          <legend>Published fields</legend>
          <label>
            <input type="checkbox" checked readOnly /> Title (required)
          </label>
          {FEED_FIELDS.map((field) => (
            <label key={field.id}>
              <input
                type="checkbox"
                checked={fields.includes(field.id)}
                onChange={() => toggleField(field.id)}
              />
              {field.label}
            </label>
          ))}
        </fieldset>
        <div className="actions">
          <button type="button" disabled={busy || !feedCalendarId} onClick={() => void previewFeed()}>
            Preview feed
          </button>
          <button type="button" disabled={busy || !feedCalendarId} onClick={() => void createFeed()}>
            Create feed
          </button>
        </div>
        {preview && (
          <div aria-label="Feed preview" role="region">
            <p>
              {preview.entryCount} entr{preview.entryCount === 1 ? 'y' : 'ies'} ·{' '}
              {preview.excludedPrivateCount} private event(s) excluded
              {preview.truncated ? ' · truncated at feed limits' : ''}
            </p>
            <ul>
              {preview.entries.slice(0, 10).map((entry) => (
                <li key={entry.eventId}>{entry.title}</li>
              ))}
            </ul>
          </div>
        )}
        {issuedUrl && (
          <div className="notice" role="status">
            <p>Store this URL now. It is shown once and cannot be recovered later.</p>
            <code>{`${window.location.origin}${issuedUrl}`}</code>
            <button type="button" onClick={() => void copyIssuedUrl()}>
              Copy feed URL
            </button>
          </div>
        )}
        <ul>
          {feeds.map((feed) => {
            const calendarName =
              calendars.find((calendar) => calendar.calendarId === feed.calendarId)?.name ??
              feed.calendarId;
            return (
              <li key={feed.feedId}>
                <strong>{calendarName}</strong> · {feed.status} · fields:{' '}
                {feed.fields.join(', ')}
                {feed.status === 'active' && (
                  <>
                    {' '}
                    <button
                      type="button"
                      disabled={busy}
                      onClick={() => void rotateFeed(feed)}
                    >
                      Rotate feed
                    </button>{' '}
                    <button
                      type="button"
                      disabled={busy}
                      onClick={() => void updateFeed(feed)}
                    >
                      Update feed fields
                    </button>{' '}
                    <button
                      type="button"
                      disabled={busy}
                      onClick={() => void revokeFeed(feed)}
                    >
                      Revoke feed
                    </button>
                  </>
                )}
              </li>
            );
          })}
        </ul>
      </section>

      <section aria-labelledby="connected-calendars-heading">
        <h3 id="connected-calendars-heading">Connected calendars</h3>
        <p>
          StoryForge creates a dedicated secondary Google calendar for the selected
          StoryForge calendar. Only selected native single and all-day events sync.
          Disconnecting stops sync but does not silently delete copies already stored
          in Google Calendar.
        </p>
        <label>
          Calendar to bind
          <select
            value={connectionCalendarId}
            onChange={(event) => setConnectionCalendarId(event.target.value)}
          >
            {activeCalendars.map((calendar) => (
              <option key={calendar.calendarId} value={calendar.calendarId}>
                {calendar.name}
              </option>
            ))}
          </select>
        </label>
        <div className="actions">
          <button type="button" disabled={busy} onClick={() => void startGoogle()}>
            Connect Google Calendar
          </button>
          <button type="button" disabled={busy} onClick={() => void load()}>
            Refresh sharing status
          </button>
        </div>
        {googleStart && (
          <div className="notice">
            <p>{googleStart.consentText}</p>
            <p>
              Scope: <code>calendar.app.created</code>
            </p>
            <a href={googleStart.authorizationUrl} rel="noreferrer">
              Continue to Google consent
            </a>
            <p>After consent, return to Calendar and refresh sharing status.</p>
          </div>
        )}
        <ul>
          {connections.map((connection) => {
            const connectionBindings = bindings[connection.connectionId] ?? [];
            const status = syncStatus?.connections.find(
              (item) => item.connectionId === connection.connectionId,
            );
            return (
              <li key={connection.connectionId}>
                <strong>{connection.provider}</strong> · {connection.ownerType} ·{' '}
                {connection.status}
                {connection.status === 'connected' && (
                  <>
                    {' '}
                    <button
                      type="button"
                      disabled={busy || !connectionCalendarId}
                      onClick={() => void connectBinding(connection)}
                    >
                      Bind secondary calendar
                    </button>{' '}
                    <button
                      type="button"
                      disabled={busy}
                      onClick={() => void syncNow(connection)}
                    >
                      Sync now
                    </button>{' '}
                    <button
                      type="button"
                      disabled={busy}
                      onClick={() => void disconnect(connection)}
                    >
                      Disconnect Google
                    </button>
                  </>
                )}
                {connectionBindings.length > 0 && (
                  <ul>
                    {connectionBindings.map((binding) => {
                      const bindingStatus = status?.bindings.find(
                        (item) => item.bindingId === binding.bindingId,
                      );
                      return (
                        <li key={binding.bindingId}>
                          {binding.direction} · {binding.status} · pending{' '}
                          {bindingStatus?.pendingCount ?? 0} · unknown{' '}
                          {bindingStatus?.unknownCount ?? 0} · failed{' '}
                          {bindingStatus?.failedCount ?? 0} · conflicts{' '}
                          {bindingStatus?.conflictCount ?? 0} · unsupported skipped{' '}
                          {bindingStatus?.skippedUnsupportedCount ?? 0}
                          {bindingStatus?.lastErrorCode
                            ? ` · ${bindingStatus.lastErrorCode}`
                            : ''}{' '}
                          <button
                            type="button"
                            disabled={busy || binding.status === 'disabled'}
                            onClick={() => void pauseBinding(binding)}
                          >
                            {binding.status === 'active' ? 'Pause binding' : 'Resume binding'}
                          </button>
                        </li>
                      );
                    })}
                  </ul>
                )}
              </li>
            );
          })}
        </ul>
      </section>

      <section aria-labelledby="sync-conflicts-heading">
        <h3 id="sync-conflicts-heading">Sync conflicts</h3>
        {conflicts.length === 0 ? (
          <p>No open conflicts.</p>
        ) : (
          <ul>
            {conflicts.map((conflict) => (
              <li key={conflict.conflictId}>
                Changed fields: {conflict.fields.join(', ')}{' '}
                <button
                  type="button"
                  disabled={busy}
                  onClick={() => void resolveConflict(conflict, 'local')}
                >
                  Keep StoryForge
                </button>{' '}
                <button
                  type="button"
                  disabled={busy}
                  onClick={() => void resolveConflict(conflict, 'external')}
                >
                  Keep Google
                </button>
              </li>
            ))}
          </ul>
        )}
      </section>
    </section>
  );
}
