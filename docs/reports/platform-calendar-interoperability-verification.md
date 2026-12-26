# Platform calendar interoperability verification (C7–C10)

Date: 2026-12-26
Issues: #1110 (C7 feeds), #1111 (C8 Google OAuth), #1112 (C9 outbound sync), #1113 (C10 two-way sync)
Design reference: `docs/design/platform-calendar.md`

## Scope delivered

- **C7 subscription feeds**: feed management and public `/calendar/feeds/{token}.ics` route. The selector and SHA-256 secret hash are stored; the raw secret appears only in the create/rotate response. Rolling window is the past 30 days plus the next 366 days, bounded by entry and byte caps. Stored-private events, meeting URLs, attendees, notes and non-selected fields are excluded. Cancelled events in the window render as `STATUS:CANCELLED` tombstones. The public route sends the same generic 404 for unknown, malformed, revoked and permission-lost tokens, supports ETag/Last-Modified/304, rate limits by address and token, and revokes a feed with an audit record when the publisher loses manage permission. Expanding the field selection rotates the token. Revocation keeps existing local calendar data.
- **C8 Google connection**: OAuth 2.0 authorization code with PKCE S256 and single-use state bound to session user, organization, owner type and approved return route. Requested and granted scope is limited to `calendar.app.created`. Calendar storage holds only a `vault://calendar/...` reference; no token, code, secret or vault reference appears in API responses or audit metadata. Connection list, disable, disconnect, secondary-calendar binding, consent text and owner/manager rules are implemented. No event sync happens in C8.
- **C9 outbound sync**: durable outbox with leases, idempotency keys, attempt limits and backoff; unknown-after-write reconciliation by iCalUID and stored mapping; pre-write provider lookup avoids duplicate inserts. Single and all-day events sync to the bound app-created secondary calendar. Recurring and attendee events are skipped visibly in sync status and manual sync results. Sync status, manual sync and conflict list/resolve routes exist. Disconnect and disable stop sync without deleting external copies.
- **C10 two-way sync**: gated by `CalendarGoogleOptions.TwoWayEnabled` (default `false`). When enabled, incremental sync tokens advance only after a page is applied, `410 fullSyncRequired` triggers a full resync, mappings absent from the full listing become tombstones, field-scoped conflicts offer `local` (Keep StoryForge) and `external` (Keep Google), loop suppression uses mapping version/hash, and provider field validation covers lengths, markup/control characters, IANA time zones, all-day/timed ranges and reminders. Auth/scope/vault loss marks the connection `needs_reauth`, disables the binding, audits and stops dispatch; repeated binding failures trip the in-process circuit breaker.
- **UI**: Calendar page "Sharing & sync" panel covers feed preview, field selection, create/rotate/revoke warnings with one-time URL display, Google consent start, connection list, binding, manual sync, sync counters/skipped count, pause/resume binding, disconnect warning and conflict resolution buttons.

## Configuration and known limits

- `WebCommandOptions.GoogleCalendar.Enabled` is `false` by default; `TwoWayEnabled` is independently `false` by default. The options are set by host composition/tests; there is no CLI flag or appsettings binder yet.
- The default secret vault adapter is `InMemoryCalendarSecretVault` (process memory). A production encrypted vault adapter is not wired into this host composition yet; `CalendarGoogleOptions.IsConfigured` fails closed unless an `ICalendarSecretVault` is supplied through the internal `CalendarGoogleOptions.Vault` setting. Tests use `FakeCalendarSecretVault`.
- The real Google REST provider is implemented but was exercised only through the deterministic fake provider. Update and delete send `If-Match` ETags; read/list 5xx responses are transient, not unknown write outcomes; external events with recurrence or attendees are skipped on inbound sync. No Python runtime route was added, so runtime OpenAPI/Kiota clients are unchanged.
- Account labels remain empty; tokens are not displayed or returned.

## Named owners

Recorded in this report as the repository owner for the three required review roles (no separate review was performed in this batch):

| Role | Owner |
| --- | --- |
| OAuth verification | `@schbubba` (repository owner) |
| Legal review | `@schbubba` (repository owner) |
| Public hosting | `@schbubba` (repository owner) |

The same roles are configuration fields (`OAuthVerificationOwner`, `LegalOwner`, `PublicHostingOwner`). The code records them as configuration but does not block enabling when they are empty.

## Automated evidence

Run from the worktree with local .NET 10 SDK and Node 25:

- `dotnet test dotnet/tests/StoryForge.Tests/StoryForge.Tests.csproj --no-restore --filter "FullyQualifiedName~CalendarInteropTests"`: 7 passed. Covers feed privacy/token hash/rotation/revocation/404 parity/304/tombstone/rate limit; OAuth PKCE/state replay/scope rejection/vault failure cleanup; one-way cancel/unknown/retry/recurring skip/disconnect; two-way loop suppression/conflicts/external delete/410 resync; auth-loss disable and disconnect vault-remove failure.
- Existing calendar suites: passed before this batch and re-run with the full calendar filter (see PR checks).
- UI: `npm run build` and `npm run typecheck:e2e` passed; `CalendarSharingPanel` Vitest test passed; existing `CalendarPage` tests passed.

## Live and manual evidence status

| Item | Status |
| --- | --- |
| Manual calendar subscriber import (Outlook/Apple/Google) with a real feed URL | Not run. No subscriber client was used; only HTTP responses from the local test host were checked. |
| Real Google OAuth consent and callback in an approved environment | Not run. No Google Cloud project, redirect URI registration or live credentials were used. |
| Live Google secondary calendar creation and outbound event sync | Not run. Verified with the deterministic fake provider only. |
| Live two-way inbound sync and live conflict resolution | Not run. Feature remains gated off pending C9 live verification and explicit two-way approval. |
| UI visual review in a browser | Not run. UI was checked by typecheck, production build and component tests only. |
