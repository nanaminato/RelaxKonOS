# Proxy network recovery

The desktop proxy manager checks the original grants again before dispatch and on return. Revoking and restoring access during token renewal invalidates the pending uninstall review. Consult the original receipt for work already accepted. [Verification](../platform/RelaxKonOS.StatelessApplications.Acceptance.md#proxy-workspace-1133)

On startup, RelaxKonOS evaluates any durable TUN recovery marker before allowing another activation. `Emergency disable TUN` restores the captured network state independently of runtime uninstall and leaves the marker in place if restoration fails.

When a direct Mihomo reload loses its acknowledgement, the Component Center runtime recovery panel shows the original operation ID. An operator with management permission and host elevation can retry. When the live result is unknown, the retry restores the previous configuration on disk only if the protected active file still matches the candidate digest. The operation remains pending because Mihomo may still be running the configuration it loaded.

If profile publication recorded the controller acknowledgement, startup recovery or a named retry verifies the candidate file and finishes the original profile commit. A subsequent retry can read the saved receipt. Changes to the candidate file or profile identity keep recovery pending. Emergency TUN disable and system proxy recovery continue to use their own durable records.

A queued refresh of an active subscription records the direct reload acknowledgement under the original refresh ID. After startup recovery commits the profile, both the refresh receipt and its original idempotency key refer to the same refresh. Recovery uses the converted configuration and the original subscription timestamp without downloading the subscription or reloading the controller again. If Server exits before the controller acknowledgement, the next lookup or submission uses the matching publication checkpoint to save the original entry as interrupted and awaiting publication recovery (`publication_pending`), with no completion time. The original key returns that entry and the write gate blocks new refreshes.

A queued activation uses its original activation ID to publish and recover the selected profile. After a restart, the original idempotency key or operation ID returns the confirmed success or failure. While the original publication is unconfirmed, its receipt stays at `publication_pending` without a completion time. Recovery does not activate again, download the subscription, or change its retrieval timestamp.

If a direct activation loses its reload acknowledgement, disk recovery can restore the last confirmed configuration while the running Mihomo process still uses the candidate. The original operation stays pending and blocks new activations. If the controller explicitly rejected the candidate and the previous configuration reloaded successfully, the original operation ID returns the saved failure.

A bulk refresh keeps its batch ID and records an operation ID for each subscription in the queue ledger. After a Server interruption, lookup or resubmission checks the original receipts for dispatched items and marks unstarted items as skipped. An unresolved item leaves the batch at `batch_pending` with no completion time. Once every dispatched item is accounted for, `batch_interrupted` reports an interrupted batch with no remaining item to reconcile. The original idempotency key returns the original batch. Recovery does not download, reload, or start skipped items.

When refreshing an inactive subscription, Server saves the operation ID, candidate digest, and retrieval time before replacing the draft. If the replacement happened before the SQLite receipt committed, recovery checks the operation marker and the complete digest in the file, then commits the original receipt and retrieval time. A missing file, mismatched content, or changed profile identity leaves the operation pending and blocks replacement or activation of the affected profile.

If replacement did not happen, Server requires both the previous draft digest and the original staged file to match before saving a cleanup decision. It removes the stage and records the original operation as not applied, preserving the previous draft and subscription timestamp. Recovery neither downloads again nor retries the replacement. If the receipt write is interrupted after cleanup, recovery continues from the saved decision. A missing stage before that decision or drift in either file leaves the operation pending.

If a direct settings update recorded successful replies from both the runtime and the host, and the host proxy policy stays the same, recovery verifies the candidate configuration and settings file and finishes the local commit. An unknown result or an independent file edit leaves the original operation pending.

After the runtime acknowledges a direct host policy change on Linux, recovery can check the Helper receipt and current proxy values by the original operation ID. When both checks pass and the candidate file still matches, recovery finishes the local settings commit. If the guard must independently maintain the persisted policy, it leaves the original operation pending so the two effects remain distinguishable.

During a pending listener change, the guard can keep the working port under the saved proxy rules when the original Helper receipt confirms application and the candidate listener is verified. If the evidence is insufficient, the saved safety policy still applies and new connections may be refused until the previous port returns. The recovery panel keeps the original operation ID and pending status.

For direct Linux settings that the guard has taken over, an operator with management permission and host elevation can confirm **Restore saved proxy policy**. The application uses a separate recovery ID and verifies the saved listener and host proxy effect. Completion records the original operation as interrupted and links the recovery ID. If the reload reply was lost, confirming the same compensation again checks the full configuration digest and both listeners. Host recovery proceeds when the saved port and log level are observed, TUN is off, and the candidate listener is closed. TUN safety duties, file drift, or insufficient listener evidence keep the original compensation pending.

Use a second management connection on a disposable VM for the first platform validation. See the skipped-test register before attempting Windows or Ubuntu recovery drills.

## Restoring a subscription definition after reinstall

A controller can export a subscription with `POST /api/v1.0/proxy/subscriptions/{subscriptionId}/backup`. Keep the returned Base64 `data` and the independent BusinessRecovery host, subject and key binding. The encrypted payload is limited to 16 KiB. It retains the subscription and profile names, HTTPS hostname and port, and download route. URL paths, query tokens, downloaded content, active configuration and past receipts are excluded.

After authenticating again, send `data`, a freshly authorized `sourceUrl` and `confirmed: true` to `POST /api/v1.0/proxy/subscriptions/restore` over a protected connection. Keep the request body out of logs. The HTTPS hostname and port must match. Embedded credentials, fragments, IP literals and loopback addresses are rejected. The download policy runs when the operator requests a refresh.

A 201 response means the subscription and inactive profile were created together. The new installation protects the supplied URL. Refresh and review the content before activation. A missing recovery key or name conflict returns 409. If the connection drops, check the subscription list before retrying.

On the desktop, choose **Back up** beside the subscription. The `subscription.rksub` file contains only the encrypted bytes. After signing in again, choose **Restore backup**, select the file (up to 16 KiB), enter a fresh HTTPS link for the original host and port, and confirm. Refresh the subscription before activating it. Cancelling, losing management permission or switching connections stops a pending confirmation.

## Removing an inactive profile record

An inactive profile still blocks a platform data purge after its subscription has been removed. In the subscriptions view, select **Remove profile** for the unlinked draft. Check the name, ID, revision and plan ID. Confirmation permanently removes that record. YAML files, services, grants and audit history are preserved. Back up any required material separately.

Review is blocked for active or referenced profiles and unresolved work. If the reply is lost, look up the original plan receipt without resubmitting. Save the receipt before purging platform data.

## Scheduled draft refresh on Linux system installations

Use the bundled Proxy module with SQLite in Production and a verified Mihomo runtime. Import or refresh a direct HTTPS subscription manually and leave its profile inactive. Use the subscription ID from `GET /api/v1.0/proxy/subscriptions`. Restored subscriptions need a fresh manual download and a new grant. The worker skips active profiles, missing drafts and system proxy downloads. It requires a DNS name and verifies TLS.

To authorize downloads including during Core downtime, atomically install a JSON array of up to four distinct subscription UUID strings at `/etc/relaxkonos/subscription-refresh.json`. Use a regular root-owned file of at most 4096 bytes with mode 0644. Keep its parents root-owned without group or other write access. Links are rejected. Exclude URLs, tokens and keys. Run `systemctl restart relaxkonos-subscription-refresh.timer` after configuration changes.

Core checks at startup and every 15 minutes. The timer first fires after five minutes and then every 15 minutes. The offline service checks the installation and module and obtains the host lock. Both workers share one claim per subscription per UTC hour. They verify grants before and after download and compare the previous draft digest under the publication lock. Only an inactive draft can be replaced. Activation remains manual.

Check `journalctl -u relaxkonos-subscription-refresh.service -u relaxkonos-server.service` for `proxy.subscription_schedule_` outcomes. Remove the grant file and wait for in-flight work to finish before uninstalling. Check the draft and receipt for changes already being committed. Recovery checks publication intent and receipt by operation ID. If evidence is insufficient, the claim remains pending and blocks further scheduled downloads for that subscription. Revoke the grant and investigate before resuming. Preserve claim records.

## Scheduled draft receipts

Before a new scheduled claim or individual removal, the server checks the subscription’s claim history. A platform purge checks all subscriptions. Only draft writers can report success. The last scheduled receipt must match the task, operation, writer, UTC hour and outcome. A manual receipt cannot reuse a scheduled operation or carry a slot. If the checks fail, retain the data until the discrepancy is resolved. See the [acceptance record](../platform/RelaxKonOS.StatelessApplications.Acceptance.md#subscription-evidence-1034).

HostGlobal 46 records the original writer and UTC hour in both the draft intent and the receipt. Manual operations explicitly use `manual` with no slot. A changed writer, moved slot or missing scheduled claim prevents settlement. Resolve pending drafts on the original version before upgrading. Migration leaves unknown ownership unresolved. Even an orphaned pending writer or slot blocks subscription removal and platform data purge. See the [acceptance record](../platform/RelaxKonOS.StatelessApplications.Acceptance.md#subscription-1029).

Starting with build 151, the scheduled draft receipt and the final slot state commit in one SQLite transaction. An applied draft completes the slot. Confirmed abandonment fails it. A manual refresh cannot reuse a scheduler operation ID. File replacement is separate from the database commit. If that commit fails after a rename, keep the original pending slot and draft intent. The next authorized worker checks the operation marker, content digest and staging file before closing the same operation. Keep unresolved evidence intact and avoid forced retries.

## Reconcile an interrupted fetch after revocation

Linux system installations record a fetch claim before downloading. Reserving a draft and promoting the claim to a writer share a SQLite transaction. If the process dies during a fetch, the next authorized check can fail the original slot without downloading again in that hour. Revoked subscriptions no longer receive scheduled checks.

With Core and the refresh timer stopped and no running worker, verify the installation and read TaskId and OperationId from the original pending mihomo.fetch.core or mihomo.fetch.offline row in p4_task_claims. Use the installed refresh service account, production environment and working directory. Run `RelaxKonOS.Server subscription-reconcile-fetch <TaskId> <OperationId>` with both hyphenated UUIDs. Keep the grant revoked. The command requires exclusive host ownership and a healthy built-in Proxy module. It never reads the source URL, downloads content or edits a draft. A unique matching pending fetch with no conflicting intent or receipt becomes Failed. A writer still requires publication reconciliation.

Exit 0 with `proxy.subscription_schedule_fetch_closed` means the slot closed. Exit 64 indicates invalid arguments, 78 covers an active grant or failed module checks, and 75 covers a busy host, mismatched or closed claim, writer or inconclusive check. Restore the previous service policy after verification.

## Confirm a published draft after revocation

On Linux system installations from build 156, follow the shutdown, identity and revocation checks above. For a pending mihomo.draft.core or mihomo.draft.offline writer, run `RelaxKonOS.Server subscription-reconcile-draft <TaskId> <OperationId>` with the original hyphenated IDs under the same service account and environment. Stop other draft edits and keep the grant revoked throughout the check.

The command checks the sole pending writer, original intent, inactive profile, operation marker, digest and absence of a staged candidate. It commits the original receipt and Completed slot together with the original retrieval time. It never reads the source URL, downloads, edits or removes configuration files or activates a draft. Success returns 0 with `proxy.subscription_schedule_draft_closed`.

Exit 64 indicates invalid arguments. Exit 78 covers an active grant or failed module checks. Exit 75 covers busy ownership, mismatched or closed operations and inconclusive evidence. If the draft changed, a staged file remains, replacement never happened or abandonment started, preserve all evidence for manual review. Do not remove staged files or edit markers to force settlement. Restore the previous service policy after checking.

The scheduled writer rechecks the grant and the subscription and profile records after validation, while holding the publication gate. It also verifies the prior draft and the operation marker and digest on the staged candidate before reserving the write. A withdrawal observed there fails the fetch without replacing the draft. Withdrawing the grant does not cancel an already admitted write.

## Scheduled draft refresh on Windows system installations

From build 161 with bundled Proxy and SQLite, Core and RelaxKonOSSubscriptionRefresh share UTC hourly claims. The LocalService worker checks after one minute and every 15 minutes thereafter. It requires exclusive ownership while Core is offline. Only explicitly authorized direct subscriptions and inactive drafts qualify. Personal installations omit the service.

Administrators can set SubscriptionRefresh as REG_SZ under 64-bit `HKLM\SOFTWARE\Policies\RelaxKonOS`. Use a JSON array of up to four distinct nonzero subscription UUIDs, at most 4096 UTF-8 bytes. Never include URLs or tokens. Only Administrators, SYSTEM and TrustedInstaller may own or write the key. Grant Core and the worker read access. Restored subscriptions require new grants. To revoke, remove the value, wait for admitted writes and verify receipts. Even an empty array blocks uninstall until the value is removed. Both readers check the key owner and permissions before and after reading. An active inbound recovery policy also blocks uninstall until recovery has been verified and the policy removed.

For offline reconciliation, revoke first and stop both services. Run the commands above with the original IDs from the installed RelaxKonOS.Server.exe as an elevated administrator. Verify the result before restoring service policy.

### Scheduled refresh diagnostics

After a slot is claimed, failed work records a stage and a fixed category in proxy diagnostics. The stages cover authorization (grant), retrieval and conversion (download), post-download checks (eligibility), validation and preparation (draft), and receipt checks (receipt). A failed slot is closed. A pending result needs reconciliation of the original operation. Unknown errors use unavailable. Diagnostics omit source URLs, raw exceptions and response bodies.
