# MySQL 8.4 native acceptance

## Offline physical cluster transfer

Run [cluster-transfer.py](cluster-transfer.py) only in two disposable private directories on separate Linux x64 machines with distinct machine IDs. Use non-root accounts, Python 3.11 or later with assertions enabled, matching MySQL 8.4 packages and the same self-contained Core under `server/`. Keep directory paths short enough for Unix sockets. Use mode 0700 on the working directories and 0600 on transferred files. The MySQL prefix must contain `sbin/mysqld`, `bin/innochecksum`, `bin/mysql` and the matching shared assets. Never point this test at a registered instance.

1. Independently verify the packages and the two hosts. On each host compute the uppercase SHA-256 of the trimmed ASCII contents of `/etc/machine-id`. The tool digest covers the concatenated contents of mysqld and innochecksum in that order.
2. In the source directory run `python3 -IBu cluster-transfer.py export <target-digest> <mysql-prefix>`. The fixture initializes a new instance, listens only on a private socket, sets a temporary admin password, creates two databases and stops the server. Require refusals for a live instance, a changed inventory, a damaged page and both link types. Retain the reported UUID, batch, inventory digest and ciphertext digest.
3. Copy `cluster.bin`, `arguments.json` and `original.id` into the target directory. Check the packet digest and each argument against the reviewed source record. Transfer the independent 32-byte `key` and the one-time test login file `admin.cnf` separately through confidential authenticated channels. Neither belongs in a log or commit. The login file is for the native startup rehearsal. The production restore command does not read it.
4. In the target directory run `python3 -IBu cluster-transfer.py restore <source-digest> <mysql-prefix>`. Verify the refusal cases including a single ciphertext character change without truncation, a missing final frame and an existing destination. Check that private settings were separated and protected. Require matching data, grants, CHECK TABLE results and a stable new UUID on both starts. Only the rehearsal rotates the test password and locks the application login.
5. Confirm that both test processes stopped and remove the private working directories including credentials and transfer material. Reverse the direction using fresh directories and a fresh batch.

### Offline container rehearsal

Use a disposable Ubuntu 24.04 image tagged `rk-stateless-local:1012-agent` with Python 3.11+, ICU, dpkg-deb and user app (UID/GID 1654). Use the same linux-x64 Server publish as the [PostgreSQL rehearsal](../PostgreSql/README.md#offline-docker-desktop-rehearsal). Prepare a dedicated build directory containing only the five packages pinned by [the test Dockerfile](cluster-fixture.Dockerfile). Check package origin and digests before building. The [1025 evidence](../../docs/platform/evidence/database-transfer-1025.txt) lists the sources and hashes.

```powershell
docker build --network none --pull=false -t rk-stateless-local:1025-my -f Tests/MySql/cluster-fixture.Dockerfile artifacts/db-1025/mysql
python -IBu Tests/PostgreSql/isolated-cluster-pair.py rk-stateless-local:1025-my artifacts/db-1025/server mysql
```

The runner creates two containers with distinct machine IDs, no network, private tmpfs data directories and no registered service. The engine, test and recovery process run as UID 1654. The fixture sends the temporary admin file and key in separate pipes, checks the encrypted archive digest, and stops the source before recovery. Require a new target UUID that remains stable across both starts. This exercises independent processes on one Docker host. Separate machines and independent secret delivery still need a separate test.

For production limits and the manual review before allowing business access, see the [operator contract](../../docs/applications/RelaxKonOS.DatabaseManager.Design.md#mysql-84-整库离线加密转交).
