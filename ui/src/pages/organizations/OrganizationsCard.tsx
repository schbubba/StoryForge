import type { Organization } from '../../api/client';
import { BusyButton, EmptyState } from '../../components/Feedback';

export function OrganizationsCard({
  organizations,
  selectedId,
  busy,
  onSwitch,
  onSelect,
}: {
  organizations: Organization[];
  selectedId: string | null;
  busy: string | null;
  onSwitch: (organization: Organization) => Promise<void>;
  onSelect: (organizationId: string | null) => void;
}) {
  return (
    <section className="card" aria-labelledby="organizations-heading">
      <h2 id="organizations-heading" tabIndex={-1}>
        Your organizations
      </h2>
      {organizations.length === 0 ? (
        <EmptyState>
          You do not have access to any organizations. Accept a pending invitation
          above, or create an organization below if your role allows.
        </EmptyState>
      ) : (
        <ul className="list">
          {organizations.map((organization) => (
            <li key={organization.organizationId} className="list-item">
              <div>
                <strong>{organization.name}</strong>
                <p className="muted">
                  {organization.status}
                  {organization.description
                    ? ` — ${organization.description}`
                    : ''}
                </p>
                <p className="muted">
                  Roles:{' '}
                  {organization.roles.length > 0
                    ? organization.roles.join(', ')
                    : 'none'}
                </p>
              </div>
              <div className="actions">
                {organization.isActive && (
                  <span className="badge">Active</span>
                )}
                {organization.status === 'active' &&
                  !organization.isActive && (
                    <BusyButton
                      busy={
                        busy === `switch:${organization.organizationId}`
                      }
                      busyLabel="Switching…"
                      onClick={() => void onSwitch(organization)}
                    >
                      Make active
                    </BusyButton>
                  )}
                <button
                  type="button"
                  className={
                    organization.organizationId === selectedId
                      ? 'primary'
                      : undefined
                  }
                  onClick={() => onSelect(organization.organizationId)}
                >
                  {organization.organizationId === selectedId
                    ? 'Selected'
                    : 'Manage'}
                </button>
              </div>
            </li>
          ))}
        </ul>
      )}
    </section>
  );
}
