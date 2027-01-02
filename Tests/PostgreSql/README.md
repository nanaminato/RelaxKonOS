# PostgreSQL bootstrap checks

Run the focused checks with:

```powershell
dotnet run --project Tests/PostgreSql/RelaxKonOS.PostgreSql.Tests.csproj
```

The suite uses the public Ubuntu 24.04 amd64 APT outputs captured on 2026-11-16. It verifies the exact artifact/dependency freeze, source and platform refusals, unknown inventory, external installation protection and initialization inputs. Fixture contents are historical evidence, not a production version catalog or trust store. Signature/download evidence and platform limits are recorded in [DB-01](../../docs/applications/RelaxKonOS.DatabaseManager.Design.md).

The native smoke test requires a **disposable** Ubuntu 24.04 container labelled `relaxkonos.task=db01`, with no mounts or published ports, and PostgreSQL 16 packages already installed. Never label an existing application container for this purpose. It creates a fixed private test instance, exercises the generated initialization arguments, performs authenticated native checks and stops the instance. The stopped data stays in the disposable container until that container is removed. Re-running against the same data is deliberately refused.

```powershell
dotnet Tests/PostgreSql/bin/Debug/net10.0/RelaxKonOS.PostgreSql.Tests.dll initialization-json > .codex-scratch/db02-init.json
python Tests/PostgreSql/native-smoke.py <disposable-container> .codex-scratch/db02-init.json
```

Credentials are generated per run, passed through stdin, kept in a mode-0600 file inside the disposable container, and never echoed. The fixture account setup is not a DB-03 implementation. Container validation does not exercise systemd, Helper authorization, the component installation ledger, interrupted installation, product credential storage or desktop UI. DB-02 adds separate product-path checks below; this older smoke does not supply their evidence.

### Physical restore storage

For all PostgreSQL tests that switch a data directory, put `/var/lib/relaxkonos` on a dedicated non-overlay filesystem inside the disposable fixture **before initialization**. An empty private tmpfs with at least 1 GiB free works for the single-cluster offline test. Use a persistent, disposable volume owned only by the fixture for restart tests. Do not share with another fixture or mount a host installation. Do not mount the data directory itself. Inspect and remove any test volumes with their fixture. OverlayFS can reject the first rename of an image directory with EXDEV, even between siblings.

## Offline backup acceptance

Use a disposable DB-02 systemd fixture only. Place the Linux self-contained test publish in `/opt/acceptance` and unpack the matching release's `payload/linux/server` and `payload/linux/privileged-helper` directly under `/opt`. Keep program files root-owned and executable. Use a fresh Server data directory, unused `db07test` user, no pre-existing Helper socket, no external mounts and no published ports. Provide the fixture marker as in DB-02. The Helper must be able to verify the PostgreSQL executable via the fixture's own `/proc`. Do not share the host PID namespace.

On Ubuntu 26.04 use these commands inside that fixture. Only the first step needs access to the distribution's signed packages.

```sh
python3 /opt/native-helper-smoke.py /opt/acceptance/RelaxKonOS.PostgreSql.Tests --major 18 --initialize-only
/opt/acceptance/RelaxKonOS.PostgreSql.Tests scheduler-native
python3 /opt/native-offline-backup-smoke.py
```

For the bidirectional handoff test use a fresh disposable root. Before initialization, create `/var/lib/relaxkonos` as root with mode 0711 as in the system installer. Run the Helper under systemd's default umask (0022). A test wrapper with umask 0077 can prevent the PostgreSQL account from traversing the parent directories created during package setup. Do not widen permissions on an existing database or on the private control directory.

Run the initialization command above. Stop the fixture cluster, reboot the same root with private networking, verify that only loopback exists and start the cluster. Run `python3 /opt/native-offline-backup-smoke.py --handoff` instead of the scheduler harness and the single-backup test. The handoff scenario needs a clean schedule. It replaces the authorized policy twice to make the next slot due without changing the clock. It checks the offline worker, Core, and the offline worker again against the instance owner, the three distinct verified manifest receipts and the original data. With Core stopped, the disposable fixture shifts the recorded executor time by one second, checks for exit 75 and unchanged claims, then restores the original timestamp before offline takeover. It also checks that replay and a Core restart do not transfer ownership. Use the single-backup test for the restore exercises below, which expect exactly one completed claim.

To test interruption after `--handoff`, reboot that same isolated fixture again with private networking. Start its cluster and run `python3 /opt/native-offline-backup-smoke.py --interrupt-after-handoff`. Do not run Python with optimization enabled. Keep the three prior receipts, the private Helper configuration and the fixture account. The script grants a fourth slot, waits for queue success while SQLite still reports Pending and terminates only the Core child it started. It requires the offline worker to settle the existing claim, then checks replay and a new Core process. This exercises a process failure after publication. It does not simulate power loss or kill PostgreSQL.

The offline test creates a disposable sample table and a grant. It starts Core and Helper, checks exclusive ownership, stops Core, grants downtime and runs the shipped backup command. With Core stopped, it inserts one synthetic earlier pending claim and then one invalid completed receipt from a replaced policy. Each must produce exit 75, leave the grant and claims unchanged and create no backup. Only the exact synthetic claim is removed after each check. The test then verifies a real backup, repeats the command and starts an independent restored cluster without TCP. It changes only the fixture's source row and privilege after backup and requires both to differ from the recovered copy. Reopened SQLite must contain exactly the Helper's operation and manifest digest. Both the release Helper and the independent trial use the backed-up main configuration, HBA and ident files, and verify the active paths via SQL. The trial also compares both trees to the receipt-bound manifest and checks the exact installed package.

For a second-root trial on Ubuntu 26.04, prepare a **second disposable DB-02 container** from a clean root before source initialization. Install the same exact PostgreSQL 18 package without a default cluster. Use separate PID namespaces and no bind mounts, persistent volumes, ports, external network or privileged mode on either container. The two-root test permits private tmpfs. Put the same marker and offline Python script on both. Keep the second root free of Server, Helper, database state and cluster configuration. Run on the Docker host with the two full container IDs. Use only trusted synthetic fixtures. This streams one unencrypted physical copy and its private manifest between local containers, never to a client or persistent host directory. The copy contains database secrets.

```sh
bash Tests/PostgreSql/native-clean-root-smoke.sh "$source_id" "$target_id"
docker exec "$source_id" python3 -I /opt/native-offline-backup-smoke.py --exercise-restore
```

The final command deliberately alters each of three backup files in turn on the disposable source, restores the original bytes after each refusal and asks Helper to replace the disposable database with the exact automatic backup. Run after completing the trials. For interrupted restore testing only, `--resume-restore` expects a disposable DB-02 clone stopped in RestoreDispatched before the first rename, with both the original and staged trees. On overlayfs it requires refusal with the same pending record. On a private tmpfs it injects source, staged and prior-tree conflicts, recovers the exact operation and checks replay and schedule revocation. This mode never moves a host installation or creates a fixture for you. Destroy both containers and their test images after testing. This does not exercise cross-install credential migration, encrypted transport or remote TLS.

## DB-02 product-path checks

The product implementation and evidence are recorded in [DB-02](../../docs/applications/RelaxKonOS.DatabaseManager.Design.md). The older `native-smoke.py` above tests initialization arguments only. The new `native-helper-smoke.py` executes the actual Helper dispatcher and durable native transaction in separate processes with real systemd and PostgreSQL.

Focused suites (also registered in `Tools/tests.json`):

```powershell
dotnet run --project Tests/Server/RelaxKonOS.Server.Tests -- --postgresql-only
dotnet run --project Tests/Client/RelaxKonOS.WindowPreviews.Tests -- --database-only
dotnet run --project Tests/Client/RelaxKonOS.WindowPreviews.Tests -- --component-installs-only
```

The first suite covers installation validation, original receipts, response loss, controller/elevation mapping and the shared coordinator/store. The desktop suite covers states, cancellation, permission/session changes, exact-body retries and three-language rendering. The component suite verifies frozen request submission through the desktop HTTP installer. These are focused tests, not a claim of a complete remote GUI deployment.

For the real native test, create a **new disposable fixture** with no bind mounts or published ports. systemd needs an isolated privileged cgroup environment. Never point this script at a production host: it installs packages and creates a test database table, and its final scenario deliberately injects an uncertain checkpoint into the fixture ledger.

```powershell
dotnet publish Tests/PostgreSql/RelaxKonOS.PostgreSql.Tests.csproj -r linux-x64 --self-contained true -o .codex-scratch/db02-linux
docker build -f Tests/PostgreSql/systemd.Dockerfile -t relaxkonos-db02-systemd:test Tests/PostgreSql
docker run --name relaxkonos-db02-test --label relaxkonos.task=db02 -d --privileged --cgroupns=private --tmpfs /run --tmpfs /run/lock relaxkonos-db02-systemd:test
docker cp .codex-scratch/db02-linux relaxkonos-db02-test:/opt/acceptance
docker cp Tests/PostgreSql/native-helper-smoke.py relaxkonos-db02-test:/opt/native-helper-smoke.py
docker exec relaxkonos-db02-test sh -c 'printf DB-02 > /etc/relaxkonos-db02-disposable; chmod +x /opt/acceptance/RelaxKonOS.PostgreSql.Tests'
docker exec relaxkonos-db02-test python3 /opt/native-helper-smoke.py /opt/acceptance/RelaxKonOS.PostgreSql.Tests
```

Expected checks include signed frozen installation, default-cluster suppression/cleanup, idempotent installation, initialized native authentication, start/stop, restart data persistence, same-key conflict, revision rejection, safe-checkpoint recovery, configuration drift, and refusal to replay an uncertain dispatch. `--existing` skips installation/initialization only and exercises a previously initialized disposable fixture. Each Helper invocation is a fresh process; checkpoint injection models uncertainty but is not an actual power-loss test.

After collecting evidence, remove only the named test container. No test credentials are used. The application credential-management workflow remains DB-03.

## DB-07D native platforms

Repeat the DB-02 fixture procedure with `--build-arg BASE_IMAGE=ubuntu:26.04` and pass `--major 18` to `native-helper-smoke.py`. For Debian use `--build-arg BASE_IMAGE=debian:13` and `--major 17`. Give each fixture its own image tag and container name. Before running the test executable, install its .NET ICU dependency inside the fixture (`libicu78` on Ubuntu or `libicu76` on Debian) from signed APT sources. The integrity checks require the full Debian package layout, so use the standard image for this fixture.

The smoke test checks that the explicit install plan resolves the package candidate separately from normal status reads. It also runs the native same-version repair, checks the verified backup and original operation receipt, and starts the service to read back the original data.

## DB-03 accounts and normal password rotation

See [DB-03 implementation and acceptance](../../docs/applications/RelaxKonOS.DatabaseManager.Design.md). After initializing a **fresh fixture using the current build** with the DB-02 product-path commands above, run:

```powershell
docker cp Tests/PostgreSql/native-accounts-smoke.py relaxkonos-db02-test:/opt/native-accounts-smoke.py
docker exec relaxkonos-db02-test python3 /opt/native-accounts-smoke.py /opt/acceptance/RelaxKonOS.PostgreSql.Tests
```

The script requires the same disposable marker and executes the real Helper through stdin. It creates uniquely named owned databases/accounts, validates existing and future privileges and cross-database denial, rotates a password while retaining an existing session, and injects a lost-response checkpoint after a real committed SQL transaction. Expected: 44 checks. It is not a physical power-loss test. Never run it against an existing application host. The server `--postgresql-only` and desktop `--database-only` suites now include DB-03 credential/authorization and account workspace checks respectively. The old DB-02 development ledger is intentionally not migrated; use a fresh disposable fixture. Remove only the verified named fixture after collecting results.

## DB-04 administrator identity recovery

See [DB-04 scope and evidence](../../docs/applications/RelaxKonOS.DatabaseManager.Design.md). Use the same fresh disposable systemd fixture, current binary and DB-02 initialization. The script intentionally breaks the fixture administrator and terminates a real Helper process; never use an existing host.

```powershell
docker cp Tests/PostgreSql/native-admin-recovery-smoke.py relaxkonos-db02-test:/opt/native-admin-recovery-smoke.py
docker exec relaxkonos-db02-test python3 /opt/native-admin-recovery-smoke.py /opt/acceptance/RelaxKonOS.PostgreSql.Tests --normal
docker exec relaxkonos-db02-test python3 /opt/native-admin-recovery-smoke.py /opt/acceptance/RelaxKonOS.PostgreSql.Tests --prepare-restart
docker restart relaxkonos-db02-test
docker exec relaxkonos-db02-test python3 /opt/native-admin-recovery-smoke.py /opt/acceptance/RelaxKonOS.PostgreSql.Tests --after-restart
```

Normal/failure checks: 17, or 24 when DB-03 accounts already exist; add one if an initial explicit start is needed. Running the DB-03 accounts smoke first additionally exercises cleanup after failed account verification. Restart checks: 11. The interruption phase checks the durable mask and closed IPv4/IPv6 listeners, and can also perform an initial explicit start. `--normal` leaves the instance running only to support following test phases; the recovery operation itself always leaves it stopped. Mask persistence and restart are real; this is not physical power-loss acceptance. The server and desktop focused suites include administrator recovery authorization and UI checks.

## DB-05 scoped remote TLS

[DB-05](../../docs/applications/RelaxKonOS.DatabaseManager.Design.md) owns the implementation boundaries and evidence. Create a fresh systemd fixture named `relaxkonos-db05` with label `relaxkonos.task=db05`, no bind mounts or public ports, current Helper binaries, and the same DB-02 initialization marker and smoke. Install `nftables openssl iproute2` **inside the fixture only**. Create two fresh client containers from `postgres:18-bookworm` with entrypoint `sleep infinity`, names `relaxkonos-db05-allowed` / `relaxkonos-db05-denied`, label `relaxkonos.task=db05-client`, no binds or port mappings. The client image creates an anonymous volume; remove it with these disposable containers.

```powershell
python Tests/PostgreSql/native-remote-smoke.py relaxkonos-db05 relaxkonos-db05-allowed relaxkonos-db05-denied --fault
```

For IPv6, create a dedicated labelled bridge `rk-db05-net` with IPv4 subnet `172.30.5.0/24` and IPv6 subnet `fd00:db05::/64`, attach only these fixtures, and run the same script with `--ipv6`. Do not reuse an existing network with other workloads. Source addresses are read from Docker inventory, not hardcoded into product code. The smoke creates owned test databases/accounts and temporary self-signed TLS material; passwords and keys stay off argv and test output. It verifies actual TLS login from one container, rejection from another, plaintext/password/name/database failures, firewall counters, guard reload, unrelated rule preservation, and session termination on close. `--fault` introduces a real private-key permission failure and resumes the original native transaction. It ends with PostgreSQL stopped. Remove only the labelled fixtures (including their anonymous volumes) and dedicated network after verification.

For a normal external host, use `Tools/postgresql-remote-probe.py` with a JSON request through stdin. See its module documentation and DB-05 for request fields and trust requirements. Server success alone is not external reachability evidence.

## DB-06 patch maintenance, backups and removal

See [DB-06 scope and evidence](../../docs/applications/RelaxKonOS.DatabaseManager.Design.md). Use a fresh labelled Ubuntu 24.04 systemd fixture with no bind mounts or published ports, the current published test executor at `/opt/acceptance`, the DB-02 marker, and the completed DB-02 native baseline. Copy `native-maintenance-smoke.py` and `native-accounts-smoke.py` to `/opt`.

```powershell
docker exec relaxkonos-db06 python3 /opt/native-maintenance-smoke.py --old-fixture
docker exec relaxkonos-db06 python3 /opt/native-accounts-smoke.py /opt/acceptance/RelaxKonOS.PostgreSql.Tests
docker exec relaxkonos-db06 python3 /opt/native-maintenance-smoke.py --update
docker exec relaxkonos-db06 python3 /opt/native-maintenance-smoke.py --prepare-restart
docker restart relaxkonos-db06
docker exec relaxkonos-db06 python3 /opt/native-maintenance-smoke.py --after-restart
docker exec relaxkonos-db06 python3 /opt/native-maintenance-smoke.py --credential-gate --lifecycle
docker exec relaxkonos-db06 python3 /opt/native-maintenance-smoke.py --failed-backup
docker exec relaxkonos-db06 python3 /opt/native-maintenance-smoke.py --path-gates --lifecycle
docker exec relaxkonos-db06 python3 /opt/native-maintenance-smoke.py --prepare-restore-restart
docker restart relaxkonos-db06
docker exec relaxkonos-db06 python3 /opt/native-maintenance-smoke.py --after-restart
```

`--old-fixture` is deliberately destructive **fixture preparation**: it removes the baseline disposable cluster, installs signed Ubuntu 16.2 packages, resets only the disposable ownership record and invokes real product initialization under 16.2. It is not a production downgrade or import API. `--update` then invokes the actual frozen 16.15 maintenance plan. `--lifecycle` corrupts the disposable executable and ultimately deletes the owned data, backups and configuration before testing explicit new initialization. Never run these scripts against a real application host. The failure phase repairs only its deliberately broken administrator offline before resuming the original transaction. Remove only the labelled fixture after collecting evidence. No physical power-loss claim is made.


## DB-07A automatic offline recovery points and retention

See [DB-07A scope and evidence](../../docs/applications/RelaxKonOS.DatabaseManager.Design.md). Create a fresh disposable fixture named `relaxkonos-db07`, labelled `relaxkonos.task=db07`, using the DB-02 systemd image, current published executor, no bind mounts and no published ports. Set the same DB-02 disposable marker and complete the native DB-02 baseline. Copy `native-backup-automation-smoke.py` and `native-accounts-smoke.py` into `/opt`. These tests stop the fixture database, inject faults, restore data and ultimately uninstall/delete the fixture instance; never use a real application host.

```powershell
docker exec relaxkonos-db07 python3 /opt/native-backup-automation-smoke.py --normal
docker exec relaxkonos-db07 python3 /opt/native-backup-automation-smoke.py --prepare-restart
docker restart relaxkonos-db07
docker exec relaxkonos-db07 python3 /opt/native-backup-automation-smoke.py --after-restart
docker exec relaxkonos-db07 python3 /opt/native-backup-automation-smoke.py --prepare-cleanup-restart
docker restart relaxkonos-db07
docker exec relaxkonos-db07 python3 /opt/native-backup-automation-smoke.py --after-cleanup-restart
docker exec relaxkonos-db07 python3 /opt/native-accounts-smoke.py /opt/acceptance/RelaxKonOS.PostgreSql.Tests
docker exec relaxkonos-db07 /opt/acceptance/RelaxKonOS.PostgreSql.Tests scheduler-native
docker exec relaxkonos-db07 python3 /opt/native-backup-automation-smoke.py --restore-automatic
docker exec relaxkonos-db07 python3 /opt/native-backup-automation-smoke.py --lifecycle
```

Wait until systemd is ready after each restart before continuing. Fault context lives in the fixture's persistent `/var/lib/relaxkonos` tree, not `/tmp`. The scheduler harness runs the actual Core background worker/coordinator/service with an in-process transport to the actual Helper; it does not exercise HTTP/PAM or a full deployed server. Run it **after** the accounts fixture so the latest automatic copy contains the current identity/grant state required by restore gates. Tests verify running-instance opt-in, retention/manual protection, same-slot receipts, persistent isolation/deletion responsibility, restored service/data and policy revocation. Inspect the task label, mounts and port mappings before removing only this disposable container. No physical power-loss claim is made.


## DB-07B explicit major migration

See [DB-07B scope and evidence](../../docs/applications/RelaxKonOS.DatabaseManager.Design.md). Publish the current test executor and create a **fresh disposable** Ubuntu 24.04 amd64 systemd container with task label `relaxkonos.task=db07b`, no bind mounts or public ports. Use the DB-02 marker and native baseline above. Install `ca-certificates` from the signed Ubuntu repository **inside the fixture** as an HTTPS prerequisite; the product does not install it through a read-only plan. Run the DB-03 accounts smoke first to include real managed roles and permissions. Copy `native-major-migration-smoke.py` to `/opt`.

Normal path on one fresh fixture:

```powershell
docker exec relaxkonos-db07b python3 /opt/native-major-migration-smoke.py --normal
docker exec relaxkonos-db07b python3 /opt/native-major-migration-smoke.py --receipt-window
docker exec relaxkonos-db07b python3 /opt/native-major-migration-smoke.py --ca-precondition
docker exec relaxkonos-db07b python3 /opt/native-major-migration-smoke.py --post-migration
```

Real interruption on a **separate fresh source fixture**, never on the already migrated instance:

```powershell
docker exec relaxkonos-db07b-interrupt python3 /opt/native-major-migration-smoke.py --prepare-restart
docker restart relaxkonos-db07b-interrupt
docker exec relaxkonos-db07b-interrupt python3 /opt/native-major-migration-smoke.py --after-restart
```

Wait for systemd readiness after restart. The script terminates the actual Helper at `MajorUpgraded`, after native copy completion and before activation; both ordinary services must remain persistently masked with closed IPv4/IPv6 TCP. Context is stored under `/var/lib/relaxkonos`. `--receipt-window` deliberately injects a verified checkpoint before receipt commit and must not be reported as a physical crash. `--post-migration` ends by uninstalling and deleting the owned fixture data, configuration, backups and schedule. `--ca-precondition` temporarily moves and restores only the fixture's CA bundle. Native initialization/copy interrupted before a completion checkpoint remains isolated and is not automatically replayed. Inspect task labels, mounts and port bindings before removing only the named disposable fixtures.


## DB-07C two managed instances

Use a fresh Ubuntu 24.04 amd64 systemd fixture named `relaxkonos-db07c` with label `relaxkonos.task=db07c`, no host mounts or published ports. Publish the current test executor and run the DB-02 native baseline above. Set `/etc/relaxkonos-db07c-disposable` to `DB-07C` and copy `native-multi-instance-smoke.py` to `/opt`. The script creates a second instance and exercises account creation and physical restore through the actual Helper.

```powershell
docker exec relaxkonos-db07c python3 /opt/native-multi-instance-smoke.py /opt/acceptance/RelaxKonOS.PostgreSql.Tests
docker restart relaxkonos-db07c
docker exec relaxkonos-db07c python3 /opt/native-multi-instance-smoke.py /opt/acceptance/RelaxKonOS.PostgreSql.Tests --after-restart
```

Wait for systemd to become ready before the last command. Verify the fixture label, mounts and port bindings before removing the container.


Run the independent secondary deletion scenario after the two-instance smoke, while the fixture still contains both clusters. It uses the real installation queue and an in-process Helper transport to verify encrypted credential cleanup, probes the primary throughout deletion and performs a real shared package repair afterward.

```powershell
docker exec relaxkonos-db07c python3 /opt/native-multi-instance-smoke.py /opt/acceptance/RelaxKonOS.PostgreSql.Tests --delete-second
```

## Portable logical transfer

Use two disposable **private** working directories on different machines. Each must contain its own self-contained Server publish under `server/`. This check runs the offline startup command only. It creates temporary PostgreSQL 18 clusters with generated passwords and only loopback listeners. Do not reuse existing clusters. Keep both directories private and remove them after stopping the fixtures. Never commit test output or transfer secrets.

1. On Linux put matching PostgreSQL 18 utilities on PATH, copy `portable-transfer.py` to the private directory and run `python3 portable-transfer.py prepare` as a regular user with Python assertions enabled. Retain its printed endpoint. The fixture stops the cluster.
2. On Windows place verified PostgreSQL 18 binaries and their supporting files in `pgsql/`. In the private directory run `pwsh -NoProfile -File ./portable-source.ps1 -Target <endpoint>`. Use the matching Windows Server publish. The script exports with a non-superuser, changes the source and stops the cluster.
3. Copy only `source/bundle.json` and `source/args` to the Linux private directory. Deliver `source/key` separately via a confidential authenticated channel. Verify the artifact SHA-256 at both ends.
4. Run `python3 portable-transfer.py receive`. Require all refusal cases, a successful restore, an independent read-only comparison with write privileges revoked, data and role checks, and a clean stop. Run `python3 portable-transfer.py verify` to restart the target, run the production read-only command against the same bundle and independently check the restored rows, roles and ownership again. Do not reuse the target after a partial run. See the [operator contract](../../docs/applications/RelaxKonOS.DatabaseManager.Design.md#异机逻辑数据转交) for production limits.

For a Linux source, replace step 2 with `python3 portable-transfer.py send <endpoint>` in a fresh private directory with the same prerequisites as step 1. For a single-machine check use one new private directory for both clusters. The source uses port 54197 and the target uses 54198. Copy the three files from `source/` into the working directory with mode 0600 before step 4. This checks two distinct cluster identities on one machine.

## Offline physical cluster transfer

Use two disposable Linux x64 machines with distinct machine IDs, the same PostgreSQL 18 package and a self-contained Server publish. This fixture creates a complete test cluster. It never needs root or an installed service. On each machine use an empty 0700 directory with no spaces, put the publish in `server/` and copy [cluster-transfer.py](cluster-transfer.py) beside it. Keep paths short enough for a Unix socket. Set PATH to the matching PostgreSQL bin directory. Enable Python assertions and leave stdout and stderr free of credentials.

1. On each machine calculate the uppercase SHA-256 of the trimmed ASCII contents of `/etc/machine-id`. Exchange the digests over an authenticated channel. Confirm the tool digest over the concatenated bytes of postgres, pg_controldata and pg_checksums in that order.
2. Run `python3 -IBu cluster-transfer.py export <target-digest>`. Require rejection of the live cluster, unknown files, a corrupt page, missing checkpoint WAL and both link types. Record the cluster system identifier, batch, control digest and encrypted artifact digest.
3. Deliver `cluster.bin` and `arguments.json` to the private directory on the other machine. Confirm all six arguments against the source record, including the independent transfer key fingerprint, and check the artifact hash. Supply the 32-byte `key` separately as mode 0600. Use a new directory for each attempt.
4. Run `python3 -IBu cluster-transfer.py restore <source-digest>`. Require all refusal cases and both successful private starts. Compare both reported system identifiers with the source. The rehearsal uses a fresh local peer map and disables the original application login. It checks both databases, object ownership, memberships, sequence values, references, grants, views, indexes and data after restart. The fixture loads the test packet into memory to inject faults. The production command streams it.
5. Confirm both servers have stopped and remove the private fixture directories, including keys and recovered data. See the [operator contract](../../docs/applications/RelaxKonOS.DatabaseManager.Design.md#整个-postgresql-18-实例的离线加密转交) before handling any real backup.

### Offline Docker Desktop rehearsal

Run these commands in PowerShell from the repository root with the two base images already cached and the local Docker Desktop Linux context selected. The build uses stdin as its context. The test mounts only the self-contained server directory and one test script read-only. Each container has a fresh machine ID, isolated temporary storage and no network. It runs the database and transfer command as UID 999. The host passes each file through a separate pipe, compares encrypted bundle hashes, stops the sender before recovery, and stops the recipient on exit. The Docker host controls both ends. This rehearsal does not establish independent custody or physical host separation.

```powershell
dotnet publish RelaxKonOS.Server/RelaxKonOS.Server.csproj -c Release -r linux-x64 --self-contained true -o artifacts/db-1025/server
Get-Content Tests/PostgreSql/cluster-fixture.Dockerfile -Raw | docker build --network none --pull=false -t rk-stateless-local:1025-pg -
python -IBu Tests/PostgreSql/isolated-cluster-pair.py rk-stateless-local:1025-pg artifacts/db-1025/server logical
python -IBu Tests/PostgreSql/isolated-cluster-pair.py rk-stateless-local:1025-pg artifacts/db-1025/server physical
```

For physical recovery, require rejection after a same-length edit, a byte-identical replacement, a permission change and a new unexpected file in staging. The fixture waits to send EOF until after the change. Each refusal must leave no published directory or staging tree. Require both successful restarts with the original system identifier. For logical transfer require read-only verification after restart, unchanged target ownership, no imported source role and 1,027 rows.

## Native discovery with a fresh platform identity

Use [the private system boot](../Server/run-database-systemd-linux.sh) on an Ubuntu amd64 acceptance host with systemd-nspawn. This fixture checks the bundled database module through the released Core and Helper. It does not register or adopt an external instance.

Prepare a disposable Ubuntu 24.04 amd64 debootstrap root named `base` under a root-owned 0700 directory matching `/var/tmp/rk-db-noble-*/`. Use the Ubuntu archive keyring, Noble main and the updates and security pockets. Include systemd-sysv, dbus, python3, libicu74, libkrb5-3, openssl, libpam-modules, ca-certificates, procps, postgresql-16, mysql-server-core-8.0 and mysql-client-core-8.0. Prevent service starts during creation with a private `policy-rc.d` returning 101. Leave the root offline without mounts, platform files or production data. Reserve UIDs 1100 to 1102 for the fixture.

Run as root with the extracted release and the private root. Use the release directory containing both `server/` and `privileged-helper/`.

```sh
bash Tests/Server/run-database-systemd-linux.sh "$nspawn" "$release/payload/linux" "$private/base"
```

The runner copies the root, starts it without a host network and removes the copy after shutdown. The three-argument run uses no host data mounts. For a Windows desktop check, pass a fourth argument pointing to an empty SSH-operator-owned mode 0700 directory matching `/var/tmp/rk-nginx-clients.XXXXXXXX`. Only this temporary directory is mounted for the optional client. While the runner waits, use [the SSH test driver](../Server/drive_nginx_handoff.py) with `exercise(ssh, directory, desktop_exe, None, None, database=True)` after the private login file is ready. Remove the temporary directory after both sides finish. The desktop check uses the real login, SDK and view model with a test app grant. It checks that revocation clears the results. PostgreSQL and MySQL initially use local sockets. The profile checks enable TLS on private loopback and supply a disposable CA to the test Core. A loopback HTTP endpoint serves only the signed CRL for this test CA. Read [the SQL and control-state checks](../Server/database-systemd-live.py) alongside the generated PASS lines. The final marker is `PASS systemd database acceptance`. A successful run verifies four native processes and distinct SQL rows before, during and after platform replacement. The native clients check the data. The Core independently tests sealed read-only profiles and lists tables via Npgsql and MySqlConnector. The fixture exercises missing and tampered keys, wrong credentials and server identifiers, foreign users, untrusted certificates and a second cluster taking over the same PostgreSQL port. Do not reuse its credentials, service units or trust root.

For a paired desktop and Android check, run the [database client driver](../Server/drive_nginx_handoff.py) with `exercise(ssh, private_directory, desktop_exe, adb, emulator_serial, database=True)` while the optional client directory is mounted. Use a dedicated Android emulator with the isolated review app and its instrumentation APK installed. The same driver accepts `None, None` for the last two positional arguments for a desktop-only check. Both clients must finish before the host checks the original SQL data. No database password is sent to either client. See the [mobile verification requirements](../../Client/RelaxKonOS.Client.Android/docs/development/Verification.md#数据库只读观察).

### Signed database ModuleHost lifecycle on a private Linux system

Use the same release, a root that also has `sudo`, and a fresh private input directory. Use the database publish output adjacent to the Server ZIP for the initial version. Build the next release from the same checkout with a distinct assembly version. The last input is the repository's intentionally unhealthy test entry. Keep all three outside the installed version directories.

```sh
mkdir -m 700 "$private/modules"
cp -R "$database_publish" "$private/modules/1.0.0"
dotnet publish ServerModules/RelaxKonOS.ServerModule.DatabaseObservation -c Release -r linux-x64 --self-contained false -p:Version=1.0.1 -o "$private/modules/1.0.1"
dotnet publish Tests/ServerModules/HostFixture -c Release -r linux-x64 --self-contained false -p:Version=1.0.2 -o "$private/modules/1.0.2"
cp "$database_publish/RelaxKonOS.Protocol.dll" "$private/modules/1.0.2/"
cp deployment/linux/install-relaxkonos-module-host.sh "$private/modules/"
git rev-parse HEAD > "$private/modules/source-commit"
bash Tests/Server/run-database-systemd-linux.sh --modules "$private/modules" "$nspawn" "$release/payload/linux" "$private/base"
```

[The private boot](../Server/database-module-live.py) creates a temporary signing key, authorizes only the database module in the test source and removes the key after signing. The test source exercises the official-provider policy inside the disposable root only. Production trust is unchanged. The fixture checks HTTP uploads, plans, exact receipts, startup adoption, explicit stop and restart, concurrent reads during online updates, stale references, and catalog reads after a health-check rollback. It keeps Core and Helper running throughout the online operations. It then restarts Core and Helper, checks the active package and all persisted receipts, revokes trust for the active digest, and verifies that regranting trust requires a new generation and a fresh SQL test. Supply the optional SSH client directory after the three positional arguments to exercise desktop reads against the restored module. Never install the unhealthy fixture on an operational host.

### Linux personal installation with native SQL

Use the same disposable Ubuntu root with curl, the normal PAM login stack and the complete unpacked Linux release. Keep the bundled launcher executable.

```sh
bash Tests/Server/run-database-systemd-linux.sh --personal "$nspawn" "$release/payload/linux" "$private/base"
```

[The personal test](../Server/database-user-live.py) starts after the System Mode SQL checks, in the same private boot. It stops both Core and Helper, starts systemd user sessions for PAM and runs the shipped installer under a fresh account outside the sudo group. It uses separate XDG directories, disables Guardian and verifies the process owner and installation path on each login. Append the optional SSH client directory to exercise the Windows desktop against the first personal installation.

The test harness supplies the sealed database settings in the Server environment on every start, including after both kinds of removal. Retaining data preserves the installation, user, workspace and access to both catalogs after a new connection test. Deleting data changes the installation and login scope. The previous bearer token, encrypted profile bindings and connection can no longer authorize access. Explicitly sealing new profiles restores access. The three uninstall receipts and four original SQL processes and marker rows are checked independently. This run does not require an installed system Helper for personal mode or a persistent database service on the host.

### Linux System Mode release with running databases

Use the same disposable Ubuntu root and unpacked release as for User Mode, with `sudo`, `visudo` and `curl` installed. Only run inside the private fixture. The optional fourth argument supports the same paired client check.

```bash
bash Tests/Server/run-database-systemd-linux.sh --system-install "$nspawn" "$release/payload/linux" "$private/base"
```

[The system test](../Server/database-install-live.py) stops the preliminary fixture Core and Helper and withdraws their test PAM and IPC configuration. It runs the bundle installer with loopback HTTP, restricted file access and Guardian disabled. It checks the installed service identity, Helper status, both TLS catalogs and the uninstaller receipts. Each removal must leave both PostgreSQL and both MySQL processes and their original SQL rows in place.

The test operator explicitly supplies a temporary trust anchor and encrypted observation profiles to the installed service, resubmitting those settings after each installation. A retained installation must reopen the catalogs with fresh connections. A clean installation must reject the old bearer token and connection, show only unbound native services and require new grants. This does not test automatic restoration of operator configuration.

### Windows system service and PostgreSQL 18.7

Use an isolated Windows 11 test machine with PowerShell 7.4 or newer, no existing PostgreSQL, MySQL or MariaDB services, and a fresh Windows System Mode installation at the default paths. Use a loopback listener without TLS for the platform fixture. Both database tests use TLS for SQL connections. Keep the extracted matching Server bundle and [the PostgreSQL Windows binaries ZIP](https://get.enterprisedb.com/postgresql/postgresql-18.7-1-windows-x64-binaries.zip) outside both installation roots. The test checks the ZIP against SHA-256 `ead0bbc27fb678fa24dcf86b738981323042abd073c744103bf7f3aed23f9a33` before extracting its tools.

**This deletes all data in the selected test installation and installs a new instance.** Run in an elevated shell using the installation ID you verified for this disposable installation.

```powershell
$test = @{
    ExpectedInstallationId = $expectedId
    BundlePath = $bundle
    ConfirmDatabasePurgeAndReinstall = $true
    ConfirmMachineChanges = $true
    PostgreSqlArchive = $archive
}
& ./Tests/Deployment/WindowsSmbServiceAcceptance.ps1 @test
```

The [PostgreSQL fixture](../Deployment/WindowsPostgreSqlLive.ps1) creates a private loopback-only PostgreSQL service and a temporary ordinary Windows login. A one-shot task runs the installed sealing command as LocalService. It receives private input through redirected stdin. The fixture configures the service environment with the encrypted profile and later supplies a temporary certificate through `PGSSLROOTCERT`. It checks that the untrusted connection fails, that only the authorized table appears, and that the original database service, postmaster and marker row survive removal. It resubmits the old settings and connection after reinstall, then seals a new profile under the new login scope. No trust anchor is installed globally.

### Windows system service and MySQL 8.4.13.1

Use the same isolated Windows setup with the [official MySQL Windows ZIP](https://cdn.mysql.com/Downloads/MySQL-8.4/mysql-8.4.13.1-winx64.zip). Verify its [detached signature](https://cdn.mysql.com/Downloads/MySQL-8.4/mysql-8.4.13.1-winx64.zip.asc) with the [MySQL release key](https://repo.mysql.com/RPM-GPG-KEY-mysql-2025) `BCA43417C3B485DD128EC6D4B7B3B788A8D3785C`. The script enforces SHA-256 `b96b13299bd0e74deaf543ae77d7aea5dac57bfae24ae30902d8899912a43382`. In the example above, replace the archive entry with `MySqlArchive = $mysqlZip`. Supply only one engine per run.

The [MySQL fixture](../Deployment/WindowsMySqlLive.ps1) creates a private loopback service, requires TLS and checks the server UUID, PID and a marker row separately from the [platform checks](../Deployment/WindowsDatabaseLive.ps1). Only the sample table is granted to the reader. After checking refusal without trust, the test configures the temporary self-signed server certificate only for this MySQL profile using `DatabaseObservation__Profiles__0__MySqlCaFile`. The driver must still verify the host. The fixture does not change any Windows trust store. Do not use a shared Windows host.

Omit both archive options for the separate disabled-service test. Use a fresh installation for each run. After the test account is removed, use the official uninstaller with the current installation ID to clear the remaining test installation before another trial. Releases through the 285 test bundle can fail startup and block removal after deleting a test identity. See the [289 account isolation tests](../../docs/platform/RelaxKonOS.StatelessApplications.Acceptance.md#identity-review-289) for the host-bound restart and recovery checks. On failure check the installation state, the service environment and the disposable test service before retrying. Do not reuse an operational account database.

## Offline admission

Run from the repository root in PowerShell with a published Server payload and
a cached Linux image containing Python 3 and the Server native dependencies.
The test uses an empty private working directory. It starts no system services
and needs no database credentials.

```powershell
$server=(Get-Item artifacts/stateless-db-linux-1027/*-server/payload/linux/server).FullName
$test=(Resolve-Path Tests/PostgreSql/offline-admission.py).Path
docker run --rm --network none --pull never --user 1654:1654 --tmpfs /fixture:rw,exec,nosuid,nodev,mode=0700,uid=1654,gid=1654,size=900m -w /fixture -v "${server}:/candidate:ro" -v "${test}:/test.py:ro" --entrypoint python3 rk-stateless-local:1012-agent -IBu /test.py /candidate
```

Run `dotnet Tests/Server/RelaxKonOS.Server.Tests/bin/Debug/net10.0/RelaxKonOS.Server.Tests.dll --postgresql-process-only` after building the test project to exercise separate processes against a temporary SQLite ledger. The test uses the production reservation code and injects a failed settlement. It does not start PostgreSQL or issue Helper commands.

The one-shot PostgreSQL worker must skip a held lock and a disabled module,
reject incomplete ownership, startup or storage, and report an unavailable
Helper without creating tables. Malformed worker and maintenance invocations
must return 64. Use native-offline-backup-smoke.py for the installed timer.
