# Tailscale Server/Helper checks

Build: `dotnet build Tests/Tailscale/RelaxKonOS.Tailscale.Tests.csproj -m:1`.
Run: `dotnet run --project Tests/Tailscale/RelaxKonOS.Tailscale.Tests.csproj --no-build`.
Registered suite: `tailscale-server` in `Tools/tests.json`.

Uses temporary files, real SQLite/protected receipts, the production module lease proxy and a loopback HTTP server.
Native Tailscale actions use test replacements. Includes conditional mutations, operation ownership, immutable original
receipts, lost replies, manual recovery preview/closure, quiescence and revision conflicts, and closure evidence validation.

The process-quiescence check starts the test-only .NET apphost named `tailscale` from the QuiescenceProbe
subdirectory of the test build. It waits for a readiness message before calling the production guard and
requests a clean exit via redirected stdin. Only the fixture child is terminated on failure.
The check never invokes the installed CLI, stops tailscaled or changes host network configuration.
The OS probe only establishes CLI name detection on the execution platform, not real daemon or interruption acceptance.

Tests require ordinary loopback sockets and temporary filesystem atomic publication. The Codex sandbox may block these;
run the same harness with those restrictions lifted rather than treating the blocked run as a pass.

First-login native/privacy checks also cover bounded structured stdout, exact official login-link allowlisting,
transient secret containers, configuration/revision drift and cancellation. The native adapter is not exposed by the
production dispatcher or HTTP routes yet; these tests do not represent a complete login workflow or real enrollment.
Challenge re-read checks require the original fingerprint and preference digest, reject rotation during observation,
completed login and cancellation, and verify that re-reading never invokes `up` again. Authorization and expiry must
be enforced by the future operation coordinator; this internal adapter does not provide those gates itself.

Durable login ledger checks cover the Helper-owned intent published before `up`, one-shot receipts that store only the
challenge fingerprint, identity/expiry conflicts, orphaned evidence, cancellation after submission, idempotent repeated
begin, refusal to derive success from a later `Running`, manual closure of unknown or issued attempts, and the resulting
control block. These are real temporary files and locks with replaced native commands; no real enrollment is performed.

The Helper login bridge checks the closed login verbs over the privileged request shape, including confirmation, identity
mismatch, challenge redaction and closure refusal. The Server coordinator checks session/host binding, plan expiry, grant
revocation, challenge delivery state, recovery preview and closure; the HTTP group additionally verifies authentication,
`Cache-Control: no-store` and non-replay over real loopback. None of these perform a real browser login or daemon change.
