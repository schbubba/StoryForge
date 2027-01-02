# Hosted tenant scope and secret manager adapter

Status: Phase 3 implementation for #1483 (`P3DP-13`) and #1488 (`P3DP-18`),
2027-01-02. Hosted traffic, billing and pooled routes remain disabled. Self-hosted
SQLite and the existing self-hosted vault are unchanged.

## Explicit hosted scope (#1483)

`CronusFlow.HostedData.Scope.HostedScope` is a server-owned scope. It is either:

- **Tenant scope**: one verified organization id plus the server source, actor,
  job, request and support-grant references when present. It is created from a
  verified `TenantContext` or a server-owned background/restore record.
- **Trusted scope**: an allowlisted server purpose (`restore`,
  `organization-purge`, `workforce-purge`, `recovery`, `background-worker`,
  `platform-control-plane`, `export`, `deletion`) and allowlisted source.

`HostedScopeGuard.RequireOrganization` rejects missing scope, a client-supplied
organization id and a scope bound to a different organization. A wrong
organization fails closed as not found or denied. `HostedScopeGuard.RequireTrusted`
requires a server-owned trusted scope and matching purpose. Existing module
`DataScope` values map through `HostedScope.FromDataScope` only with the
host-owned `TrustedDataScopeSource`; a mismatch fails with `data_scope_rejected`.

`HostedRepositoryScopeGuard` is the code/test guard for new hosted repositories
and writers. A hosted repository or writer must declare
`[HostedScopeRequired(kind)]`, implement `IHostedScopedRepository`, or expose
explicit organization/scope parameters. The guard test scans the hosted
data-plane and raw-store SQL Server assemblies and fails on a new unscoped
repository or writer. Raw-store hosted writes keep `IRawStoreScopedWriter` and
`RawStoreTenantScope.RequireVerified`, which also reject client-supplied scope.

### Per-module scope requirements

| Module | Scope requirement | Hosted gate |
|---|---|---|
| Platform | Trusted platform-control-plane scope; no tenant RLS | `CRONUSFLOW_HOSTED_MODULE_PLATFORM_ENABLED` |
| Workforce | Explicit tenant organization scope; SQL Server RLS | `CRONUSFLOW_HOSTED_MODULE_WORKFORCE_ENABLED` |
| Operations | Explicit tenant organization scope; SQL Server RLS | `CRONUSFLOW_HOSTED_MODULE_OPERATIONS_ENABLED` |
| Calendar | Explicit tenant organization scope; SQL Server RLS | `CRONUSFLOW_HOSTED_MODULE_CALENDAR_ENABLED` |
| Email | Explicit tenant organization scope; SQL Server RLS | `CRONUSFLOW_HOSTED_MODULE_EMAIL_ENABLED` |
| Databases | Explicit tenant organization scope; SQL Server RLS | `CRONUSFLOW_HOSTED_MODULE_DATABASES_ENABLED` |
| Reporting | Explicit tenant organization scope; SQL Server RLS | `CRONUSFLOW_HOSTED_MODULE_REPORTING_ENABLED` |
| Webhooks | Explicit tenant organization scope; SQL Server RLS | `CRONUSFLOW_HOSTED_MODULE_WEBHOOKS_ENABLED` |
| Organization | Existing organization scope; hosted later Phase 3 path | `CRONUSFLOW_HOSTED_MODULE_ORGANIZATION_ENABLED` when added |
| Raw-store lifecycle | `RawStoreTenantScope` plus explicit `IRawStoreScopedWriter`; export, deletion, retention, backup and purge carry a server scope | raw-store hosted area gate |
| Shared hosted state | Explicit tenant or trusted tag per record and operation | `CRONUSFLOW_HOSTED_SHARED_STATE_ENABLED` |
| Hosted object storage | Explicit `ObjectStorageScope`; tenant-prefixed keys | `CRONUSFLOW_HOSTED_OBJECT_STORAGE_ENABLED` |
| Hosted secret manager | Explicit organization id; tenant namespace per reference | `CRONUSFLOW_HOSTED_SECRET_MANAGER_ENABLED` |
| Hosted job queue and workers | Each job carries explicit tenant or trusted tag | `CRONUSFLOW_HOSTED_JOB_QUEUE_ENABLED` |
| Usage snapshots | Explicit organization id; no billing enforcement | `CRONUSFLOW_HOSTED_USAGE_SNAPSHOTS_ENABLED` |
| Tenant export/restore | Explicit tenant scope; isolated restore staging | `CRONUSFLOW_HOSTED_TENANT_EXPORT_ENABLED` |

`HostedDataPlaneFlags.BuildEnablementMatrix()` returns the same default-off
matrix at runtime. Unknown areas and non-`true`/`1` values fail closed.

## Tenant-aware secret manager adapter (#1488)

`TenantAwareSecretManager` implements `IHostedSecretManager`. It stores hosted
credentials and provider secrets in SQL Server table `dbo.hosted_tenant_secrets`
under an explicit organization id and validated secret name or canonical
`vault://` reference. Known references (`email`, `databases`, `integrations`,
`calendar`, `webhooks/subscriptions`, `webhooks/inbound`, and
`vault://hosted/{org}/...`) must match the requested organization; a reference
from another tenant fails with `secret_tenant_mismatch` and is audited.

- Values are encrypted with AES-GCM using a host-owned key ring. The associated
  data binds organization, secret name and version. Metadata and audit rows never
  contain values. Rotation increments the version and re-encrypts with the
  current key; revocation clears the ciphertext and blocks resolution.
- Missing, revoked or tampered secrets fail closed with stable codes
  (`secret_not_found`, `secret_revoked`, `secret_integrity_failed`).
- `dbo.HostedSecretIsolationPolicy` applies the shared
  `dbo.fn_cronusflow_tenant_predicate` RLS filter and insert/update block
  predicates to both the secret and audit tables. The non-owner
  `storyforge_tenant_app` role receives only DML grants. Schema creation runs
  under the owner/migration role.
- Mutations and resolution write audit events (`secret.put`, `secret.rotate`,
  `secret.revoke`, `secret.resolve`, `secret.list`) to
  `dbo.hosted_tenant_secret_audit`; denied and missing-secret attempts are
  recorded too.
- `HostedSecretExclusion` marks secret references and hosted secret records as
  excluded from exports, filters sensitive fields, and redacts sensitive JSON
  before logging or snapshots. Secret values are never written to logs, exports,
  snapshots or object storage.

The existing self-hosted vault implementations, local encryption and credential
behavior are not changed. No shared global vault path is used in hosted mode.

### Host vault adapters

`CronusFlow.App/Web/HostedDataPlane/HostedSecretVaultAdapters.cs` adapts the
host vault interfaces to `TenantAwareSecretManager` when one is supplied:

- `HostedDatabaseSecretVault`, `HostedEmailSecretVault`,
  `HostedWebhookSecretVault` and `HostedCalendarSecretVault` implement the
  existing database, email, webhook and calendar vault contracts with the same
  status DTO fields and no plaintext in status. They use the existing canonical
  `vault://databases`, `vault://email`, `vault://webhooks/subscriptions`,
  `vault://webhooks/inbound` and `vault://calendar` references as tenant secret
  names, or `vault://hosted/{org}/...` for calendar IDs that need safe
  normalization.
- `HostedIntegrationSecretResolver` implements the existing Operations
  integration secret resolver contract and reuses the canonical
  `vault://integrations/{org}/{connectionId}` reference. A missing, revoked or
  mismatched reference returns no value so dispatch fails closed.
- `HostedProviderCredentialAdapter` stores, resolves, rotates and revokes
  per-tenant provider credentials under
  `vault://hosted/{org}/providers/{providerId}/credential` with no global
  API-key namespace. Setting a credential after revocation reactivates it with
  a new version and audited `secret.reactivate` action.
- Every operation requires a verified `TenantContext`; a missing context or a
  request organization that differs from the verified context fails closed.
  Secret values are UTF-8 encoded, resolved into a disposable buffer, and never
  appear in status, audit, warnings or exception messages. Missing and revoked
  credentials return no value or fail closed; rotation increments the secret
  version.
- `HostedSecretVaults.TryCreate(TenantAwareSecretManager? manager)` returns null
  when no hosted manager is configured. The host then keeps the existing
  self-hosted vault instances unchanged.

Wiring: `WebCommand` constructs the hosted vault bundle only from
`hostedDataPlane.SecretManager` and uses its `Database`, `Email`, `Webhook`,
`Calendar` and `IntegrationResolver` properties in place of the runtime vaults
only when the bundle is non-null. When the hosted secret flag is off or no
manager exists, it keeps `RuntimeDatabaseSecretVault`,
`RuntimeEmailSecretVault`, `RuntimeWebhookSecretVault`,
`RuntimeCalendarSecretVault` and `RuntimeIntegrationSecretResolver` unchanged.
`WebCommand` passes `HostedSecretVaults.ProviderCredentials` into
`ProviderSettingsService` when hosted mode is active. Hosted provider
credential updates and provider status reads use tenant-namespaced secrets
(`vault://hosted/{org}/providers/{providerId}/credential`), never the runtime
global credential route, and map hosted scope/secret failures to provider
settings errors. Self-hosted mode keeps the runtime route unchanged.

## Host request tenant context

`HostedTenantContextMiddleware` runs in `WebCommand` after hosted identity and
the hosted data-plane host are created, before the network gate, rate limiter
and idempotency middleware. When a hosted customer session cookie is present,
it validates the session, resolves the account membership and active
organization through `TenantResolutionService`, and starts one explicit
`TenantContextScope` for the request. Account and organization selection uses
the optional `X-CronusFlow-Account-Id` and `X-CronusFlow-Organization-Id`
headers; selectors only choose a membership and are verified against stored
membership and active organization links. When neither header is present, the
session's first active membership and organization are selected.

Object requests derive the tenant from the signed object URL after signature
and expiry verification, then check that the hosted session belongs to that
tenant. Unsafe methods require the hosted CSRF token. Missing sessions on
hosted export/object paths return 401; invalid sessions and cross-tenant
selectors fail closed before the route runs. After verification, the middleware
exposes a human `AuthIdentity` bound to the resolved organization and marks the
request as verified. The network gate accepts that verified identity without a
second login, still applies the general API rate limiter, and `RbacAccess` still
enforces the normal route permissions. Internal hosted export routes use the
active verified organization with `project.export`; unsafe routes are
human-only. The middleware is wired before rate limiting, idempotency, upload,
secret, export and object handlers, so all of them see the same verified scope.

HTTP-level tests in `HostedTenantContextMiddlewareTests` use a real hosted
session, membership and signed object URL to verify scope for upload,
idempotency, rate-limit, secret, export and object routes, including missing
CSRF, cross-account, cross-organization and invalid-session failures; the
secret probe also calls `HostedSecretTenant.RequireOrganization` to prove the
hosted secret adapter accepts the middleware scope. Real `WebCommand` HTTP
tests in `HostedRouteIntegrationTests` prove a hosted-session only client
reaches project creation with idempotency replay, upload, export create,
status, download-url, cancel and restore, signed object download and the
database secret route through the actual network gate and RBAC, and receives
429 from the general host rate limit after its bucket is exhausted.

`HostedRouteSqlAcceptanceTests` adds the live SQL Server success path through
the real host routes. A hosted administrator creates a database connection and
sets, reads, rotates and revokes its secret through the database secret routes.
The test verifies encrypted rows and succeeded `secret.put`, `secret.rotate`
and `secret.revoke` audit rows in `dbo.hosted_tenant_secrets` and
`dbo.hosted_tenant_secret_audit`, and checks that secret values never appear in
responses. The same class also proves shared SQL idempotency and rate limiting
on real routes across host restarts.
