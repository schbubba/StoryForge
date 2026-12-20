import { BusyButton } from '../../components/Feedback';

interface BuilderPublishLifecycleProps {
  pending: string | null;
  busy: boolean;
  disabled: boolean;
  saveDraft: () => Promise<void>;
  validateDraft: () => Promise<void>;
  publishDraft: () => Promise<void>;
}

export function BuilderPublishLifecycle({
  pending,
  busy,
  disabled,
  saveDraft,
  validateDraft,
  publishDraft,
}: BuilderPublishLifecycleProps) {
  return (
    <section className="builder-card builder-lifecycle">
      <h3>Publish lifecycle</h3>
      <p className="muted small">
        Save edits as a draft. Validate the draft, then publish a new
        version for this organization only. A published id@version
        is never overwritten; change the version to publish another
        iteration.
      </p>
      <div className="actions">
        <BusyButton
          busy={pending === 'Saving…'}
          busyLabel="Saving…"
          disabled={disabled}
          onClick={() => void saveDraft()}
        >
          Save draft
        </BusyButton>
        <BusyButton
          busy={pending === 'Validating…'}
          busyLabel="Validating…"
          disabled={busy}
          onClick={() => void validateDraft()}
        >
          Validate draft
        </BusyButton>
        <BusyButton
          className="primary"
          busy={pending === 'Publishing…'}
          busyLabel="Publishing…"
          disabled={disabled}
          onClick={() => void publishDraft()}
        >
          Publish new version
        </BusyButton>
      </div>
    </section>
  );
}
