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

- `WebCommandOptions.GoogleCalendar.Enabled` is `false` by default; `TwoWayEnabled` is independently `false` by default. Non-secret settings bind from `StoryForge:GoogleCalendar` (`STORYFORGE__GOOGLECALENDAR__*`) and can be overridden by `StoryForge.App web` flags `--google-calendar`, `--google-calendar-two-way`, `--google-calendar-client-id` and `--google-calendar-redirect-uri`. The OAuth client secret comes only from `STORYFORGE_GOOGLE_CALENDAR_CLIENT_SECRET`; a `ClientSecret` configuration key is rejected. Enabled settings validate prerequisites and HTTPS endpoints (loopback HTTP only for the redirect URI) and fail host startup when invalid. Two-way sync requires enablement.
- Host composition wires `RuntimeCalendarSecretVault` to the existing managed encrypted vault (`data/secrets/`, anchored to `data/inference.db`) through admin-only runtime routes `PUT /v1/admin/calendar/connections/{organization_id}/{connection_id}/secret` and `POST .../secret/resolve`. The host stores only the opaque `vault://calendar/{org}/{conn}` reference; secret values are written or resolved only for provider dispatch and are never persisted in `calendar.db`, API responses, logs or audit metadata. The process-memory `InMemoryCalendarSecretVault` default was removed; without a managed adapter the runtime uses a fail-closed unavailable vault and `CalendarGoogleOptions.IsConfigured` stays false. Tests supply `FakeCalendarSecretVault` or an in-process fake runtime vault handler. The runtime vault uses a fixed-length opaque digest entry id because calendar segments can exceed the vault id length limit.
- The real Google REST provider is implemented but was exercised only through the deterministic fake provider. Update and delete send `If-Match` ETags; read/list 5xx responses are transient, not unknown write outcomes; external events with recurrence or attendees are skipped on inbound sync. The runtime OpenAPI document and generated C# client include the new calendar secret routes.
- The managed vault adapter requires the runtime admin credential and the runtime managed vault. A missing runtime, unavailable vault or corrupt vault fails closed; no environment fallback exists for calendar secrets. Live Google OAuth, secondary-calendar sync and live vault restart on a real runtime remain unverified.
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

- `dotnet test dotnet/tests/StoryForge.Tests/StoryForge.Tests.csproj --no-restore --filter "FullyQualifiedName~CalendarInteropTests|FullyQualifiedName~Runtime_calendar_secret"`: 9 passed. Covers the existing feed/OAuth/one-way/two-way paths plus host composition with `RuntimeCalendarSecretVault` (no `Vault` override), runtime store/resolve/remove across a host restart, and fail-closed adapter validation/error mapping.
- `dotnet test dotnet/tests/StoryForge.Tests/StoryForge.Tests.csproj --no-restore --filter "FullyQualifiedName~Calendar"`: 136 passed.
- `dotnet test dotnet/tests/InferencePlatform.Client.ContractTests/InferencePlatform.Client.ContractTests.csproj --no-restore`: passed after updating the generated-client path coverage test for the calendar secret routes.
- Python focused checks: new tests in `tests/unit/test_connection_credentials.py` cover managed-vault round-trip/restart, no plaintext in `vault.json`, unavailable/missing/corrupt fail-closed behavior, admin-only calendar secret routes, removal status and no secret in logs. Local pytest was not available; the same service and route checks were run with a temporary Python script and passed. CI runs the Python suite.
- UI: unchanged from the C7-C10 batch; `npm run build`, `npm run typecheck:e2e`, `CalendarSharingPanel` Vitest and existing `CalendarPage` tests passed there.
- Host configuration: `CalendarConfigurationTests` covers defaults, section binding, secret-key rejection, CLI overrides, invalid booleans, two-way prerequisite, missing or invalid enabled prerequisites, HTTPS endpoints, host fail-closed behavior and CLI flag/secret refusal. Run with the focused StoryForge.Tests filter in the batch verification.

## Live and manual evidence status

| Item | Status |
| --- | --- |
| Manual calendar subscriber import (Outlook/Apple/Google) with a real feed URL | Not run. No subscriber client was used; only HTTP responses from the local test host were checked. |
| Real Google OAuth consent and callback in an approved environment | Not run. No Google Cloud project, redirect URI registration or live credentials were used. |
| Live Google secondary calendar creation and outbound event sync | Not run. Verified with the deterministic fake provider only. |
| Live two-way inbound sync and live conflict resolution | Not run. Feature remains gated off pending C9 live verification and explicit two-way approval. |
| UI visual review in a browser | Not run. UI was checked by typecheck, production build and component tests only. |
