import { useRef, useState } from 'react';
import { api, type ApiToken, type CreatedToken } from '../api/client';
import { when } from '../lib/format';
import { useAlive, useAsyncLoad } from '../lib/useAsyncLoad';
import { ConfirmDialog } from './ConfirmDialog';
import {
  BusyButton,
  EmptyState,
  ErrorNotice,
  LoadingState,
  errorState,
  messageError,
  type ErrorState,
} from './Feedback';

export function ApiTokensPanel() {
  const { data: tokens, setData, error: loadError, busy: tokensBusy, reload } =
    useAsyncLoad(api.tokens);
  const alive = useAlive();
  const submitting = useRef(false);
  const revoking = useRef(false);
  const [name, setName] = useState('');
  const [expires, setExpires] = useState('');
  const [grant, setGrant] = useState({ run: false, approve: false, admin: false });
  const [formBusy, setFormBusy] = useState(false);
  const [formError, setFormError] = useState<ErrorState | null>(null);
  const [createdToken, setCreatedToken] = useState<CreatedToken | null>(null);
  const [success, setSuccess] = useState<string | null>(null);
  const [revokeTarget, setRevokeTarget] = useState<ApiToken | null>(null);
  const [revokeBusy, setRevokeBusy] = useState(false);
  const [revokeError, setRevokeError] = useState<ErrorState | null>(null);

  const scopes = [
    'read',
    ...(grant.run || grant.admin ? ['run'] : []),
    ...(grant.approve || grant.admin ? ['approve'] : []),
    ...(grant.admin ? ['admin'] : []),
  ];

  const createToken = async (event: React.FormEvent) => {
    event.preventDefault();
    if (submitting.current || formBusy) {
      return;
    }
    const trimmedName = name.trim();
    if (!trimmedName) {
      setFormError(messageError('Enter a token name.'));
      setSuccess(null);
      return;
    }
    const daysText = expires.trim();
    let expiresInDays: number | undefined;
    if (daysText) {
      const value = Number(daysText);
      if (!/^\d+$/.test(daysText) || value < 1 || value > 3650) {
        setFormError(messageError('Token expiry must be between 1 and 3650 days.'));
        setSuccess(null);
        return;
      }
      expiresInDays = value;
    }

    submitting.current = true;
    setFormBusy(true);
    setFormError(null);
    setSuccess(null);
    try {
      const created = await api.createToken({
        name: trimmedName,
        scopes,
        ...(expiresInDays !== undefined ? { expiresInDays } : {}),
      });
      if (!alive.current) {
        return;
      }
      setCreatedToken(created);
      setName('');
      setExpires('');
      setGrant({ run: false, approve: false, admin: false });
      setSuccess('API token created.');
      reload();
    } catch (cause) {
      if (alive.current) {
        setFormError(errorState(cause));
      }
    } finally {
      submitting.current = false;
      if (alive.current) {
        setFormBusy(false);
      }
    }
  };

  const revokeToken = async () => {
    const token = revokeTarget;
    if (!token || revoking.current || !alive.current) {
      return;
    }
    revoking.current = true;
    setRevokeBusy(true);
    setRevokeError(null);
    setSuccess(null);
    try {
      await api.revokeToken(token.tokenId);
      if (!alive.current) {
        return;
      }
      setRevokeTarget(null);
      setData((current) =>
        current
          ? current.map((item) =>
              item.tokenId === token.tokenId && !item.revokedAt
                ? { ...item, revokedAt: new Date().toISOString() }
                : item,
            )
          : current,
      );
      setSuccess(`Token ${token.name} revoked.`);
      reload();
    } catch (cause) {
      if (alive.current) {
        setRevokeError(errorState(cause));
        setRevokeTarget(null);
      }
    } finally {
      revoking.current = false;
      if (alive.current) {
        setRevokeBusy(false);
      }
    }
  };

  return (
    <section className="card" aria-labelledby="api-tokens-heading">
      <h2 id="api-tokens-heading" tabIndex={-1}>
        API tokens
      </h2>
      <p className="muted small">
        Bearer tokens work for scripts and integrations. The full token is shown
        once when it is created. Only the prefix and metadata stay visible after
        that.
      </p>
      {formError !== null && (
        <ErrorNotice title="API token not created" error={formError} />
      )}
      {success !== null && (
        <p className="notice notice-success" role="status">
          {success}
        </p>
      )}
      {createdToken !== null && (
        <div className="one-time-token" role="status">
          <strong>Copy this token now. It is shown once.</strong>
          <p className="muted small">
            Dismissing this notice removes the full token from the page. It
            cannot be shown again.
          </p>
          <code className="secret-value">{createdToken.token}</code>
          <dl className="facts">
            <dt>Name</dt>
            <dd>{createdToken.name}</dd>
            <dt>Scopes</dt>
            <dd>{createdToken.scopes.join(', ')}</dd>
            <dt>Expires</dt>
            <dd>{when(createdToken.expiresAt)}</dd>
          </dl>
          <div className="actions">
            <BusyButton onClick={() => setCreatedToken(null)}>
              Dismiss token
            </BusyButton>
          </div>
        </div>
      )}
      <form noValidate onSubmit={(event) => void createToken(event)}>
        <label className="field">
          <span>Token name</span>
          <input
            type="text"
            autoComplete="off"
            value={name}
            onChange={(event) => setName(event.target.value)}
          />
        </label>
        <fieldset className="scopes">
          <legend>Token access</legend>
          <label>
            <input type="checkbox" checked disabled readOnly />
            Read access (always included)
          </label>
          <label>
            <input
              type="checkbox"
              checked={grant.run || grant.admin}
              disabled={grant.admin}
              onChange={(event) =>
                setGrant({ ...grant, run: event.target.checked })
              }
            />
            Start and cancel runs
          </label>
          <label>
            <input
              type="checkbox"
              checked={grant.approve || grant.admin}
              disabled={grant.admin}
              onChange={(event) =>
                setGrant({ ...grant, approve: event.target.checked })
              }
            />
            Approve runs and revisions
          </label>
          <label>
            <input
              type="checkbox"
              checked={grant.admin}
              onChange={(event) =>
                setGrant({
                  run: event.target.checked || grant.run,
                  approve: event.target.checked || grant.approve,
                  admin: event.target.checked,
                })
              }
            />
            Admin access to the host
          </label>
        </fieldset>
        <label className="field">
          <span>Expires in days (optional, default 90)</span>
          <input
            type="number"
            min={1}
            max={3650}
            value={expires}
            onChange={(event) => setExpires(event.target.value)}
          />
        </label>
        <BusyButton
          type="submit"
          className="primary"
          busy={formBusy}
          busyLabel="Creating token…"
        >
          Create API token
        </BusyButton>
      </form>
      {tokensBusy && tokens === null && (
        <LoadingState label="Loading API tokens…" />
      )}
      {loadError !== null && <ErrorNotice error={loadError} />}
      {revokeError !== null && (
        <ErrorNotice title="API token not revoked" error={revokeError} />
      )}
      {tokens !== null &&
        (tokens.length === 0 ? (
          <EmptyState>No API tokens yet.</EmptyState>
        ) : (
          <ul className="list">
            {tokens.map((token) => (
              <li key={token.tokenId}>
                <span>
                  <strong>{token.name}</strong> · <code>{token.prefix}…</code> ·{' '}
                  {token.scopes.join(', ')} · created {when(token.createdAt)} ·{' '}
                  {token.expiresAt
                    ? `expires ${when(token.expiresAt)}`
                    : 'never expires'}{' '}
                  ·{' '}
                  {token.lastUsedAt
                    ? `last used ${when(token.lastUsedAt)}`
                    : 'not used'}
                  {token.revokedAt ? ` · revoked ${when(token.revokedAt)}` : ''}
                </span>
                {!token.revokedAt && (
                  <BusyButton
                    aria-label={`Revoke token ${token.name}`}
                    busy={revokeBusy && revokeTarget?.tokenId === token.tokenId}
                    busyLabel="Revoking…"
                    disabled={revokeBusy}
                    onClick={() => {
                      setRevokeError(null);
                      setRevokeTarget(token);
                    }}
                  >
                    Revoke
                  </BusyButton>
                )}
              </li>
            ))}
          </ul>
        ))}
      <ConfirmDialog
        open={revokeTarget !== null}
        title="Revoke API token"
        confirmLabel="Revoke token"
        busyLabel="Revoking…"
        danger
        busy={revokeBusy}
        onCancel={() => {
          if (!revokeBusy) {
            setRevokeTarget(null);
          }
        }}
        onConfirm={() => void revokeToken()}
      >
        {revokeTarget && (
          <p>
            Revoke token <strong>{revokeTarget.name}</strong> (
            <code>{revokeTarget.prefix}…</code>)? Requests that use it stop
            working.
          </p>
        )}
      </ConfirmDialog>
    </section>
  );
}
