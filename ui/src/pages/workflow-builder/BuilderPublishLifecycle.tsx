interface BuilderPublishLifecycleProps {
  canWrite: boolean;
}

export function BuilderPublishLifecycle({
  canWrite,
}: BuilderPublishLifecycleProps) {
  return (
    <section className="builder-card builder-lifecycle">
      <h3>Publish lifecycle</h3>
      <ol className="builder-order-outputs">
        <li>Save edits as a draft.</li>
        <li>Validate the draft and fix any errors.</li>
        <li>
          Publish a new version for this organization only. A published
          id@version is never overwritten; change the version to publish
          another iteration.
        </li>
      </ol>
      <p className="muted small">
        Use the Save draft, Validate and Publish version actions at the top
        of this draft.
        {canWrite
          ? ' Earlier published versions stay unchanged when you publish a new one.'
          : ' This session is read-only, so it can validate and export this draft but cannot save or publish changes.'}
      </p>
    </section>
  );
}
