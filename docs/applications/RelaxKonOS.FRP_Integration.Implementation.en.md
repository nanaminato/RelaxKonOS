# RelaxKonOS FRP integration — current implementation boundary

For Windows FRP installation, the Helper and Server recognize [Win32 errors 225 and 226](https://learn.microsoft.com/en-us/windows/win32/debug/system-error-codes--0-499-) and their file I/O HRESULTs. The Helper reports `FileBlockedByProtection`. The installation ledger records `tunnel.runtime_security_blocked` and the desktop directs the operator to protection history on the host. A missing file or access denial alone cannot establish that protection software intervened. Check the host events for asynchronous removal. The installer does not add protection exclusions.

The active `FrpTunnelProvider` retains the child process handle. Configure the canonical absolute executable path in `FrpRuntime:ObservedChildPath` and the independently trusted SHA-256 of that executable in `FrpRuntime:ObservedChildSha256`, then restart Server. The archive has a separate digest. Without a pin the process has no verified native observation. A profile, PID or filename cannot authorize access.

Windows pins the image during launch. Linux rechecks the running image and arguments. SQLite startup with the tunnels module enabled creates the access, binding and publication tables without granting access. Reads require a target-specific grant. Ubuntu tests verified Helper IPC, loopback traffic switching and stale reference rejection with a temporary systemd instance. Reviewed publication requires a reload mechanism, traffic evidence from both ends and a provisioned recovery key. Windows service testing, power loss during the Helper switch and non-loopback publication remain open.

This document records the code-level V1 boundary implemented from the FRP integration Goal. It does not change the architecture or security constraints in the Goal document.

## Implemented control plane

- `Shared/RelaxKonOS.Protocol/Tunnels` owns the JSON contract and route constants. Controllers can read saved profile tokens and FRPS credentials. Observer lists and FRPS status report configuration flags without decrypting secrets. Generated TOML and protected-secret payloads are never exposed.
- The Server persists FRP server profiles and tunnel desired state in SQLite, scoped to the JWT subject, with optimistic revision checks and unique remote-port constraints. Runtime/process state remains host-local and is not a Workspace preference.
- The server rechecks TunnelsManage before returning credentials and sends Cache-Control no-store for tunnel responses. Credentials remain protected at rest with ASP.NET Core Data Protection; runtime logs and audit records omit credential bodies.
- `TunnelsRead` permits Controller and Observer sessions to read safe state; `TunnelsManage` requires a Controller session. The policies recognize both raw JWT `role` and the framework-mapped role claim, while never trusting a client app id. Profile, tunnel, and token mutations write sanitized audit records without request bodies or TOML.
- External Runtime detection accepts only a canonical absolute file path, checks existence and executable status, and invokes only `<fixed-path> --version` through `ProcessStartInfo.ArgumentList`. It never modifies, starts, upgrades, or kills an external executable while detecting it.
- Applying a profile serializes work per profile, writes a private temporary TOML, invokes only `<fixed-path> verify -c <fixed-temp-path>`, then replaces the managed configuration and starts a RelaxKonOS-owned `frpc` child process using an argument list. A failed verification or start returns a stable problem code and keeps/restores the previous configuration. Stop uses the stored process object plus PID/start-time check; it does not search for or kill processes by name.

## Supported configuration surface

Only `tcp`, `udp`, `http`, and `https` desired state is accepted. The generator has a closed schema: server host/port, token authentication, TLS enablement, local host/port, remote port/domain, and per-proxy transport compression/encryption. It emits no `includes`, plugins, environment substitution, arbitrary TOML, arbitrary command arguments, OIDC, STCP, XTCP, visitor, or `frps` settings.

Install Tunnel Manager (relaxkonos.tunnels) from the application store as an official optional package. Launch requires the server.tunnels capability on the connected server. The app requests read and management access separately. Component Center manages the FRP runtime.

The Avalonia Tunnel Manager is a single-window workspace with Overview, Tunnels, FRP Servers, and Runtime pages. The desktop SDK strips tokens and dashboard passwords from list and status responses even when a controller delegates read access. The server list, logs and tunnel definition editors receive profiles without tokens. The profile editor fetches the current configuration separately. The tunnel client binds each request to the active login and disables automatic redirects. Profile and tunnel editors open in their own windows. Each server row opens an independent, auto-refreshing log window, so several server logs can be viewed at once. It uses the authenticated session's absolute Server URL for every request (it never relies on an unset `HttpClient.BaseAddress`), supports Profile/Tunnel Desired State CRUD and explicit External-runtime probing, and opens the profile editor with an empty replacement token field. Runtime installation requires an explicit in-UI confirmation in addition to the Server-side confirmation check.

## Runtime trust and release operations

Managed runtime changes use `POST /api/v1.0/installations/Frp/{Install|Upgrade|Repair|Uninstall}`, with Controller authorization, host authorization, explicit confirmation, and a stable idempotency key. Install, upgrade, and non-rollback repair require a pinned version; rollback is Repair with rollback enabled. Responses, active queries, recovery by ID, and cancellation use the common Installations contract. Install supports host downloads, server archives staged through `/installations/Frp/file-reference`, and phone archives uploaded through `/installations/Frp/package`. Requests carry only FileReferenceId; package references are available only for Install. Read status at `/tunnels/runtime`, trusted download information at `/tunnels/runtime/download?version=...`, and explicitly probe a specified external file with POST `/tunnels/runtime/external/detect`.

Every archive source must match host configuration for the current RID, an HTTPS official GitHub release URL, a fixed 64-character SHA-256, and a supported archive format. Archives enter a private temporary file and must match the trusted manifest before extraction. There is no latest version or former runtime/managed installation route.

The install pipeline downloads to a private temporary file with a bounded stream, verifies the SHA-256 before extraction, rejects path traversal, symlink/device entries, oversized entries and unexpected archive contents, extracts only `frpc` / `frps`, checks `frpc --version`, and then activates the new version by atomically replacing a private `state.json` pointer. Previous versions remain in distinct version directories; rollback verifies the previous `frpc` again before switching the pointer. Failed downloads, checksums, extraction and health checks cannot replace the active version.

The shipped `appsettings.json` freezes FRP `v0.71.0` Linux x64/arm64 and Windows x64/arm64 assets with fixed GitHub-release SHA-256 values. A host without a matching RID entry returns `tunnel.runtime_release_not_configured` rather than downloading an unverified binary; releases must never be selected as “latest”.

The Server verification suite uses a local `tar.gz` fixture and replaceable HTTP client to cover successful installation, active/previous switching, rollback, wrong checksum rejection, unexpected archive-content rejection, Desired State → `frpc verify` → process start/stop, unapplied edits, reapplication, sanitized logs, and token lifecycle. It does not require a network download or a locally installed FRP binary.

FRP's official configuration reference documents `frpc verify -c <config>` as the validation contract used here. The official release page publishes per-asset SHA-256 values; a release manifest must copy those values before any managed installer is exposed. Current upstream compatibility and lifecycle information must be revalidated during that work; do not infer a version from this document.

## Operations

Private generated files are under `data/tunnels/frp/<profile-id>` below the Server content root; Unix modes are tightened to `0700` for the directory and `0600` for TOML and backup files. Runtime versions and their state pointer are likewise private. Windows uses the service account's data directory and must be deployed with an ACL granting only that account access. Defender is never modified. A quarantined or missing Runtime is reported as unavailable; RelaxKonOS authentication and LAN APIs have no FRP dependency. Runtime stdout/stderr is drained, bounded to 200 sanitized lines per profile, and a dedicated read endpoint never returns generated configuration or credentials. The state transitions to `Connected` only after FRP reports a successful server login; recognized authentication failures are shown as disconnected rather than a synthetic healthy state.

Application retains an in-memory SHA-256 identity of the profile revision, sorted tunnel IDs/revisions, and protected Token version. It contains no plaintext Token and is neither exposed nor persisted. Edits to any associated desired state project active tunnels as `SavedNotApplied`; missing applied identity yields `Unknown`, and disabled tunnels cannot be `Connected`. Helper process state after restart alone cannot prove the current desired state was applied. Process output and exit callbacks update state only when their process instance still owns the profile, so late events from a replaced process cannot overwrite the replacement. `Connected` does not prove registration or public reachability of every proxy.

As of build 236 each profile, definition or token change commits with its audit in a single SQLite transaction. Removing a profile or changing authentication also clears its secrets in that transaction. Profile/tunnel CRUD, Token writes, apply, and stop are synchronous APIs without operation IDs or idempotency keys. Lost responses require factual observation and cannot be described as safely replayable. Runtime installation has a separate durable task contract. The `--frpc-state-only` and `--frpc-lifecycle-only` checks use local fixtures; real frps, public networking, and Windows Helper require their target environments. Android behavior and scope are maintained in [the Android FRP document](../../Client/RelaxKonOS.Client.Android/docs/features/Tunnels.md).

## Managed frps configuration, revisions, and process facts

frps is host-global. Configuration includes bind address/port, allowed ports/ranges, optional HTTP/HTTPS vhosts, forced TLS, Token, and optional dashboard address/port/account/password. Saves require confirmed and the original expectedRevision (zero for first configuration); a locked CAS increments the saved revision or returns an audited 409 conflict. Configuration files require the current revision field with no legacy parsing. Data Protection protects bounded single-line Token/dashboard credentials. Blank replacements preserve existing secrets. Controller PUT and GET responses include the saved token and dashboard password. The controller editor GET continues to audit reads.

DTOs expose saved revision and the active process appliedRevision. Saving does not restart or change the running revision. Starting an existing process with a different saved revision requires explicit Stop/Start. Successful Stop returns Disconnected. Each listener probes its actual bind address, including the dashboard address, and returns stable failures for occupied ports. The service manager owns process lifecycle; stopping must be confirmed before a runtime or its ownership records can be removed.

Both platforms observe managed FRP through the OS service manager and persistent applied identities. Reopening Server does not lose process ownership or the applied revision. External FRP executables still run under the ordinary Server identity and are stopped with Server. Running proves process startup, not public reachability.

Managed FRPC/FRPS now run as independent SCM services on Windows and systemd units on Linux, with one FRPC service per profile. Server and Helper shutdown leave these services running. Persistent applied identities preserve configuration fingerprints and FRPS revisions across Server restarts. See the [implementation progress](../services/ServerProcessSupervision.md). The `--frps-only` checks use isolated SQLite/Data Protection and a service transport fixture to verify retained running state, revision recovery, explicit stopping, credentials, and port conflicts. `--independent-component-services-only` verifies service scope and protocol boundaries; actual SCM/systemd and reboot behavior still require isolated hosts.

## Linux system removal with retained configuration

For the pinned v0.71.0 bundle the Helper checks both executable hashes, release evidence, all instance directories, unit files, overrides and running process images under one lifecycle lock before stopping services. Component Center and platform maintenance use this same transaction. Maintenance also checks for independent services if the Server release pointer is gone. The Server checks its private cache separately and removes only verified entries.

`/var/lib/relaxkonos-components/frp-removal.json` records the previous service and startup states and file digests. Investigate changes and explicitly retry the original uninstall after interruption. Preserve the pending record. Completed removals retain the receipt and original configurations in `/var/lib/relaxkonos-components/frp-retained-<operation-id>/` with mode 0700. Restrict access because configurations can contain secrets. The service account remains. A new installation does not activate retained configurations.

A private Ubuntu systemd boot exercised two FRPC connections to FRPS across a Core stop, ownership conflicts and explicit retry after Helper termination. Cross-version updates, physical power loss and Windows SCM remain separate checks.

## Linux system service publication

A host administrator grants the current principal and device scoped `read`, `bind` or `publish` rights through the [access endpoints](../architecture/RelaxKonOS.Protocol.md). Removing a binding or grant preserves the service. A configured policy prevents direct profile start and stop. Pending publications also block explicit removal.

Publication only switches the local port of one TCP proxy on a verified systemd client with a loopback server and two loopback HTTP origins. Preconfigure a root-owned 0700 directory at `/var/lib/relaxkonos-components/frpc-publications/<lowercase service UUID without hyphens>/` with three root-owned 0600 files. Use distinct, nonprivileged ports in `policy.json`, for example `{"ServerPort":17099,"RemotePort":19090,"First":19999,"Second":19998}`. Generate independent 32-byte random keys for `journal.key` and `probe.key`. Share only the probe key with the controlled origins. Review retained policy before reusing an ID.

Helper requests `GET /.well-known/relaxkonos-frpc/<nonce>` through the proxy. Each origin returns HTTP 200 and the raw 32-byte HMAC-SHA256 of ASCII `frpc/v1/<own decimal listening port>/<nonce>` using the probe key. The nonce contains 64 uppercase hexadecimal digits.

Helper verifies the original route and the candidate under the service account, journals recovery material with AES-GCM, exchanges the configuration and metadata directory atomically, and restarts only that instance. Connections may briefly drop. Failure triggers guarded compensation and another probe. A pending claim can be reconciled from a protected Helper receipt after Core restarts. Unknown outcomes block automatic replay.

## Windows system service observation

An administrator on the current controller can grant read or binding access for one registered component service. Revocation requires the service identifier and the original grant generation. The host determines the service type. On every read Helper checks the SCM registration, protected files, parent and child processes, start times and applied identity. A grant by itself does not prove that the service exists. Publication grants are unavailable for Windows component services.

## Platform removal and publication recovery

Windows personal installations retain the sibling `runtimes` tree, including FRP programs and instance configuration, when removing the dedicated Helper. This also applies when purging platform data. Explicit FRP cleanup still requires its own ownership and publication checks.

Build 235 checks tunnel deactivation, startup with tunnels disabled, explicit FRP removal and platform data deletion. The four instance tables may be absent as a group. A partial group, a substituted table, an unknown state or a pending publication blocks these operations. Expiry, revocation and deletion of the draft cannot settle a publication. A ready review has not been issued. Verified, rejected and restored publications are terminal. This read-only check neither decrypts credentials nor validates the live configuration.

Profiles, definitions, secrets, instance bindings, rendered files, recovery material and managed FRP data inside the platform also block data deletion. Reconcile the publication in the application or uninstall while retaining data. Explicit component removal still requires ownership and dependency checks.

### Removing a single tunnel definition

Build 415 uses the [review, apply and receipt endpoints](../architecture/RelaxKonOS.Protocol.md). Stop the profile and resolve bindings and pending publications first. Both phases hold the same profile lock as apply and stop. On Linux and Windows the Helper must confirm the absence of an active managed process even if the profile now selects an external executable. The server rechecks ownership, session authority, revision and the contents of both records. It commits the selected deletion, audit entry and receipt together. Retrieve the receipt after an uncertain response. Other definitions, profile, secrets and native files remain intact. Profile deletion is a separate operation.

### Conditional token writes

Build 421 requires both `token` and `expectedRevision` at `PUT /api/v1.0/tunnels/profiles/{profileId}/secret`. The desktop editor sends the revision read or saved for that profile. The server checks ownership and the revision inside the SQLite write transaction. It commits the encrypted value, updated timestamp, incremented profile revision and audit entry together. A successful write returns 204 and invalidates earlier profile edits, deletion reviews and publication inputs even when the value is unchanged. Missing or extra fields return 400. A revision conflict returns 409. After an uncertain response, reread the profile before deciding whether to retry.

### Removing an empty profile and its saved token

Build 416 uses `dataId`, `recordId`, `profileId` and `revision` for both targets. Select `tunnels.profiles` and supply the profile ID in both ID fields to remove one empty profile and its saved token. Any linked definition, binding, pending publication, unknown or running process, changed ciphertext or lost authority blocks deletion. The audit entry and receipt commit with the deletion. Stopping services and removing native files remain separate operations. The platform purge check reports the entire retained domain as `tunnels.definitions`.
