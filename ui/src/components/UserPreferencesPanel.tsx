import { useRef, useState } from 'react';
import {
  api,
  type UserPreferences,
  type UserPreferencesUpdateRequest,
} from '../api/client';
import { adminPermissionText } from '../lib/hostOperations';
import { useSessionPermissions } from '../lib/sessionPermissions';
import { useAlive, useAsyncLoad } from '../lib/useAsyncLoad';
import {
  BusyButton,
  ErrorNotice,
  LoadingState,
  errorState,
  type ErrorState,
} from './Feedback';

type PreferenceValues = {
  locale: string;
  timezone: string;
  theme: string;
  defaultProvider: string;
  defaultModel: string;
  defaultReviewer: string;
};

const emptyValues: PreferenceValues = {
  locale: '',
  timezone: '',
  theme: '',
  defaultProvider: '',
  defaultModel: '',
  defaultReviewer: '',
};

function valuesFrom(preferences: UserPreferences): PreferenceValues {
  return {
    locale: preferences.locale ?? '',
    timezone: preferences.timezone ?? '',
    theme: preferences.theme ?? '',
    defaultProvider: preferences.defaultProvider ?? '',
    defaultModel: preferences.defaultModel ?? '',
    defaultReviewer: preferences.defaultReviewer ?? '',
  };
}

function requestFrom(values: PreferenceValues): UserPreferencesUpdateRequest {
  const clean = (value: string) => value.trim() || null;
  return {
    locale: clean(values.locale),
    timezone: clean(values.timezone),
    theme: clean(values.theme),
    defaultProvider: clean(values.defaultProvider),
    defaultModel: clean(values.defaultModel),
    defaultReviewer: clean(values.defaultReviewer),
  };
}

export function UserPreferencesPanel() {
  const { scopes, selfService: admin } = useSessionPermissions();
  const { data, setData, error: loadError, busy } = useAsyncLoad(
    api.getUserPreferences,
  );
  const alive = useAlive();
  const busyRef = useRef(false);
  const [draft, setDraft] = useState<PreferenceValues | null>(null);
  const [saveBusy, setSaveBusy] = useState(false);
  const [saveError, setSaveError] = useState<ErrorState | null>(null);
  const [saved, setSaved] = useState<string | null>(null);
  const values = draft ?? (data !== null ? valuesFrom(data) : emptyValues);

  const save = async (event: React.FormEvent) => {
    event.preventDefault();
    if (busyRef.current || !alive.current) {
      return;
    }
    busyRef.current = true;
    setSaveBusy(true);
    setSaveError(null);
    setSaved(null);
    try {
      const updated = await api.updateUserPreferences(requestFrom(values));
      if (!alive.current) {
        return;
      }
      setData(updated);
      setDraft(null);
      setSaved('Preferences saved.');
    } catch (cause) {
      if (alive.current) {
        setSaveError(errorState(cause));
      }
    } finally {
      busyRef.current = false;
      if (alive.current) {
        setSaveBusy(false);
      }
    }
  };

  const field = (
    key: keyof PreferenceValues,
    label: string,
    placeholder?: string,
  ) => (
    <label className="field">
      <span>{label}</span>
      <input
        type="text"
        value={values[key]}
        placeholder={placeholder}
        onChange={(event) => {
          setSaved(null);
          setDraft({ ...values, [key]: event.target.value });
        }}
      />
    </label>
  );

  return (
    <section className="card" aria-labelledby="preferences-heading">
      <h2 id="preferences-heading" tabIndex={-1}>
        Preferences
      </h2>
      <p className="muted small">
        Safe personal preferences only. Credentials and host configuration stay
        host-wide.
      </p>

      {loadError !== null && <ErrorNotice error={loadError} />}
      {busy && data === null && <LoadingState label="Loading preferences…" />}
      {saveError !== null && (
        <ErrorNotice title="Preferences not saved" error={saveError} />
      )}
      {saved !== null && (
        <p className="notice notice-success" role="status">
          {saved}
        </p>
      )}

      {data !== null &&
        (admin ? (
          <form noValidate onSubmit={(event) => void save(event)}>
            {field('locale', 'Locale', 'en-US')}
            {field('timezone', 'Timezone', 'UTC')}
            {field('theme', 'Theme', 'system')}
            {field('defaultProvider', 'Default provider', 'openai')}
            {field('defaultModel', 'Default model', 'gpt-4.1')}
            {field('defaultReviewer', 'Default reviewer', 'reviewer')}
            <BusyButton
              type="submit"
              className="primary"
              busy={saveBusy}
              busyLabel="Saving…"
            >
              Save preferences
            </BusyButton>
          </form>
        ) : (
          <>
            <dl className="facts">
              <dt>Locale</dt>
              <dd>{data.locale ?? 'Not set'}</dd>
              <dt>Timezone</dt>
              <dd>{data.timezone ?? 'Not set'}</dd>
              <dt>Theme</dt>
              <dd>{data.theme ?? 'Not set'}</dd>
              <dt>Default provider</dt>
              <dd>{data.defaultProvider ?? 'Not set'}</dd>
              <dt>Default model</dt>
              <dd>{data.defaultModel ?? 'Not set'}</dd>
              <dt>Default reviewer</dt>
              <dd>{data.defaultReviewer ?? 'Not set'}</dd>
            </dl>
            {scopes !== null && (
              <p className="muted small">
                {adminPermissionText('Changing preferences', scopes)}
              </p>
            )}
          </>
        ))}
    </section>
  );
}
