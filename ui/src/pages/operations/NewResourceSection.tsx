import type { Calendar, ResourceType } from '../../api/operationsApi';
import { ErrorNotice } from '../../components/Feedback';
import type { ResourceFormState } from './resourcesForms';

export function NewResourceSection({
  resourceTypes,
  calendars,
  canManage,
  form,
}: {
  resourceTypes: ResourceType[];
  calendars: Calendar[];
  canManage: boolean;
  form: ResourceFormState;
}) {
  const {
    setResourceTypeId,
    resourceTypeValue,
    newResourceName,
    setNewResourceName,
    resourceDescription,
    setResourceDescription,
    resourceTimeZone,
    setResourceTimeZone,
    resourceCalendarId,
    setResourceCalendarId,
    resourceCapacity,
    setResourceCapacity,
    resourceLocation,
    setResourceLocation,
    resourceWeeklyWindows,
    setResourceWeeklyWindows,
    resourceExceptions,
    setResourceExceptions,
    resourceBusy,
    resourceError,
    resourceNotice,
    saveResource,
  } = form;

  return (
    <section className="card" aria-labelledby="new-resource-heading">
      <h2 id="new-resource-heading">New resource</h2>
      {canManage ? (
        <form className="operations-form" onSubmit={saveResource}>
          <label className="field">
            <span>Resource type</span>
            <select
              value={resourceTypeValue}
              onChange={(event) => setResourceTypeId(event.target.value)}
              required
            >
              <option value="">Select a resource type</option>
              {resourceTypes.map((type) => (
                <option key={type.resourceTypeId} value={type.resourceTypeId}>
                  {type.name} ({type.key})
                </option>
              ))}
            </select>
          </label>
          <label className="field">
            <span>Resource name</span>
            <input
              value={newResourceName}
              onChange={(event) => setNewResourceName(event.target.value)}
              required
            />
          </label>
          <label className="field">
            <span>Resource description</span>
            <input
              value={resourceDescription}
              onChange={(event) => setResourceDescription(event.target.value)}
            />
          </label>
          <label className="field">
            <span>Resource time zone</span>
            <input
              value={resourceTimeZone}
              onChange={(event) => setResourceTimeZone(event.target.value)}
              required
            />
          </label>
          <label className="field">
            <span>Resource calendar</span>
            <select
              value={resourceCalendarId}
              onChange={(event) => setResourceCalendarId(event.target.value)}
            >
              <option value="">No calendar</option>
              {calendars.map((calendar) => (
                <option
                  key={calendar.calendarId}
                  value={calendar.calendarId}
                >
                  {calendar.name} ({calendar.calendarId})
                </option>
              ))}
            </select>
          </label>
          <label className="field">
            <span>Resource capacity</span>
            <input
              type="number"
              min={0}
              value={resourceCapacity}
              onChange={(event) => setResourceCapacity(event.target.value)}
              placeholder="Inherit from type"
            />
          </label>
          <label className="field">
            <span>Resource location</span>
            <input
              value={resourceLocation}
              onChange={(event) => setResourceLocation(event.target.value)}
            />
          </label>
          <label className="field">
            <span>Weekly windows (JSON)</span>
            <textarea
              rows={4}
              value={resourceWeeklyWindows}
              onChange={(event) => setResourceWeeklyWindows(event.target.value)}
            />
          </label>
          <label className="field">
            <span>Exceptions (JSON)</span>
            <textarea
              rows={4}
              value={resourceExceptions}
              onChange={(event) => setResourceExceptions(event.target.value)}
            />
          </label>
          {resourceError && (
            <ErrorNotice
              message={resourceError}
              title="Could not create resource"
            />
          )}
          {resourceNotice && <p role="status">{resourceNotice}</p>}
          <div className="actions">
            <button
              className="primary"
              type="submit"
              disabled={resourceBusy || !resourceTypeValue}
            >
              {resourceBusy ? 'Saving…' : 'Create resource'}
            </button>
          </div>
        </form>
      ) : (
        <p className="muted">
          Creating resources needs the operations.resources.manage permission.
        </p>
      )}
    </section>
  );
}
