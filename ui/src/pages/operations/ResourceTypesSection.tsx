import type { Calendar, ResourceType } from '../../api/operationsApi';
import { EmptyState, ErrorNotice } from '../../components/Feedback';
import type { ResourceTypeFormState } from './resourcesForms';

export function ResourceTypesSection({
  resourceTypes,
  calendars,
  canManage,
  form,
}: {
  resourceTypes: ResourceType[];
  calendars: Calendar[];
  canManage: boolean;
  form: ResourceTypeFormState;
}) {
  const {
    typeKey,
    setTypeKey,
    typeName,
    setTypeName,
    typeShape,
    setTypeShape,
    typeMaxCapacity,
    setTypeMaxCapacity,
    typeDefaultCapacity,
    setTypeDefaultCapacity,
    typeSameOp,
    setTypeSameOp,
    typeBusy,
    typeError,
    typeNotice,
    saveResourceType,
  } = form;

  return (
    <section className="card" aria-labelledby="types-heading">
      <h2 id="types-heading">Resource types</h2>
      <p className="muted small">
        Calendars: {calendars.length ? calendars.map((calendar) => `${calendar.name} (${calendar.calendarId})`).join(', ') : 'none'}
      </p>
      {resourceTypes.length === 0 ? (
        <EmptyState>No resource types yet.</EmptyState>
      ) : (
        <ul className="operations-list">
          {resourceTypes.map((type) => (
            <li key={type.resourceTypeId}>
              <strong>{type.name}</strong> ({type.key}) ·{' '}
              {type.capacityShape} · max {type.maxCapacity} · default{' '}
              {type.defaultCapacity} · same-operation overlap{' '}
              {type.allowSameOperationOverlap ? 'yes' : 'no'}
            </li>
          ))}
        </ul>
      )}
      {canManage ? (
        <form className="operations-form" onSubmit={saveResourceType}>
          <h3>New resource type</h3>
          <label className="field">
            <span>Type key</span>
            <input
              value={typeKey}
              onChange={(event) => setTypeKey(event.target.value)}
              required
            />
          </label>
          <label className="field">
            <span>Type name</span>
            <input
              value={typeName}
              onChange={(event) => setTypeName(event.target.value)}
              required
            />
          </label>
          <label className="field">
            <span>Capacity shape</span>
            <select
              value={typeShape}
              onChange={(event) => setTypeShape(event.target.value)}
            >
              <option value="calendar_time">Calendar time</option>
              <option value="quantity">Quantity</option>
              <option value="external_slot">External slot</option>
            </select>
          </label>
          <label className="field">
            <span>Max capacity</span>
            <input
              type="number"
              min={1}
              value={typeMaxCapacity}
              onChange={(event) => setTypeMaxCapacity(event.target.value)}
              required
            />
          </label>
          <label className="field">
            <span>Default capacity</span>
            <input
              type="number"
              min={1}
              value={typeDefaultCapacity}
              onChange={(event) => setTypeDefaultCapacity(event.target.value)}
              required
            />
          </label>
          <label className="field">
            <span>
              <input
                type="checkbox"
                checked={typeSameOp}
                onChange={(event) => setTypeSameOp(event.target.checked)}
              />{' '}
              Allow same-operation overlap
            </span>
          </label>
          {typeError && (
            <ErrorNotice
              message={typeError}
              title="Could not create resource type"
            />
          )}
          {typeNotice && <p role="status">{typeNotice}</p>}
          <div className="actions">
            <button className="primary" type="submit" disabled={typeBusy}>
              {typeBusy ? 'Saving…' : 'Create resource type'}
            </button>
          </div>
        </form>
      ) : (
        <p className="muted">
          Managing resource types needs the operations.resources.manage permission.
        </p>
      )}
    </section>
  );
}
