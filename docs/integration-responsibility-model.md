# Integration responsibility model

This document defines who owns what when a StoryForge integration is configured and used. It applies to every integration family: the hosted and local inference providers shipped today, and future REST, SOAP or other protocol-family services. The [provider acceptance requirements](provider-acceptance-requirements.md) define what a provider must satisfy to enter the catalog; this document defines the boundary around it.

## 1. Core principle

**The user owns and operates external software and services. StoryForge integrates with them.**

StoryForge configures the connection, verifies compatibility and availability, and uses the integration through a generic adapter. It does not install, operate or maintain an independently managed local provider.

## 2. Responsibility matrix

| Responsibility | User | StoryForge |
| --- | --- | --- |
| Install local provider software from its official source | Yes | No |
| Start, stop, restart, update and maintain the provider | Yes | No |
| Provide the host machine, hardware and resources the provider needs | Yes | No |
| Supply credentials and user-specific configuration | Yes | Stores and applies them, never ships them |
| Choose the endpoint that matches the installation | Yes | Offers the default and an editable value |
| Decide whether an integration is enabled | Yes | Exposes and enforces the enablement state |
| Ship declarative, non-secret integration definitions with safe defaults | No | Yes |
| Link to official installation or documentation sources | No | Yes |
| Resolve credentials through the credential boundary | No | Yes |
| Test connectivity through the declared protocol and health operation | No | Yes |
| Validate the answer enough to prove the service is reachable and compatible | No | Yes |
| Discover models or capabilities the protocol exposes | No | Yes |
| Submit operations through the matching generic adapter | No | Yes |

## 3. Five separate states

A catalog entry passes through five states. Each one is decided by a different party, and no state implies the next.

| State | Meaning | Decided by |
| --- | --- | --- |
| Definition available | A shipped or override definition describes the integration | The catalog |
| Installed | The external software exists on the machine | The user |
| Service available | The provider process runs and answers at an address | The user |
| Verified | The configured endpoint answered the declared health operation with HTTP 200 | StoryForge |
| Enabled | The integration takes part in provider selection and work | The user, through the admin API |

"Available" in the catalog means only that the integration can be configured. It does not mean the software is installed, the service is running, the endpoint is reachable, or the provider is enabled.

## 4. Operational rules

- A provider definition being present does not mean the provider is installed, running, reachable or enabled.
- StoryForge verifies the configured service. It does not try to detect or prove that the software was installed.
- A local provider may be installed but stopped, or running at a non-default address. The configured endpoint is authoritative.
- Health-check behaviour is declared by the integration definition: a method and a path relative to the configured base URL. There is no universal `/health` route. A provider may use a dedicated route, or a lightweight read-only operation such as its model list.
- A successful connection test is required before enablement. `PUT /v1/admin/config` refuses a new enable, a legacy settings group's `enabled` flag, or an endpoint move while the provider is enabled, until a pass describes the endpoint and health route the document would leave in place.
- A pass is tied to the tested endpoint, method and path. Changing the endpoint or the declared health route makes an older pass stop matching, and the next successful `PUT` clears it.
- A provider that is already enabled must be disabled before its endpoint moves. Re-enabling needs a pass for the new value.
- A pass has no expiry. `verified_at` records when the test ran and `GET /v1/admin/config` shows it, but nothing reads it to expire the pass. The running service keeps probing an enabled provider, and `/v1/health` and `/v1/providers` report its current state. A pass is a readiness gate, not a claim of permanent availability.
- A disabled integration causes no connection attempt, health check, model discovery or credential validation at startup. Registration skips it before any provider is built.
- Enabling a provider may cause model discovery at startup, because the model list warms the cache. That is work the user asked for by enabling it.
- Disabling an integration deletes nothing: the definition, the stored configuration and the credentials stay. Re-enabling still needs a pass that describes the current configuration.
- StoryForge does not install, launch, stop, restart, update or otherwise manage the lifecycle of an external local provider process, and does not manage its model files.

## 5. Credentials and endpoint configuration

- Credentials are user-supplied. A definition names the field and marks it secret; it never holds the value.
- A definition reads its key from the managed credential vault first, then from `INFERENCE_INTEGRATIONS_<ID>__API_KEY` or the environment variable of the legacy settings group the definition names. A managed key wins and a warning reports that the environment key is ignored; removing it falls back to the environment with a warning, and an unreadable vault fails closed. Environment keys are deprecated after managed migration: using one logs one non-secret warning per definition, and migration is manual re-entry only with no startup copy. `/v1/admin/config` never stores or returns a provider key; `PUT /v1/admin/integrations/{integration_id}/credential` writes or removes the managed key and applies live without a restart.
- The endpoint is an operator value, in order of precedence: `integration_endpoints.<id>` in `/v1/admin/config`, then a legacy group's `base_url`, then the definition's `endpoint.default`.
- A remote endpoint must use HTTPS. The operator endpoint in `integration_endpoints` and the settings groups enforce this: plain HTTP is accepted only for a loopback host.
- A connection test uses the adapter, the configured credentials and the declared route. The configured key is sent only to the origin (scheme, host and port) the definition is configured for, so a test of a different origin cannot carry the credential away.
- A move that keeps the key needs a pass that used that key. The managed-vault and environment precedence, live rotation and SQLite residue notes are in [provider-credentials.md](design/provider-credentials.md).

## 6. Scope and extensibility

The boundary does not depend on the protocol or the business domain. A REST service, a SOAP service or another protocol family follows the same split:

- the user installs, runs and reaches the service;
- the definition declares the address, the health operation and the service-specific differences;
- a generic protocol adapter owns the executable behaviour: parsing, error mapping, retries and streaming;
- StoryForge verifies the configured endpoint before the user enables the integration.

Reuse a generic adapter where one fits. Add a new adapter only for a real protocol or behaviour gap, and never branch a generic adapter on a provider id.

This document defines ownership and operational responsibility only. Protocol-specific implementation requirements stay with each adapter and integration contract.

## 7. Where this meets the implementation

| Concern | Implementation |
| --- | --- |
| Read or change an integration's endpoint or enablement | `GET` and `PUT /v1/admin/config` |
| Read the effective endpoint and verification state | `GET /v1/admin/config`, in the `integrations` list |
| Test a configured endpoint, or a candidate before saving it | `POST /v1/admin/integrations/{id}/verify` |
| Declared health operation | The `health` capability in `integrations/inference/<id>/integration.yaml` |
| Stored pass | `integration_verification` table in the service database |
| Definition and adapter rules | [Declarative integration catalog design](design/declarative-integrations.md) and [Python inference service](inference-service.md) |

## 8. Known discrepancies

The rules above are the intended model. These points differ in the current implementation. They are recorded here rather than changed silently in this documentation-only issue.

1. **A credential change does not invalidate a pass.** A pass records the endpoint, method, path and whether the credential was sent. Changing a key leaves a credential-bearing pass matching, so an already-enabled provider needs no new test. The next request with a bad key still fails with the provider's own error.
2. **A pass checks the HTTP status only.** The verification route treats HTTP 200 as success and does not validate the response body. Per-model capability checks validate responses separately.
3. **Startup is not gated.** A stored document that enabled a provider before this rule, or one edited outside the admin API, starts without a pass. The gate is on `PUT /v1/admin/config`.
4. **There is no provider configuration screen.** The endpoint field, the Test connection action and the gated Enable control are served by the admin API and the generated client, but no application screen uses them yet.
5. **A changed health route clears a pass but does not stop a running provider.** An enabled provider keeps running after its definition's health path changes; the old pass stops matching and is cleared on the next successful `PUT`. Only an endpoint move or an explicit `providers.<id>: true` is refused while the provider is enabled.

## 9. Related documents

- [Provider acceptance requirements](provider-acceptance-requirements.md)
- [Declarative integration catalog design](design/declarative-integrations.md)
- [Python inference service and provider layer](inference-service.md)
