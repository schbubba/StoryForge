import { Link } from 'react-router-dom';
import type { ReservationSet, Resource } from '../../api/operationsApi';
import { EmptyState, ErrorNotice } from '../../components/Feedback';
import { formatDateTime } from './shared';
import type { ReservationWorkspace } from './useReservationWorkspace';

export function ReservationsSection({
  resources,
  reservations,
  canReserve,
  workspace,
  selectedReservationSetId = '',
}: {
  resources: Resource[];
  reservations: ReservationSet[];
  canReserve: boolean;
  workspace: ReservationWorkspace;
  selectedReservationSetId?: string;
}) {
  return (
    <section className="card" aria-labelledby="reservations-heading">
      <h2 id="reservations-heading">Reservations</h2>
      {workspace.holdNotice && <p role="status">{workspace.holdNotice}</p>}
      {workspace.actionError && (
        <ErrorNotice
          message={workspace.actionError}
          title="Reservation command failed"
        />
      )}
      {reservations.length === 0 ? (
        <EmptyState>No reservations in this range.</EmptyState>
      ) : (
        <ul className="operations-list">
          {reservations.map((set) => {
            const operationId = set.operationId ?? set.items[0]?.operationId;
            const workItemId = set.workItemId ?? set.items[0]?.workItemId;
            const busyAction = workspace.actionBusyId === set.reservationSetId;
            return (
              <li
                key={set.reservationSetId}
                id={`reservation-set-${set.reservationSetId}`}
                tabIndex={
                  selectedReservationSetId === set.reservationSetId
                    ? -1
                    : undefined
                }
                aria-current={
                  selectedReservationSetId === set.reservationSetId
                    ? 'true'
                    : undefined
                }
              >
                <strong>{set.reservationSetId}</strong> · {set.status} · v
                {set.version}
                {set.holdExpiresAt && (
                  <> · hold expires {formatDateTime(set.holdExpiresAt)}</>
                )}
                <div>
                  {set.items.map((item) => (
                    <span key={item.reservationId}>
                      {workspace.resourceLabel(item.resourceId)} ×{' '}
                      {item.quantity} ({formatDateTime(item.startAt)} –{' '}
                      {formatDateTime(item.endAt)}){' '}
                    </span>
                  ))}
                </div>
                {(operationId || workItemId) && (
                  <div className="operations-timeline-links small">
                    {operationId && (
                      <Link
                        to={`/operations/${encodeURIComponent(operationId)}`}
                      >
                        Operation {operationId}
                      </Link>
                    )}
                    {operationId && workItemId && ', '}
                    {workItemId && (
                      <Link
                        to={`/operations/work-items/${encodeURIComponent(workItemId)}`}
                      >
                        Work item {workItemId}
                      </Link>
                    )}
                  </div>
                )}
                {canReserve && (
                  <div className="actions">
                    {set.status === 'held' && (
                      <button
                        type="button"
                        disabled={busyAction}
                        onClick={() =>
                          void workspace.runReservationAction(
                            set.reservationSetId,
                            'confirm',
                          )
                        }
                      >
                        Confirm
                      </button>
                    )}
                    {(set.status === 'held' || set.status === 'confirmed') && (
                      <>
                        <button
                          type="button"
                          disabled={busyAction}
                          onClick={() => workspace.startMove(set)}
                        >
                          Move
                        </button>
                        <button
                          type="button"
                          disabled={busyAction}
                          onClick={() =>
                            void workspace.runReservationAction(
                              set.reservationSetId,
                              'cancel',
                            )
                          }
                        >
                          Cancel
                        </button>
                      </>
                    )}
                    {set.status === 'confirmed' && (
                      <>
                        <button
                          type="button"
                          disabled={busyAction}
                          onClick={() =>
                            void workspace.runReservationAction(
                              set.reservationSetId,
                              'fulfill',
                            )
                          }
                        >
                          Fulfill
                        </button>
                        <button
                          type="button"
                          disabled={busyAction}
                          onClick={() =>
                            void workspace.runReservationAction(
                              set.reservationSetId,
                              'no-show',
                            )
                          }
                        >
                          Mark no-show
                        </button>
                      </>
                    )}
                  </div>
                )}
                {canReserve &&
                  workspace.moveSetId === set.reservationSetId && (
                    <form
                      className="operations-form"
                      onSubmit={workspace.saveMove}
                    >
                      <label className="field">
                        <span>New start (ISO)</span>
                        <input
                          value={workspace.moveStart}
                          onChange={(event) =>
                            workspace.setMoveStart(event.target.value)
                          }
                          required
                        />
                      </label>
                      <label className="field">
                        <span>New end (ISO)</span>
                        <input
                          value={workspace.moveEnd}
                          onChange={(event) =>
                            workspace.setMoveEnd(event.target.value)
                          }
                          required
                        />
                      </label>
                      <label className="field">
                        <span>New hold minutes</span>
                        <input
                          type="number"
                          min={1}
                          value={workspace.moveHoldMinutes}
                          onChange={(event) =>
                            workspace.setMoveHoldMinutes(event.target.value)
                          }
                        />
                      </label>
                      <div className="actions">
                        <button
                          className="primary"
                          type="submit"
                          disabled={busyAction}
                        >
                          Save move
                        </button>
                        <button
                          type="button"
                          onClick={() => workspace.setMoveSetId(null)}
                        >
                          Cancel move
                        </button>
                      </div>
                    </form>
                  )}
              </li>
            );
          })}
        </ul>
      )}
      {canReserve ? (
        <form className="operations-form" onSubmit={workspace.holdReservation}>
          <h3>Hold a reservation</h3>
          <label className="field">
            <span>Hold resource</span>
            <select
              value={workspace.holdResourceValue}
              onChange={(event) =>
                workspace.setHoldResourceId(event.target.value)
              }
              required
            >
              {resources.map((resource) => (
                <option key={resource.resourceId} value={resource.resourceId}>
                  {resource.name} ({resource.resourceId})
                </option>
              ))}
            </select>
          </label>
          <label className="field">
            <span>Start (ISO)</span>
            <input
              value={workspace.holdStart}
              onChange={(event) => workspace.setHoldStart(event.target.value)}
              required
            />
          </label>
          <label className="field">
            <span>End (ISO)</span>
            <input
              value={workspace.holdEnd}
              onChange={(event) => workspace.setHoldEnd(event.target.value)}
              required
            />
          </label>
          <label className="field">
            <span>Quantity</span>
            <input
              type="number"
              min={1}
              value={workspace.holdQuantity}
              onChange={(event) =>
                workspace.setHoldQuantity(event.target.value)
              }
            />
          </label>
          <label className="field">
            <span>Hold minutes</span>
            <input
              type="number"
              min={1}
              value={workspace.holdMinutes}
              onChange={(event) =>
                workspace.setHoldMinutes(event.target.value)
              }
            />
          </label>
          <label className="field">
            <span>Operation id (optional)</span>
            <input
              value={workspace.holdOperationId}
              onChange={(event) =>
                workspace.setHoldOperationId(event.target.value)
              }
            />
          </label>
          <label className="field">
            <span>Work item id (optional)</span>
            <input
              value={workspace.holdWorkItemId}
              onChange={(event) =>
                workspace.setHoldWorkItemId(event.target.value)
              }
            />
          </label>
          <label className="field">
            <span>Commitment id (optional)</span>
            <input
              value={workspace.holdCommitmentId}
              onChange={(event) =>
                workspace.setHoldCommitmentId(event.target.value)
              }
            />
          </label>
          {workspace.holdError && (
            <ErrorNotice
              message={workspace.holdError}
              title="Could not hold reservation"
            />
          )}
          <div className="actions">
            <button
              className="primary"
              type="submit"
              disabled={workspace.holdBusy}
            >
              {workspace.holdBusy ? 'Holding…' : 'Hold reservation'}
            </button>
          </div>
        </form>
      ) : (
        <p className="muted">
          Holding or changing reservations needs the operations.reservations.write permission.
        </p>
      )}
    </section>
  );
}
