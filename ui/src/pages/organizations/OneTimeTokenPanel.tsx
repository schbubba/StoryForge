import { BusyButton } from '../../components/Feedback';
import { when } from '../../lib/format';

export type OneTimeTokenDetails = {
  entityLabel: string;
  entityValue: string;
  token: string;
  prefix: string;
  scopes: string[];
  expiresAt: string | null;
  hint: string;
};

export function OneTimeTokenPanel({
  details,
  onDismiss,
}: {
  details: OneTimeTokenDetails;
  onDismiss: () => void;
}) {
  return (
    <div className="one-time-token" role="status">
      <strong>Copy this token now. It is shown once.</strong>
      <p className="muted small">{details.hint}</p>
      <code className="secret-value">{details.token}</code>
      <dl className="facts">
        <dt>{details.entityLabel}</dt>
        <dd>{details.entityValue}</dd>
        <dt>Prefix</dt>
        <dd>
          <code>{details.prefix}</code>
        </dd>
        <dt>Scopes</dt>
        <dd>{details.scopes.join(', ')}</dd>
        <dt>Expires</dt>
        <dd>{details.expiresAt ? when(details.expiresAt) : 'Never'}</dd>
      </dl>
      <div className="actions">
        <BusyButton onClick={onDismiss}>Dismiss token</BusyButton>
      </div>
    </div>
  );
}
