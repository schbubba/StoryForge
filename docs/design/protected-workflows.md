# Protected workflow packages and privileged step access

Status: research and design for package trust and step restrictions. Host actor
authorization is implemented with organization-aware roles, service identities
and narrowing credential scopes (#783; see
[`organization-rbac.md`](organization-rbac.md)). This document does not
implement package encryption, signing, per-package grants or step access
restrictions.

Issue: #455. Related research: #452 (first-class project model).

## 1. Summary

StoryForge has three separate security questions that are easy to confuse:

1. **Package confidentiality and integrity.** Can someone read or change a
   package on disk?
2. **Publisher trust.** Did this package come from the publisher it claims, and
   has it changed since publication?
3. **Actor authorization.** May this person or process discover, inspect,
   configure, run, approve or administer a workflow that uses a privileged
   step?

The current platform answers the actor part of the third question with
organization and project roles over narrowing credential scopes (`read`, `run`,
`approve`, `admin` plus separate audit scopes), additional local users and
service identities. It still has no per-package grants or step-access classes.
A loopback Python service has its own `read`, `inference` and `admin` scopes.
Workflow packages are declarative directories. They contain no executable code,
but they also carry no publisher identity, signature, trust level or step-access
classification.

The recommended direction is:

- Keep packages declarative and interpreted by platform code.
- Add an explicit **access class** to step-type contracts, not to package
  metadata. Metadata is descriptive and never changes execution.
- Enforce access at package validation, run start and the conductor, with the
  Python runtime as a defence-in-depth check. Do not treat UI hiding as
  authorization.
- Add optional **publisher and signature** fields to the package manifest. Use
  signatures for integrity and publisher identity. Do not rely on compiled or
  password-protected archives for secrecy on a machine the user controls.
- Keep package trust, actor permissions and runtime execution as separate
  concepts. A signed package does not grant a user permission to run a
  privileged step, and a permitted user does not make an unsigned package
  trusted.

## 2. What exists today

### 2.1 Packages are declarative directories

`WorkflowPackageLoader` discovers a directory with `workflow.yaml`, loads
package-relative model files and validates the package. A package may contain
only YAML, Markdown, JSON and text files. Absolute paths and paths that leave
the package are rejected for the manifest and model files. Other files are
filtered by extension, but a symlink with an allowed extension is not currently
checked for containment. That is a gap, not a guarantee.

`WorkflowPackage` carries identity, schema, runtime contract, required
capabilities, inputs, models, steps and descriptive metadata. It has no
publisher, signature, trust level or access policy.

The package format is documented in
[`declarative-workflows.md`](declarative-workflows.md). Installation packages
live under `workflows/` and are copied by the installer. Organization-owned
packages and builder drafts live under the active organization's roots and are
authored, imported, exported and published through the workflow builder API and
UI. Portable zip import/export exists, but packages carry no signature,
publisher identity, revocation list or update channel.

### 2.2 Step types are platform contracts

`WorkflowStepTypeDefinition` in `StoryForge.Core` declares:

- identity and version;
- purpose and description;
- input and output ports with a data kind and required flag;
- configuration definitions;
- execution runtime and capabilities;
- validation requirements.

It has no access class, actor requirement or trust requirement. The platform
catalog is `WorkflowStepTypes.Platform`; a package cannot define a step type.
Python maps the same `type@version` to a handler.

This is a good base for an access classification: the contract is already the
single place that says what a step is and what it needs. Adding an access class
there keeps the rule out of package YAML and out of individual handlers.

### 2.3 Host authorization has organization roles but no step access

`StoryForge.App` has two modes:

- `LocalOwner`: loopback only, no login. The gate creates the local identity for
  `user_local_owner` with all scopes.
- `Network`: TLS, user login, sessions, CSRF, paired devices, bearer tokens,
  organization/project roles and service identities.

The host scopes are `read`, `run`, `approve` and `admin`, plus separate
`audit-read`, `audit-export` and `audit-admin` scopes. `admin` satisfies the
narrower ordinary scopes, but ordinary `admin` does not grant audit scopes.
Workflow endpoints declare a `RequiredScope`; the network gate checks endpoint
metadata first, then falls back to read for GET and admin for other writes. The
approval endpoint requires `approve`.

Issue #783 adds the RBAC layer: built-in organization and project roles,
additional local human users, service identities and ownership transfer. The
central route policy in `RbacAuthorization.cs` checks permission identifiers,
not role names. Credential scopes narrow role permissions. Installation
permissions belong only to the installation owner. There are still no custom
roles, per-package permissions or step access classes. The UI has an
Organizations page for organization, membership, role, invitation and lifecycle
management; service-identity management remains on the API. A paired
device defaults to `read` and `run`; the owner can grant `approve` or `admin` at
pairing time.

### 2.4 The Python runtime has a separate, smaller scope model

The Python service has optional bearer keys with `read`, `inference` and
`admin` scopes. When authentication is disabled, every request is anonymous and
has all scopes. `POST /v1/workflow/steps/execute` requires the `inference`
scope. The runtime does not know the host actor, the package trust level or a
step access class.

This matters because a caller with an inference key can call the step endpoint
directly, without the conductor. The host is the normal caller, but the runtime
endpoint is an independent boundary.

### 2.5 Persistence and audit

`runs.db` holds projects, runs, steps, events, artifacts and approvals. `app.db`
holds users, the owner, organizations, role assignments, service identities,
sessions, tokens and pairing codes. Artifacts are files on disk. The approval
record stores an actor string, decision, note and time.

The host writes authentication events to `data/auth.log`. It records
security-relevant events in the separate hash-chained audit trail, including
organization, member, role and service-identity administration and denied API
requests. It does not write a package-import, package-trust or privileged-step
audit event.

### 2.6 UI

The UI lists packages, projects and runs, starts runs, shows artifacts and
exports, records run approval and artifact review decisions, shows host
settings, manages devices and pairing, and has the workflow builder for
organization-scoped drafts and portable package import/export. The
**Organizations** page covers organization creation, active organization
switching, lifecycle, members, roles, invitations and ownership transfer. It
uses the permissions returned by `GET /api/auth/me` to show or hide actions. It
has no publisher display, trust badge, service-identity management screen or
per-step access display. Hiding a step in the UI would not stop a direct API
call.

## 3. Concepts and trust boundaries

| Concept | Question | Current answer | Needed answer |
|---|---|---|---|
| Confidentiality | Who can read package files or step configuration? | Filesystem permissions only. | State what is secret, and accept that a local owner can read it. |
| Integrity | Has the package changed since publication? | No check. | Optional signed manifest and content hashes. |
| Publisher trust | Who published it? | No identity. | Publisher id and signature, with a local trust policy. |
| Actor permission | May this actor perform this action? | Organization and project roles narrowed by credential scopes. | Role or permission check at the package and step boundary. |
| Step privilege | Is this step safe for every user? | No classification. | Access class on the step type and an instance policy. |
| Runtime isolation | Can the step reach host data? | Python is a trusted loopback service. | Keep the boundary, and do not pass host secrets. |

The important rule is that these are independent. A signed package from a
trusted publisher can still contain an administrator-only step. A user with
`run` can still be forbidden from inspecting a protected step. A package that
is encrypted at rest is still readable by the owner once the host decrypts it to
execute it.

## 4. Proposed actor and permission model

### 4.1 Actors

| Actor | Description | Current mapping |
|---|---|---|
| Viewer | Reads packages, runs and redacted results. | Built-in `viewer` role and `read` scope. |
| Runner | Starts and cancels runs, supplies inputs. | `workflow.execute` permission (contributor or higher) and `run` scope. |
| Reviewer | Approves, rejects or requests changes at a gate. | `approval.review` permission (manager or higher) and `approve` scope. |
| Author | Creates or imports packages and edits workflow definitions. | `workflow.write` permission (owner, administrator or manager) and `admin` scope for builder drafts, portable import and publish. Authoring and publishing are not separate yet. |
| Publisher | Signs and distributes a package under a publisher identity. | No publisher or signing concept today. Publishing to the active organization uses `workflow.write` and `admin` scope. |
| Administrator | Changes host settings, providers, devices, tokens and trust policy; organization administrators manage organization and project members. | Installation owner for host/installation authority; organization `administrator` for organization/project administration. |
| System | The host itself, including scheduled work and internal steps. | Local process; no separate identity. |

RBAC already separates `workflow.read`, `workflow.write`, `workflow.execute` and
`approval.review` from organization and installation permissions. Builder
authoring, portable import and organization publish are API operations behind
`workflow.write` and the `admin` scope; authoring and publishing are not separate
permissions yet. A future model should separate:

- `workflow.author` (create, import, edit, validate)
- `workflow.publish` (sign and distribute)
- package and step access policy

The existing `read`, `run`, `approve` and `admin` credential scopes can stay as
narrowing gates for compatibility.

### 4.2 Permissions by action

| Action | Viewer | Runner | Reviewer | Author | Publisher | Admin |
|---|---:|---:|---:|---:|---:|---:|
| Discover package identity | yes | yes | yes | yes | yes | yes |
| Inspect public steps and models | yes | yes | yes | yes | yes | yes |
| Inspect protected step configuration | no | no | no | policy | policy | yes |
| Start a run | no | yes | no | yes | no | yes |
| Supply protected inputs | no | policy | no | policy | no | yes |
| Approve a gate | no | no | yes | no | no | yes |
| Create or edit a package | no | no | no | yes | no | yes |
| Import a package | no | no | no | yes | yes | yes |
| Sign a package | no | no | no | no | yes | yes |
| Change trust policy | no | no | no | no | no | yes |
| Read protected outputs or logs | no | policy | policy | policy | no | yes |

`policy` means the host must decide from the package trust level and the step
access class. It is not a fixed yes.

### 4.3 Visibility is not authorization

The UI may hide a protected step, but the API must still refuse it. The
authoritative checks belong in:

1. package validation and import;
2. run start, before a run is queued;
3. the conductor, before a step is dispatched;
4. the Python runtime, as a second check;
5. response redaction for logs, events, artifacts and run detail.

The UI is a presentation layer only.

### 4.4 Relationship to project roles (#452)

Project roles and package trust answer different questions. A project role says
who may see or change a project's runs, artifacts and approvals. Package trust
says where a package came from and whether it is intact. Step access says
whether a particular capability may be discovered, configured, run or
inspected.

A project owner is not automatically a workflow author or a publisher. A
project-level grant may narrow what a member can do with a package, but it must
not widen the package's trust level or a step's access class. For example, a
project owner may start a trusted package that contains an `admin` step, but
neither the owner nor the package can grant the owner permission to inspect that
step. The host checks all three layers: project membership, package trust and
step access.

## 5. Step access classification

### 5.1 Proposed classes

Add an access class to `WorkflowStepTypeDefinition`:

| Class | Meaning | Example |
|---|---|---|
| `user` | Safe for any runner. | `text.generate`, `template.render` |
| `author` | Changes package structure or authoring state. | A future package-edit step |
| `admin` | Changes host, provider, security or trust state. | A future provider-configuration step |
| `system` | Internal only; never selectable by a package. | Host maintenance or migration |
| `trusted-package` | Allowed only when the package is signed by a trusted publisher. | A step that reads a protected local path |

The class belongs to the step type. A package cannot lower it. A package may
raise the requirement for one instance, but it cannot lower the type's class.

### 5.2 Instance policy

Some steps are safe in general but sensitive in a particular package. A step
instance may declare a stricter requirement, for example:

```yaml
access:
  class: admin
  reason: Reads a host path outside the package.
```

This is a new contract field, not `metadata`. The current design says metadata
never changes execution. Access must change execution, so it cannot live in
metadata.

### 5.3 Enforcement points

| Layer | Check | Why |
|---|---|---|
| Package loader | Reject unknown access classes and a class lower than the step type. | A bad package fails before it runs. |
| Package import | Check publisher trust and signature. | A package cannot claim a trusted class without trust. |
| Run start | Check the actor's permission for every step in the run. | Refuse the whole run before side effects. |
| Conductor | Re-check before dispatch and before a resume. | A permission can change while a run waits. |
| Python runtime | Reject a step whose access class is not allowed for the caller. | Defence in depth for direct calls. |
| Response mapping | Redact protected configuration, inputs, outputs, logs and artifact paths. | A permitted runner may still not be allowed to inspect. |
| Audit | Record actor, package, step, class and decision. | Makes a refusal and a privileged run reviewable. |

A curated package may contain a protected step that an ordinary user can run
but cannot inspect. The host must resolve the step, run it and return only the
declared public outputs. The user must not receive the protected configuration,
the provider prompt or the raw artifact path.

### 5.4 Secrets and artifacts

- A step must never receive a provider key or an admin token. The current
  runtime contract already says this.
- A protected step's inputs and outputs need a sensitivity label, not only an
  access class.
- Artifact paths are not secrets by themselves, but they can reveal host layout.
  Return artifact ids and relative paths only.
- Approval records should name the actor and the protected step, but not the
  protected content.

## 6. Package format and trust model

### 6.1 Current format

A package is a directory with `workflow.yaml`, model files and optional
Markdown. It has no signature or publisher field. The installer copies the
`workflows/` directory into the installed version. The workflow builder also
imports and exports portable zip archives as organization-owned drafts; those
archives carry no publisher identity or trust metadata. There is no console
import command.

### 6.2 Proposed manifest additions

Add optional fields, so existing packages stay valid:

```yaml
publisher:
  id: example-publisher
  name: Example Publisher
  keyId: ed25519:...
trust:
  level: community        # community, verified, platform
  signature: ...
  signedAt: 2026-12-13T00:00:00Z
  contentHash: sha256:...
license: example-publisher-commercial-1.0
```

The exact encoding is an open decision. The important properties are:

- the signature covers the manifest and every package file;
- the publisher key id is stable;
- the host has a local trust store;
- an unsigned package is valid but has the lowest trust level;
- a package cannot grant itself a higher trust level;
- a revoked publisher key makes future imports fail, but does not silently
  change an installed package.

### 6.3 Signing, encryption and compilation

| Approach | Integrity | Publisher identity | Confidentiality on user machine | Runtime authorization |
|---|---|---|---|---|
| Plain directory | no | no | no | no |
| Signed manifest | yes | yes | no | no |
| Password-protected ZIP | weak | no | only until the host opens it | no |
| Encrypted package with host key | yes, if signed | yes, if signed | only at rest; the host can decrypt | no |
| Compiled or obfuscated package | weak | no | no | no |
| Signed package plus host access checks | yes | yes | no | yes |

A local owner can read the process memory, the package after decryption and the
host binary. Encryption can protect a package in transit or at rest, but it
cannot make the package secret from the machine owner who must run it. Do not
sell encryption or compilation as a security boundary.

### 6.4 Distribution and lifecycle

Recommended lifecycle:

1. **Author** creates a directory package.
2. **Validate** with the existing loader.
3. **Sign** the manifest and content hashes with a publisher key.
4. **Import** into a host-managed package store, with a trust decision.
5. **Install** an immutable version; keep the previous version for rollback.
6. **Run** with the package snapshot pinned to the run.
7. **Upgrade** only by importing a new signed version.
8. **Revoke** a publisher key or a package version; installed runs keep their
   pinned snapshot, but new runs refuse the revoked version.

The current installer already keeps versions and supports rollback. A package
store can reuse that pattern without changing the run store.

### 6.5 Licensing and repository-based distribution

A licence is a legal term, not a technical control. It can state who may use,
modify or redistribute a package. It cannot stop the machine owner from reading
or copying a package that the host must execute. Put the licence in the
manifest, show it before import, and record acceptance if the product needs it.
Do not describe a licence as encryption or access control.

A private repository can control who downloads a package, and signed releases
can prove what was downloaded. Once the package is on the user's machine, the
repository no longer controls it. Use repository distribution for curated
packages when the goal is controlled delivery, not local secrecy. Keep the
package format the same whether it arrives from a repository, a file or the
installer.

### 6.6 Public and internal authoring material

Keep the authoring contract public:

- the package schema and manifest fields;
- step type ids, versions, ports and configuration schemas;
- validation rules and diagnostic codes;
- the authoring guide and example packages;
- the signing and verification commands.

Keep these platform-internal unless a publisher needs them under a separate
agreement:

- trust policy and the list of trusted publisher keys;
- revocation lists and private signing keys;
- implementations of platform-only steps;
- provider prompts, evaluation data and internal model configuration;
- security thresholds and abuse detection.

Public schemas let authors build valid packages without exposing privileged
capabilities. Internal material must not be required to validate or run an
ordinary package.

## 7. Example scenarios

### 7.1 Platform-curated package with an admin-only step

A platform package contains a step that reads a protected host path. The step
type is `admin`. The package is signed by the platform publisher and marked
`platform` trust.

- A viewer can list the package and see its public steps.
- A runner can start the run. The host checks the actor's `workflow.execute`
  permission and the package trust. The protected step runs with host
  credentials, not the runner's credentials.
- The runner sees the public outputs only. The protected configuration, raw
  path and logs are redacted.
- An author cannot edit the protected step. The package is immutable.

### 7.2 User-authored package

A user creates a package with `text.generate` and `template.render`. Both steps
are `user` class. The package is unsigned and has `community` trust.

- The author can validate, import and run it.
- Any runner with `workflow.execute` can run it.
- The package cannot use an `admin` or `system` step.
- The UI shows an "unsigned" badge.

### 7.3 Third-party signed package

A publisher signs a package with an `author` step that writes package files.
The host trust store has the publisher key.

- The author can import it after the trust check.
- A runner can run it, but cannot inspect the author step's configuration.
- If the signature fails, import fails. The host does not fall back to
  "unsigned but valid".
- If the publisher key is revoked, new imports fail and new runs refuse the
  package. Existing pinned runs keep their snapshot.

### 7.4 Tampered package

An attacker changes one model file after import. The content hash no longer
matches the signed manifest.

- Import or upgrade fails.
- A run that already pinned the old snapshot is unaffected.
- The host records a package-integrity event.

## 8. Responsibility map

| Component | Responsibility |
|---|---|
| `StoryForge.Core` | Step-type access class, package trust contracts, permission names. |
| `StoryForge.Conductor` | Validate access classes, check run permissions, pin package snapshots, enforce before dispatch. |
| `StoryForge.App` host | Actor identity, scopes, trust store, package import, redaction, audit. |
| Python runtime | Reject a step call that lacks the required access class; never receive host secrets. |
| Persistence | Store package versions, publisher keys, trust decisions, run snapshots and audit events. |
| Package tooling | Validate, sign, verify, import, upgrade and revoke packages. |
| UI | Show publisher, trust level, access class and redacted results; never act as the only gate. |

The current dependency direction stays: `App -> Conductor -> Core`, and
`App -> InferencePlatform.Client`. The conductor must not read the host
database or the Python client directly.

## 9. Threat model and limits

- **Local owner is outside the boundary.** A local process can read `data/`,
  patch the host binary and inspect memory. Package encryption cannot stop the
  owner.
- **Network mode has organization roles but no per-package grants.** Two users
  can have different organization and project permissions, but packages and
  steps have no access classes, so a user who can run a project can run any step
  in its packages.
- **The Python service is trusted.** A leaked inference key can call the step
  endpoint directly. The runtime check is a second line, not a replacement for
  host authorization.
- **UI hiding is not security.** A direct API call bypasses the UI.
- **Signatures prove integrity and publisher identity, not safety.** A signed
  package can still contain a malicious or buggy step.
- **Revocation is not retroactive for pinned runs.** A run that already started
  keeps its snapshot. The host must record the trust decision at start.
- **Artifacts can leak through paths and logs.** Redaction must cover run
  detail, events, diagnostics and exported configuration.
- **The current package format has no signature.** Adding one is a format
  change, not a runtime patch.

## 10. Alternatives and trade-offs

### A. Do nothing

Lowest cost. The host keeps organization and project roles, and packages remain
unsigned with no step access classes. This is acceptable only while all packages
are local and trusted. It does not meet the issue's goal for curated or
third-party packages.

### B. UI-only restrictions

Cheap, but not a security boundary. A direct API call or a CLI run bypasses it.
Reject this as the primary control.

### C. Signed packages only

Good integrity and publisher identity. Does not answer whether a user may run a
privileged step. Pair it with actor permissions.

### D. Encrypted or compiled packages

Useful for distribution confidentiality, not for runtime authorization. The
host must decrypt or execute the package, so the owner can recover it. Use only
if a publisher needs protection from casual copying, and state the limit.

### E. Capability tokens for steps

A protected step could require a short-lived capability token issued by the
host after an authorization check. This is strong for runtime enforcement, but
it adds a token service and more moving parts. It is a later option if the
conductor and Python runtime need a stronger boundary.

### F. OS key store for publisher keys

Good for protecting signing keys at rest. It does not replace package
signatures or actor permissions. It is an implementation detail for the
publisher tool.

## 11. Phased implementation plan

### Phase 0: Decide and document

- Confirm the actor names and permission names.
- Confirm the step access classes.
- Confirm the package trust levels.
- Record what is secret and what is not.

### Phase 1: Step access and actor checks

- Add `access` to `WorkflowStepTypeDefinition` and the platform catalog.
- Add optional instance access to the package schema.
- Validate access in the loader.
- Add run-start authorization for every step.
- Re-check before dispatch and resume.
- Redact protected configuration, outputs and logs.
- Add audit events.
- Keep existing packages valid with a default `user` class.

### Phase 2: Package trust and import

- Add optional publisher and signature fields to the manifest.
- Add a local trust store and a package import command.
- Verify signatures and content hashes.
- Add trust levels and a UI badge.
- Add upgrade and revocation.
- Keep directory packages valid as `community` trust.

### Phase 3: Per-package grants and stronger separation

- Built-in organization and project roles, local users and service identities
  exist (#783).
- Organization creation, active-organization switching, lifecycle, members,
  roles, invitations and ownership transfer exist in the UI (#797).
- Split authoring and publishing from host administration.
- Add per-package grants.
- Add audit review controls in the UI.

### Phase 4: Stronger runtime isolation

- Consider capability tokens for protected steps.
- Consider a separate runtime identity or sandbox.
- Consider encrypted distribution only if a publisher needs it.

## 12. Open decisions

- Are step access classes fixed by the platform, or can a trusted publisher
  define a subclass?
- Does a protected step run with the host's credentials or the actor's
  delegated credentials?
- Can a user run a curated package with a protected step without seeing the
  step at all, or must the package show a redacted placeholder?
- Which trust levels exist, and who can grant them?
- Is the signature over the manifest only, or over a content hash tree?
- Where does the trust store live: `app.db`, a separate file, or the OS key
  store?
- How are publisher keys rotated and revoked?
- Does a package upgrade require a new approval, or can it reuse the previous
  approval?
- How do project-level permissions in #452 interact with package permissions?
- Is a capability token worth the extra complexity in v1?

## 13. Evidence

| Claim | Evidence |
|---|---|
| Packages are declarative and contain no code. | `docs/design/declarative-workflows.md`; `WorkflowPackageLoader`; `WorkflowPackage`. |
| Step contracts have no access class. | `dotnet/src/StoryForge.Core/Workflows/WorkflowStepTypeDefinition.cs`. |
| The platform catalog is fixed in C#. | `WorkflowStepTypeCatalog.Platform`; `WorkflowStepTypes.Platform`. |
| The host has organization and project roles, narrowing credential scopes and service identities. | `docs/security-network-mode.md`; `docs/design/organization-rbac.md`; `RbacAuthorization.cs`; `RbacCatalog.cs`; `SecurityService.cs`; `SecurityStore.cs`. |
| Workflow endpoints declare scopes. | `WorkflowRunEndpoints`; `RequiredScope`; `SecurityService.Allows`. |
| The Python service has separate scopes. | `src/inference/storage/keys.py`; `src/inference/api/dependencies.py`. |
| The runtime endpoint requires `inference`. | `src/inference/api/routes.py`; `docs/design/declarative-workflows.md`. |
| Packages are copied by the installer and unsigned. | `docs/install-and-upgrade.md`; `scripts/install.sh`; `scripts/install.ps1`. |
| Runs, approvals and artifacts are in `runs.db`. | `WorkflowRunRecords`; `docs/design/declarative-workflows.md`. |
| The UI has role-gated organization management on `/organizations` but no package trust controls or service-identity screen. | `ui/src/pages/OrganizationsPage.tsx`; `ui/src/pages`; `docs/design/architecture.md`. |
| Local owner can read the data directory. | `docs/design/architecture.md` §5.1; `docs/security-network-mode.md` trust boundary. |

## 14. Recommendation

Start with Phase 1. It gives the largest security gain for the least new
infrastructure: a step access class, run-start authorization, conductor
re-checks, redaction and audit. It does not require package encryption, a public
key infrastructure or cloud accounts.

Add Phase 2 when StoryForge starts distributing curated or third-party
packages. Signatures and a trust store answer publisher identity and integrity.
Do not claim that they provide confidentiality or runtime authorization.

Keep Phase 3 for per-package grants, authoring/publishing separation and UI
role/audit management. Keep Phase 4 for the point when a protected step must be
isolated from the host process. Until then, state the limits plainly: the local
owner is trusted, the UI is not a security boundary, and a package on the
owner's disk is readable by the owner.
