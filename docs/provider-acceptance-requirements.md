# Provider acceptance requirements

This document defines the requirements for adding or changing a provider integration in the StoryForge catalog. It is the acceptance policy for supported integrations; the declarative integration design and the inference-service documentation describe the implementation.

The split between what the user owns and what StoryForge owns is in the [integration responsibility model](integration-responsibility-model.md). That model covers installation, service availability, verification and enablement, and it applies beyond inference providers.

The catalog may contain integrations that a user has not configured or enabled. Being present in the catalog does not mean a provider is active, installed, reachable, or ready to use.

## 1. Provider eligibility

A provider may be added to the supported catalog only when:

- Its service can be reached through an HTTP(S) endpoint.
- The integration has a documented, testable way to verify service availability.
- Its API protocol and supported operations are understood well enough to map them to a StoryForge contract.
- Its authentication and configuration requirements are known.
- Its official provider or installation source can be linked.
- Its behaviour can be tested without requiring live credentials or a live provider for the normal automated test suite.

A provider that offers no reliable way to verify availability is not eligible for the supported catalog. A dedicated route named `/health` is not mandatory; a lightweight operation that reliably verifies the service, such as listing available models, is acceptable.

## 2. Declarative provider definition

Every catalog entry must have a declarative definition that identifies, at minimum:

- Stable integration ID, display name, kind, version and description.
- Protocol and the registered adapter that implements it.
- Default base URL when the provider has one, and whether the endpoint is configurable.
- Authentication schemes and the names of required user-supplied fields.
- Supported capabilities/operations and their routes where the adapter contract requires them.
- A health-check operation: HTTP method and a path relative to the configured base URL.

The definition is metadata, not executable code. It must not contain commands, scripts, credentials, secrets, or unrestricted expressions. Unknown fields remain errors under the integration schema; extending the schema requires an explicit design and validation change.

The health-check operation must be declared for every HTTP provider definition. It may point to:

1. A provider's dedicated health or readiness route; or
2. A lightweight, read-only operation that demonstrates availability, such as the existing `list_models` operation when no dedicated health route is provided.

The health-check path is relative to the configured base URL. The definition must state the HTTP method and route explicitly; application code must not guess a provider's route.

## 3. Endpoint verification and enablement

Provider configuration must distinguish catalog availability from activation:

- A definition being shipped means the integration is available to configure.
- A provider is enabled only after the user has configured it and satisfied its verification requirements.

For providers that require endpoint verification:

1. Populate the editable base-URL field from the definition's default, when one exists.
2. Let the user change the base URL.
3. Provide a **Test connection** action.
4. Have the Python service perform the declared health-check request through the appropriate adapter/transport, using the configured base URL and user-supplied authentication.
5. Treat HTTP 200 as the successful connection result. Where practical, also validate enough of the response to establish that it is compatible with the expected operation.
6. Make **Enable** available only after a successful test.

Verification is tied to the exact endpoint and relevant connection configuration that was tested. Changing the base URL, health-check route/method, or credentials is intended to invalidate the prior verification and require another test. Verification state must not be treated as proof of current availability indefinitely; its persistence and revalidation policy must be defined by the implementation.

Current implementation: a pass records the endpoint, method, path and whether the credential was sent. An endpoint or health-route change makes it stop matching, and moving a provider that keeps its configured key needs a pass that used the key. Setting or removing a managed credential clears the pass. A 200 is a pass only when the response body also matches the declared probe: a model-list route must return a JSON object with a `data` array of objects, and a dedicated health route must return a JSON object with status `ok`. A pass is valid for 24 hours; after that it is stale and needs a new connection test. Startup does not register an enabled HTTP provider without a fresh matching pass, including one whose health route changed or whose pass did not use its configured credential; the service starts without that provider and logs a warning so the operator can test the connection again and restart. The running service reports current provider health separately. The [integration responsibility model](integration-responsibility-model.md) section 8 records the resolved discrepancies.

A successful test proves that the configured service endpoint responded to the declared check. It does not prove that software was installed through StoryForge, nor should StoryForge attempt to inspect or manage external processes.

## 4. Disabled-by-default distribution

All provider configurations shipped with StoryForge must be disabled by default.

- A fresh StoryForge installation must be able to start and operate without any provider installed, running, or configured.
- Provider definitions contain non-secret metadata and safe defaults only. Credentials are always supplied by the user.
- A disabled provider must not cause connection attempts, health checks, model discovery, credential validation, or other provider communication during startup.
- Users explicitly configure, test and enable a provider.
- Users can disable a provider without deleting its definition or losing its saved configuration and credentials.
- Re-enabling a provider must respect the verification policy; stale verification must not silently authorize activation.

Provider availability (definition present) and provider activation (enabled) are separate states.

## 5. Official setup links

StoryForge should direct users to the provider's official source rather than copying or maintaining third-party installation instructions.

- **Cloud providers:** provide a link to the official provider website or API documentation, with concise guidance that the user must obtain and supply their own credentials. Include account or billing notes only when they materially affect setup.
- **Local providers:** provide a link to the official GitHub repository or official download page. The user installs, configures, starts and stops the software independently.
- **All providers:** use official sources where possible. Do not reproduce upstream installation instructions in StoryForge or imply that clicking the link installs anything.

StoryForge configures the connection and communicates with the provider. It does not install, launch, stop, update, or manage local provider processes or model files.

## 6. Protocol and adapter compatibility

- Prefer an existing generic adapter when the provider implements a supported protocol and contract.
- A provider using an existing adapter should normally require a declarative definition and tests, not provider-ID-specific code.
- Add a new adapter only when a real protocol or behaviour gap cannot be expressed safely through the existing adapter contract.
- Do not add provider-ID branching to generic adapter code to accommodate one vendor.
- The adapter, not the definition, owns protocol parsing, provider-specific error mapping, streaming details and other executable behaviour.
- Definitions must not advertise capabilities the selected adapter does not implement.
- Keep operation contracts separate. Chat inference, image generation, audio, video and other media operations must not be forced into a chat-only contract.

## 7. Authentication and secrets

- Never include API keys, tokens, passwords, or other credentials in shipped definitions, documentation examples, source control, or client-side code.
- Declare the names and secret status of required credential fields; users supply the values through the supported secure configuration path.
- Do not log or display secret values. Errors and diagnostics must redact them.
- A provider that requires authentication must clearly identify the required credential and link to the official place where the user obtains it.
- Local services that legitimately do not require a key may use the protocol's supported unauthenticated loopback configuration. Remote endpoints must follow the existing transport security rules.

## 8. Endpoint and transport safety

- Use HTTPS for remote provider endpoints.
- Plain HTTP is acceptable only for explicitly identified local/loopback endpoints under the existing integration security rules.
- Health-check routes must be read-only and lightweight. They must not trigger generation, incur avoidable cost, or mutate provider state.
- Connection testing must use bounded timeouts and must not expose credentials in logs or error messages.
- The endpoint and health-check path must be validated as configuration, not treated as arbitrary executable input.
- Provider communication and verification belong in the Python service. The application owns the user-facing configuration and enablement state; it does not independently implement provider protocols.

## 9. Documentation and tests

Each provider integration must have documentation consistent with its declarative definition. At minimum, document:

- What the integration supports and does not support.
- The protocol/adapter and operations it exposes.
- The default endpoint and which settings users may change.
- The declared health-check operation and what a successful test establishes.
- Authentication requirements and which fields are secret.
- The official provider, account, or installation link.
- Relevant limitations, known incompatibilities and setup notes.

Automated tests must cover the definition and adapter contract using a fake or stub transport. At minimum, include:

- Successful health-check response.
- Non-200 response and connection failure.
- Timeout handling.
- Correct base-URL and relative-path composition.
- Required authentication without leaking secret values.
- Endpoint/configuration changes invalidating previous verification.
- Disabled-by-default behaviour and absence of startup communication for disabled providers.
- Accurate capability advertisement and provider-specific error handling.

Live provider validation may supplement these tests, but normal CI must not depend on a live account, paid API, external network service, or user-installed local engine. The opt-in harness is `scripts/live_provider_acceptance.py`; it requires explicit environment configuration and records sanitized evidence without tokens, prompts or media bytes. A skipped run does not satisfy live acceptance. The operator procedure and current blocked status are in [Live provider and media acceptance](reports/live-provider-acceptance.md).

## 10. Ownership boundaries

| Responsibility | Owner |
| --- | --- |
| Provider identity, defaults, protocol, routes and declared metadata | Declarative integration definition |
| HTTP communication, health checks, protocol handling and provider errors | Python inference/media service and its adapters |
| Provider selection and execution | Python service, within the relevant operation contract |
| User-facing configuration, test action and enable/disable controls | Application |
| Credentials and local provider installation/lifecycle | User/operator |
| Story, project, production workflow and artifact state | C# application |

The [integration responsibility model](integration-responsibility-model.md) expands this table into the five states a catalog entry passes through, the operational rules, and the resolved implementation discrepancies.

A provider integration must preserve these boundaries. In particular, C# orchestrates provider-backed work but does not implement provider communication or media generation, and StoryForge does not take ownership of external provider process lifecycle.

## 11. Relationship to implementation documentation

This document defines acceptance policy. It does not replace the machine-readable schema, the detailed declarative integration design, or the inference-service implementation guide:

- [Integration responsibility model](integration-responsibility-model.md)
- [Declarative integration catalog design](design/declarative-integrations.md)
- [Python inference service and provider layer](inference-service.md)

When implementation details change, update those technical documents and this policy if the provider acceptance requirements themselves have changed.
