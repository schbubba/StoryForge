# Hosted object storage and per-tenant export/restore

Status: implemented foundation for the Phase 3 hosted data plane on 2027-01-02
(#1484 `P3DP-14` and #1490 `P3DP-20`). Both features are disabled by default.
This work does not enable hosted traffic, billing or pooled routes, does not
change self-hosted local filesystem storage or SQLite `.sfexport` behavior, and
does not claim managed cloud object storage or managed RDS proof.

## Hosted object storage

`HostedObjectStorageAdapter` in `CronusFlow.HostedData.Storage` implements the
Phase 1 `IObjectStorage` contract plus the hosted `IHostedObjectStorage`
boundary:

- **Tenant-prefixed keys.** Every object key is built with
  `tenants/{accountId}/{organizationId}/{relativeKey}`. Scope ids and relative
  keys use the Phase 1 `ObjectStorageContract` / `PlatformRules` validation, so
  traversal segments (`..`, absolute paths, backslashes and duplicate slashes)
  fail closed before any file is touched.
- **No raw paths.** Host artifacts, documents, reports, uploads and exports are
  addressed by opaque object keys. Metadata and errors never include the
  host-owned storage root. Signed download URLs use the configured public base
  URL only.
- **Signed URLs.** `CreateDownloadUrlAsync` issues an HMAC-SHA256-signed,
  tenant-bound URL for a bounded lifetime (maximum one hour, capped by object
  expiry). `ReadSignedUrlAsync` verifies the signature with a fixed-time
  comparison, rejects tampering, expiry and future issue times, and re-checks
  the tenant scope and object expiry. The tenant-bound overload (and
  `IHostedTenantBoundSignedUrls`) also requires the caller's server-verified
  `ObjectStorageScope`; presenting another tenant's URL fails closed with
  `signed_url_tenant_mismatch`. Host routes must use the caller-scope overload.
- **Streaming and integrity.** Put computes SHA-256, stores metadata in a
  sidecar and writes content atomically. Get verifies the content hash.
  `OpenReadAsync` streams with optional range start. List and usage read only
  tenant-prefixed objects.
- **Quota and limits.** Put enforces per-tenant byte quotas (with optional
  overrides), maximum object size and maximum object count. Quota checks and
  writes are serialized per tenant through an in-process gate plus an atomic
  lock file under the storage root so multiple adapter instances/hosts sharing
  the root cannot race past the quota. Delete removes content, metadata and all
  idempotency records that referenced the deleted object; delete-tenant removes
  the entire tenant prefix including idempotency state.
- **Secret refusal.** Relative key segments, metadata names and metadata values
  that look like secrets, credentials, passwords, tokens or API keys are
  refused. Object storage is not a secret store.
- **Idempotency.** Put accepts the Phase 1 idempotency key, replays an identical
  request and rejects key reuse for a different request fingerprint.

The adapter is off by default through
`CRONUSFLOW_HOSTED_OBJECT_STORAGE_ENABLED` and an explicit `Enabled` option.
Self-hosted local filesystem behavior never reads these settings.

`HostedObjectExportEndpoints` maps tenant-bound signed object download and
per-tenant export create/status/cancel/download-url/restore routes only when
the host data plane is enabled. Every handler derives scope from the verified
server `TenantContext` and rejects missing or cross-tenant context. `WebCommand`
maps these routes and wires the artifact/upload content backend, hosted vault
bundle and export providers behind the default-off flags.

## Per-tenant `.sfexport` v1

`HostedTenantExportService` in `CronusFlow.HostedData.Export` completes
per-tenant export and restore through provider adapters
(`IHostedTenantExportProvider`) for module stores and raw stores.

Concrete providers live in `CronusFlow.HostedData/Providers/`:

- `HostedSqlServerModuleExportProvider` exports and restores all
  organization-scoped rows for one module SQL Server store. It requires an
  explicit per-module table allowlist (`HostedModuleTableAllowlists`), so a
  shared database cannot include tables outside the named module. It excludes
  secret/credential/runtime-state tables, orders rows by primary key/foreign
  key dependency and validates every restored row's tenant before insert. It
  accepts a host-owned `Func<SqlConnection>` or a pooled
  `CronusFlowSqlServerOptions` configuration. `HostedModuleExportProviders`
  creates providers for Reporting, Webhooks, Organization and the other module
  stores. The Organization allowlist covers organization-owned tables only and
  keeps `organization_sync_outbox` excluded.
- `HostedRawStoreExportProvider` uses the raw-store tenant scope/session
  contract (`RawStoreScopedSession`) and lifecycle catalog export allowlist,
  restores rows parent-first (and compensates in child-first purge order), and
  carries referenced `project_artifacts`/`project_uploads` content through the
  hosted object-storage adapter.
- `HostedPlatformDataExportRunner` runs a durable Platform
  `DataExportJobRecord` through the hosted export service and records the
  resulting tenant object key, size, SHA-256, expiry and encryption-key
  reference through `DataExportJobService`, including Platform audit and
  `Ready`/`Failed` status transitions. Platform export jobs are the durable
  cross-host job record; the export service's in-process job map is only a
  short-lived operational cache for cancellation/cleanup, while restore
  receipts are stored durably under the tenant prefix in object storage.

### Export

1. Verify the caller's organization scope and enumerate registered providers,
   skipping excluded platform, control-plane, identity, secret, vault,
   commercial and runtime-state stores.
2. Sanitize every provider snapshot:
   - remove secret/credential/runtime-state record types;
   - remove JSON properties that look like secrets, tokens, credentials or
     encryption keys, values with `vault://` references, and records whose
     embedded account/organization id does not match the target tenant;
   - exclude object keys that look like secrets and validate every relative key.
3. Build an `.sfexport` v1 ZIP package with `manifest.json` (format name and
   version, export id, source provider and schema version, store list, counts,
   per-store record checksums, object checksums, tenant object keys and a
   content hash). Object content is listed with its tenant-prefixed object key.
4. Encrypt the ZIP package with AES-256-GCM using a key derived from the host
   export key and a random per-export salt.
5. Write the encrypted package to tenant-prefixed object storage with
   `RetentionClass.Export`, an expiry and idempotent metadata. Return a
   short-lived signed download URL. The encryption key reference is returned in
   job metadata but no secret value is stored in objects or metadata.
6. Record audit events for requested, completed, failed, cancelled and expired
   exports. `CancelAsync` deletes the export object and `CleanupExpiredAsync`
   deletes expired export objects.

### Restore

1. Read the export object only inside the requested tenant scope and decrypt it
   with the host export key. A tampered envelope, wrong key or malformed
   package fails closed.
2. Decrypt and extract only into an isolated temporary staging directory, then
   verify the manifest format/version/scope, counts, store and object checksums,
   and that every object key is bound to the target tenant prefix. Missing or
   tampered content fails verification.
3. Match manifest stores to registered providers and require matching schema
   versions. Excluded stores cannot be restored.
4. Refuse partial overwrite: every provider target must report empty, and no
   exported object key may already exist under the target tenant.
5. Stage every provider snapshot without changing canonical data. Providers
   hold all changes inside uncommitted transactions until commit. The service
   writes object content only after every provider stages successfully, then
   commits the staged providers. If an object write or any provider commit
   fails, it calls provider `RollbackAsync` compensation for committed stores,
   removes every object it wrote and rolls back remaining staged transactions,
   so a retry starts from an empty target instead of a half-restored target.
6. Write a durable restore receipt under the tenant prefix. Repeating the same
   restore returns an idempotent replay without re-importing; a different
   manifest for the same export id is a conflict. Audit requested, completed and
   failed events.

The service is off by default through
`CRONUSFLOW_HOSTED_TENANT_EXPORT_ENABLED` and requires an explicit host
encryption key. When tenant export is enabled without caller-supplied
providers, the runtime registers concrete Reporting, Webhooks, Organization and
other module allowlist providers plus the raw-store provider when raw-store SQL
settings are present. Existing self-hosted SQLite `.sfexport` v1 behavior stays
unchanged.

## Hosted artifact, report, document and export flows

`IArtifactContentBackend` in `CronusFlow.Conductor.Workflows.Runs` is the content
boundary for workflow artifacts, binary artifacts, report artifacts, artifact
revisions, organization documents and project exports. `WorkflowRunStore` takes
an optional backend; when it is null, the existing local filesystem behavior is
unchanged. When hosted object storage is enabled, `WebCommand` constructs
`HostedArtifactContentBackend` around `HostedObjectStorageAdapter`:

- Every write stores content under the tenant prefix at `artifacts/...`,
  `projects/{projectId}/artifacts/...`, `organizations/{org}/documents/...` or
  `exports/...` and records only an opaque `hosted-object:` reference, never a
  local path.
- Route reads resolve the verified `TenantContextScope` and refuse missing or
  wrong tenant context. Background writes use the active Platform
  account-to-organization link and never guess an account id.
- Artifact content, artifact revision content, report content, organization
  document content and project export downloads read through the same backend.
  Project export sidecars store only `projectId` and resolve through the tenant
  backend on download.
- Removing an unreferenced report artifact deletes its hosted object. Removing
  an organization deletes the whole tenant object prefix after its module and
  secret purges succeed.
- Relative keys are validated against traversal and secret-like paths; quota,
  maximum size and secret refusal are enforced by the object-storage adapter.
  Objects use the temporary retention class with no expiry, like uploads.

## Hosted upload file flows

Project upload content can use `IHostedUploadContentBackend` through
`ProjectUploadStore` and `UploadService` when hosted object storage is enabled.
The default constructor keeps the existing local-filesystem behavior unchanged.
When a hosted backend is provided:

- Upload validation, size limits, extension/content checks and content hashing
  are unchanged. Bytes are written with `HostedObjectStorageAdapter.PutAsync`
  under the tenant prefix at `uploads/{projectId}/{artifactId}{extension}`; no
  local upload content file or project upload directory is created.
- The upload metadata row stores only an opaque `hosted-object:` reference, not
  a filesystem path. `ProjectUploadStore.Add` rejects raw paths and malformed
  references, static path resolution refuses hosted references, and reads go
  through the adapter after resolving a verified `TenantContextScope` that
  matches the project organization.
- Downloads can use `UploadService.GetAsync` or a short-lived tenant-bound
  signed URL from `UploadService.GetSignedUrlAsync`. A signed URL issued for
  one account/organization is rejected when presented by another tenant and
  expires; the URL contains no local path.
- Missing or wrong tenant context fails closed before any object write.
- `WebCommand` passes the hosted backend to `ProjectUploadStore` and
  `UploadService` only when object storage is enabled; upload routes use the
  async hosted path and keep the existing local route when disabled.

## Guardrails

- No hosted traffic, billing or pooled route enablement.
- Hosted object content stays behind the adapter; no raw filesystem paths are
  exposed.
- No secrets or credentials are written to object storage, export packages or
  audit events.
- Restore only imports through isolated staging and refuses cross-tenant or
  partial overwrite.
- PostgreSQL option and managed cloud storage/RDS proof remain out of scope.
