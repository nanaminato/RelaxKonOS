using Microsoft.Data.Sqlite;
using RelaxKonOS.Server.ApplicationDeployments;

namespace RelaxKonOS.Server.Storage.Sqlite;

/// <summary>Versioned host-global schema migrations. These tables intentionally do not use the
/// user/workspace DbContext: certificates and web servers are machine resources, not tenants.</summary>
internal static class HostGlobalMigrationRunner
{
    internal const int LatestVersion = 47;

    public static async Task MigrateAsync(string connectionString, CancellationToken cancellationToken,
        string[]? deploymentRoots = null, string? certificateRoot = null, string? composeRoot = null, string? nginxRoot = null,
        string? gitBuildRoot = null)
    {
        await using var connection = new SqliteConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var transaction = connection.BeginTransaction();
        await ExecuteAsync(connection, transaction, """
            CREATE TABLE IF NOT EXISTS relaxkonos_host_schema_migrations (
                version INTEGER NOT NULL PRIMARY KEY,
                applied_at TEXT NOT NULL
            );
            """, cancellationToken);
        if (!await IsAppliedAsync(connection, transaction, 1, cancellationToken))
        {
            await ExecuteAsync(connection, transaction, """
                CREATE TABLE certificate_operations (
                    operation_id TEXT NOT NULL PRIMARY KEY,
                    idempotency_key TEXT NOT NULL UNIQUE,
                    certificate_id TEXT NULL,
                    kind TEXT NOT NULL,
                    state TEXT NOT NULL,
                    stage TEXT NOT NULL,
                    problem_code TEXT NOT NULL,
                    started_at TEXT NULL,
                    completed_at TEXT NULL
                );
                CREATE INDEX ix_certificate_operations_certificate_id ON certificate_operations(certificate_id);
                CREATE TABLE certificate_records (
                    certificate_id TEXT NOT NULL PRIMARY KEY,
                    primary_domain TEXT NOT NULL UNIQUE,
                    domains_json TEXT NOT NULL,
                    challenge_type TEXT NOT NULL,
                    key_algorithm TEXT NULL,
                    issuer TEXT NULL,
                    serial_number TEXT NULL,
                    thumbprint TEXT NULL,
                    not_before TEXT NULL,
                    not_after TEXT NULL,
                    current_version TEXT NULL,
                    previous_version TEXT NULL,
                    status TEXT NOT NULL,
                    revision INTEGER NOT NULL,
                    created_at TEXT NOT NULL,
                    updated_at TEXT NOT NULL
                    ,contact_email TEXT NULL,
                    renewal_window_start TEXT NULL,
                    renewal_window_end TEXT NULL
                );
                CREATE TABLE acme_account_records (
                    account_id TEXT NOT NULL PRIMARY KEY,
                    directory_url TEXT NOT NULL UNIQUE,
                    account_url TEXT NULL,
                    contact_email TEXT NOT NULL,
                    key_reference TEXT NOT NULL,
                    revision INTEGER NOT NULL,
                    created_at TEXT NOT NULL,
                    updated_at TEXT NOT NULL
                );
                CREATE TABLE certificate_deployment_records (
                    deployment_id TEXT NOT NULL PRIMARY KEY,
                    certificate_id TEXT NOT NULL,
                    target_type TEXT NOT NULL,
                    target_name TEXT NOT NULL,
                    current_version TEXT NULL,
                    last_successful_version TEXT NULL,
                    last_health_check_at TEXT NULL,
                    problem_code TEXT NULL,
                    revision INTEGER NOT NULL,
                    created_at TEXT NOT NULL,
                    updated_at TEXT NOT NULL,
                    UNIQUE(certificate_id, target_type, target_name)
                );
                CREATE TABLE certificate_renewal_attempts (
                    attempt_id TEXT NOT NULL PRIMARY KEY,
                    certificate_id TEXT NOT NULL,
                    operation_id TEXT NULL,
                    started_at TEXT NOT NULL,
                    completed_at TEXT NULL,
                    problem_code TEXT NULL,
                    retry_after TEXT NULL
                );
                CREATE INDEX ix_certificate_renewal_attempts_certificate_id ON certificate_renewal_attempts(certificate_id);
                CREATE TABLE certificate_audit_entries (
                    audit_id TEXT NOT NULL PRIMARY KEY,
                    operation_id TEXT NULL,
                    certificate_id TEXT NULL,
                    actor TEXT NULL,
                    action TEXT NOT NULL,
                    result TEXT NOT NULL,
                    problem_code TEXT NULL,
                    created_at TEXT NOT NULL
                );
                CREATE TABLE webserver_instances (
                    instance_id TEXT NOT NULL PRIMARY KEY,
                    provider_id TEXT NOT NULL,
                    management_mode TEXT NOT NULL,
                    executable_path TEXT NOT NULL,
                    configuration_path TEXT NULL,
                    detected_at TEXT NOT NULL,
                    revision INTEGER NOT NULL
                );
                CREATE TABLE webserver_sites (
                    site_id TEXT NOT NULL PRIMARY KEY,
                    instance_id TEXT NOT NULL,
                    normalized_domain TEXT NOT NULL,
                    ownership TEXT NOT NULL,
                    revision INTEGER NOT NULL,
                    created_at TEXT NOT NULL,
                    updated_at TEXT NOT NULL,
                    UNIQUE(instance_id, normalized_domain)
                );
                CREATE TABLE webserver_config_snapshots (
                    snapshot_id TEXT NOT NULL PRIMARY KEY,
                    instance_id TEXT NOT NULL,
                    content_hash TEXT NOT NULL,
                    external_modified INTEGER NOT NULL,
                    recoverable INTEGER NOT NULL,
                    created_at TEXT NOT NULL
                );
                CREATE TABLE webserver_operations (
                    operation_id TEXT NOT NULL PRIMARY KEY,
                    idempotency_key TEXT NOT NULL UNIQUE,
                    instance_id TEXT NOT NULL,
                    kind TEXT NOT NULL,
                    state TEXT NOT NULL,
                    stage TEXT NOT NULL,
                    problem_code TEXT NOT NULL,
                    snapshot_id TEXT NULL,
                    started_at TEXT NULL,
                    completed_at TEXT NULL
                );
                CREATE INDEX ix_webserver_operations_instance_id ON webserver_operations(instance_id);
                INSERT INTO relaxkonos_host_schema_migrations(version, applied_at) VALUES (1, CURRENT_TIMESTAMP);
                """, cancellationToken);
        }
        if (!await IsAppliedAsync(connection, transaction, 2, cancellationToken))
        {
            if (!await HasColumnAsync(connection, transaction, "certificate_records", "contact_email", cancellationToken))
                await ExecuteAsync(connection, transaction, "ALTER TABLE certificate_records ADD COLUMN contact_email TEXT NULL;", cancellationToken);
            await ExecuteAsync(connection, transaction,
                "INSERT INTO relaxkonos_host_schema_migrations(version, applied_at) VALUES (2, CURRENT_TIMESTAMP);", cancellationToken);
        }
        if (!await IsAppliedAsync(connection, transaction, 3, cancellationToken))
        {
            await ExecuteAsync(connection, transaction, """
                CREATE TABLE webserver_audit_entries (
                    audit_id TEXT NOT NULL PRIMARY KEY,
                    operation_id TEXT NULL,
                    instance_id TEXT NULL,
                    actor TEXT NULL,
                    action TEXT NOT NULL,
                    result TEXT NOT NULL,
                    problem_code TEXT NULL,
                    created_at TEXT NOT NULL
                );
                INSERT INTO relaxkonos_host_schema_migrations(version, applied_at) VALUES (3, CURRENT_TIMESTAMP);
                """, cancellationToken);
        }
        if (!await IsAppliedAsync(connection, transaction, 4, cancellationToken))
        {
            if (!await HasColumnAsync(connection, transaction, "certificate_records", "renewal_window_start", cancellationToken))
                await ExecuteAsync(connection, transaction, "ALTER TABLE certificate_records ADD COLUMN renewal_window_start TEXT NULL;", cancellationToken);
            if (!await HasColumnAsync(connection, transaction, "certificate_records", "renewal_window_end", cancellationToken))
                await ExecuteAsync(connection, transaction, "ALTER TABLE certificate_records ADD COLUMN renewal_window_end TEXT NULL;", cancellationToken);
            await ExecuteAsync(connection, transaction,
                "INSERT INTO relaxkonos_host_schema_migrations(version, applied_at) VALUES (4, CURRENT_TIMESTAMP);", cancellationToken);
        }
        if (!await IsAppliedAsync(connection, transaction, 5, cancellationToken))
        {
            if (!await HasColumnAsync(connection, transaction, "certificate_records", "key_algorithm", cancellationToken))
                await ExecuteAsync(connection, transaction, "ALTER TABLE certificate_records ADD COLUMN key_algorithm TEXT NULL;", cancellationToken);
            await ExecuteAsync(connection, transaction,
                "INSERT INTO relaxkonos_host_schema_migrations(version, applied_at) VALUES (5, CURRENT_TIMESTAMP);", cancellationToken);
        }
        if (!await IsAppliedAsync(connection, transaction, 6, cancellationToken))
        {
            if (!await HasColumnAsync(connection, transaction, "certificate_records", "last_renewal_at", cancellationToken))
                await ExecuteAsync(connection, transaction, "ALTER TABLE certificate_records ADD COLUMN last_renewal_at TEXT NULL;", cancellationToken);
            if (!await HasColumnAsync(connection, transaction, "certificate_records", "last_renewal_problem_code", cancellationToken))
                await ExecuteAsync(connection, transaction, "ALTER TABLE certificate_records ADD COLUMN last_renewal_problem_code TEXT NULL;", cancellationToken);
            await ExecuteAsync(connection, transaction,
                "INSERT INTO relaxkonos_host_schema_migrations(version, applied_at) VALUES (6, CURRENT_TIMESTAMP);", cancellationToken);
        }
        if (!await IsAppliedAsync(connection, transaction, 7, cancellationToken))
        {
            if (!await HasColumnAsync(connection, transaction, "certificate_records", "kind", cancellationToken))
                await ExecuteAsync(connection, transaction, "ALTER TABLE certificate_records ADD COLUMN kind TEXT NULL;", cancellationToken);
            if (!await HasColumnAsync(connection, transaction, "certificate_records", "fingerprint_sha256", cancellationToken))
                await ExecuteAsync(connection, transaction, "ALTER TABLE certificate_records ADD COLUMN fingerprint_sha256 TEXT NULL;", cancellationToken);
            await ExecuteAsync(connection, transaction,
                "INSERT INTO relaxkonos_host_schema_migrations(version, applied_at) VALUES (7, CURRENT_TIMESTAMP);", cancellationToken);
        }
        if (!await IsAppliedAsync(connection, transaction, 8, cancellationToken))
        {
            await ExecuteAsync(connection, transaction, """
                CREATE TABLE proxy_profiles (
                    profile_id TEXT NOT NULL PRIMARY KEY,
                    name TEXT NOT NULL UNIQUE,
                    engine_id TEXT NOT NULL,
                    is_active INTEGER NOT NULL,
                    revision INTEGER NOT NULL,
                    created_at TEXT NOT NULL,
                    updated_at TEXT NOT NULL
                );
                CREATE UNIQUE INDEX ix_proxy_profiles_active ON proxy_profiles(is_active) WHERE is_active = 1;
                CREATE TABLE proxy_configuration_audits (
                    audit_id TEXT NOT NULL PRIMARY KEY,
                    profile_id TEXT NULL,
                    action TEXT NOT NULL,
                    result TEXT NOT NULL,
                    problem_code TEXT NULL,
                    created_at TEXT NOT NULL
                );
                INSERT INTO relaxkonos_host_schema_migrations(version, applied_at) VALUES (8, CURRENT_TIMESTAMP);
                """, cancellationToken);
        }
        if (!await IsAppliedAsync(connection, transaction, 9, cancellationToken))
        {
            await ExecuteAsync(connection, transaction, """
                CREATE TABLE proxy_subscriptions (
                    subscription_id TEXT NOT NULL PRIMARY KEY,
                    name TEXT NOT NULL UNIQUE,
                    profile_id TEXT NOT NULL UNIQUE,
                    protected_url TEXT NOT NULL,
                    last_updated_at TEXT NULL,
                    created_at TEXT NOT NULL,
                    updated_at TEXT NOT NULL
                );
                CREATE INDEX ix_proxy_subscriptions_profile_id ON proxy_subscriptions(profile_id);
                INSERT INTO relaxkonos_host_schema_migrations(version, applied_at) VALUES (9, CURRENT_TIMESTAMP);
                """, cancellationToken);
        }
        if (!await IsAppliedAsync(connection, transaction, 10, cancellationToken))
        {
            if (!await HasColumnAsync(connection, transaction, "proxy_subscriptions", "download_route", cancellationToken))
                await ExecuteAsync(connection, transaction, "ALTER TABLE proxy_subscriptions ADD COLUMN download_route INTEGER NOT NULL DEFAULT 0;", cancellationToken);
            await ExecuteAsync(connection, transaction,
                "INSERT INTO relaxkonos_host_schema_migrations(version, applied_at) VALUES (10, CURRENT_TIMESTAMP);", cancellationToken);
        }
        if (!await IsAppliedAsync(connection, transaction, 11, cancellationToken))
        {
            await ExecuteAsync(connection, transaction, """
                CREATE TABLE smb_windows_ownership_ledger (
                    share_id TEXT NOT NULL PRIMARY KEY,
                    share_name TEXT NOT NULL,
                    path_hash TEXT NOT NULL,
                    snapshot_hash TEXT NOT NULL,
                    reconciliation_required INTEGER NOT NULL,
                    updated_at TEXT NOT NULL
                );
                INSERT INTO relaxkonos_host_schema_migrations(version, applied_at) VALUES (11, CURRENT_TIMESTAMP);
                """, cancellationToken);
        }
        if (!await IsAppliedAsync(connection, transaction, 12, cancellationToken))
        {
            await ExecuteAsync(connection, transaction, """
                CREATE TABLE smb_audit_entries (
                    audit_id TEXT NOT NULL PRIMARY KEY,
                    operation_id TEXT NOT NULL,
                    actor TEXT NULL,
                    token_reference TEXT NULL,
                    action TEXT NOT NULL,
                    resource_hash TEXT NOT NULL,
                    succeeded INTEGER NOT NULL,
                    problem_code TEXT NULL,
                    helper_protocol_version TEXT NOT NULL,
                    created_at TEXT NOT NULL
                );
                CREATE INDEX ix_smb_audit_entries_created_at ON smb_audit_entries(created_at);
                INSERT INTO relaxkonos_host_schema_migrations(version, applied_at) VALUES (12, CURRENT_TIMESTAMP);
                """, cancellationToken);
        }
        if (!await IsAppliedAsync(connection, transaction, 13, cancellationToken))
        {
            await ExecuteAsync(connection, transaction, """
                CREATE TABLE smb_windows_server_security_ledger (
                    ledger_id INTEGER NOT NULL PRIMARY KEY CHECK(ledger_id = 1),
                    snapshot_hash TEXT NOT NULL,
                    reconciliation_required INTEGER NOT NULL,
                    updated_at TEXT NOT NULL
                );
                INSERT INTO relaxkonos_host_schema_migrations(version, applied_at) VALUES (13, CURRENT_TIMESTAMP);
                """, cancellationToken);
        }
        if (!await IsAppliedAsync(connection, transaction, 14, cancellationToken))
        {
            // Host-global Docker proxy preference. It holds exactly one row so an operator cannot
            // end up with two competing daemon proxy configurations.
            await ExecuteAsync(connection, transaction, """
                CREATE TABLE docker_proxy_settings (
                    settings_id INTEGER NOT NULL PRIMARY KEY CHECK(settings_id = 1),
                    enabled INTEGER NOT NULL,
                    source TEXT NOT NULL,
                    http_proxy TEXT NOT NULL,
                    https_proxy TEXT NOT NULL,
                    no_proxy TEXT NOT NULL,
                    apply_to_engine INTEGER NOT NULL,
                    apply_to_build INTEGER NOT NULL,
                    engine_applied INTEGER NOT NULL,
                    engine_problem_code TEXT NOT NULL,
                    updated_at TEXT NOT NULL,
                    updated_by TEXT NOT NULL
                );
                INSERT INTO relaxkonos_host_schema_migrations(version, applied_at) VALUES (14, CURRENT_TIMESTAMP);
            """, cancellationToken);
        }
        if (!await IsAppliedAsync(connection, transaction, 15, cancellationToken))
        {
            // Targets are deliberately grouped so release downloads and Docker Hub tag lookups
            // can use the shared outbound proxy without changing the Docker daemon itself.
            await ExecuteAsync(connection, transaction, """
                ALTER TABLE docker_proxy_settings ADD COLUMN apply_to_image_tags INTEGER NOT NULL DEFAULT 0;
                ALTER TABLE docker_proxy_settings ADD COLUMN apply_to_runtime_downloads INTEGER NOT NULL DEFAULT 0;
                INSERT INTO relaxkonos_host_schema_migrations(version, applied_at) VALUES (15, CURRENT_TIMESTAMP);
                """, cancellationToken);
        }
        if (!await IsAppliedAsync(connection, transaction, 16, cancellationToken))
        {
            await ExecuteAsync(connection, transaction, """
                CREATE TABLE proxy_profile_publication (
                    selection_id INTEGER NOT NULL PRIMARY KEY CHECK(selection_id = 1),
                    operation_id TEXT NOT NULL,
                    profile_id TEXT NOT NULL,
                    expected_revision INTEGER NOT NULL,
                    committed_revision INTEGER NOT NULL,
                    configuration_identity TEXT NOT NULL,
                    selection_hash TEXT NOT NULL
                );
                INSERT INTO relaxkonos_host_schema_migrations(version, applied_at) VALUES (16, CURRENT_TIMESTAMP);
                """, cancellationToken);
        }
        if (!await IsAppliedAsync(connection, transaction, 17, cancellationToken))
        {
            await ExecuteAsync(connection, transaction, """
                CREATE TABLE webserver_current_nginx (
                    selection_id INTEGER NOT NULL PRIMARY KEY CHECK(selection_id = 1),
                    instance_id TEXT NOT NULL
                );
                INSERT INTO relaxkonos_host_schema_migrations(version, applied_at) VALUES (17, CURRENT_TIMESTAMP);
                """, cancellationToken);
        }
        if (!await IsAppliedAsync(connection, transaction, 18, cancellationToken))
        {
            await ExecuteAsync(connection, transaction, """
                ALTER TABLE proxy_subscriptions ADD COLUMN last_draft_refresh_operation_id TEXT NULL;
                INSERT INTO relaxkonos_host_schema_migrations(version, applied_at) VALUES (18, CURRENT_TIMESTAMP);
                """, cancellationToken);
        }
        if (!await IsAppliedAsync(connection, transaction, 19, cancellationToken))
        {
            await ExecuteAsync(connection, transaction, """
                ALTER TABLE proxy_subscriptions ADD COLUMN pending_draft_operation_id TEXT NULL;
                ALTER TABLE proxy_subscriptions ADD COLUMN pending_draft_identity TEXT NULL;
                ALTER TABLE proxy_subscriptions ADD COLUMN pending_draft_retrieved_at TEXT NULL;
                INSERT INTO relaxkonos_host_schema_migrations(version, applied_at) VALUES (19, CURRENT_TIMESTAMP);
                """, cancellationToken);
        }
        if (!await IsAppliedAsync(connection, transaction, 20, cancellationToken))
        {
            await ExecuteAsync(connection, transaction, """
                ALTER TABLE proxy_subscriptions ADD COLUMN pending_draft_previous_identity TEXT NULL;
                ALTER TABLE proxy_subscriptions ADD COLUMN pending_draft_abandoning INTEGER NOT NULL DEFAULT 0;
                ALTER TABLE proxy_subscriptions ADD COLUMN last_draft_not_applied_at TEXT NULL;
                INSERT INTO relaxkonos_host_schema_migrations(version, applied_at) VALUES (20, CURRENT_TIMESTAMP);
                """, cancellationToken);
        }
        if (!await IsAppliedAsync(connection, transaction, 21, cancellationToken))
        {
            await ExecuteAsync(connection, transaction, """
                ALTER TABLE certificate_deployment_records ADD COLUMN renewal_operation_id TEXT NULL;
                ALTER TABLE certificate_deployment_records ADD COLUMN webserver_operation_id TEXT NULL;
                INSERT INTO relaxkonos_host_schema_migrations(version, applied_at) VALUES (21, CURRENT_TIMESTAMP);
                """, cancellationToken);
        }
        if (!await IsAppliedAsync(connection, transaction, 22, cancellationToken))
        {
            await ExecuteAsync(connection, transaction, """
                ALTER TABLE certificate_deployment_records ADD COLUMN kestrel_chain_sha256 TEXT NULL;
                INSERT INTO relaxkonos_host_schema_migrations(version, applied_at) VALUES (22, CURRENT_TIMESTAMP);
                """, cancellationToken);
        }
        if (!await IsAppliedAsync(connection, transaction, 23, cancellationToken))
        {
            // Only explicit TLS deployments create bindings. No backfill from site metadata.
            await ExecuteAsync(connection, transaction, """
                CREATE TABLE nginx_certificate_bindings (
                    instance_id TEXT NOT NULL,
                    site_id TEXT NOT NULL,
                    certificate_id TEXT NOT NULL,
                    deployment_stamp TEXT NOT NULL,
                    PRIMARY KEY(instance_id, site_id)
                );
                CREATE INDEX ix_nginx_certificate_bindings_certificate
                    ON nginx_certificate_bindings(certificate_id, instance_id);
                INSERT INTO relaxkonos_host_schema_migrations(version, applied_at) VALUES (23, CURRENT_TIMESTAMP);
                """, cancellationToken);
        }
        if (!await IsAppliedAsync(connection, transaction, 24, cancellationToken))
        {
            await ExecuteAsync(connection, transaction, """
                CREATE TABLE smb_share_operations (
                    operation_id TEXT PRIMARY KEY NOT NULL,
                    owner_hash TEXT NOT NULL,
                    target_hash TEXT NOT NULL,
                    pending INTEGER NOT NULL CHECK(pending IN (0,1)),
                    generation INTEGER NOT NULL CHECK(generation >= 0),
                    protected_record BLOB NOT NULL
                );
                CREATE UNIQUE INDEX ix_smb_share_operations_pending ON smb_share_operations(target_hash) WHERE pending=1;
                INSERT INTO relaxkonos_host_schema_migrations(version, applied_at) VALUES (24, CURRENT_TIMESTAMP);
                """, cancellationToken);
        }
        if (!await IsAppliedAsync(connection, transaction, 25, cancellationToken))
        {
            await ExecuteAsync(connection, transaction, """
                ALTER TABLE smb_windows_ownership_ledger ADD COLUMN creation_operation TEXT;
                ALTER TABLE smb_windows_ownership_ledger ADD COLUMN creation_snapshot TEXT;
                ALTER TABLE smb_windows_ownership_ledger ADD COLUMN pending_operation TEXT;
                ALTER TABLE smb_windows_ownership_ledger ADD COLUMN normalized_name TEXT;
                CREATE UNIQUE INDEX ix_smb_windows_creation ON smb_windows_ownership_ledger(creation_operation);
                CREATE UNIQUE INDEX ix_smb_windows_name ON smb_windows_ownership_ledger(normalized_name);
                INSERT INTO relaxkonos_host_schema_migrations(version, applied_at) VALUES (25, CURRENT_TIMESTAMP);
                """, cancellationToken);
        }
        if (!await IsAppliedAsync(connection, transaction, 26, cancellationToken))
        {
            await ExecuteAsync(connection, transaction, """
                CREATE TABLE docker_compose_operations (
                    operation_id TEXT PRIMARY KEY NOT NULL,
                    owner_hash TEXT NOT NULL,
                    engine_hash TEXT NOT NULL,
                    request_hash TEXT NOT NULL UNIQUE,
                    pending INTEGER NOT NULL CHECK(pending IN (0,1)),
                    generation INTEGER NOT NULL CHECK(generation >= 0),
                    protected_record BLOB NOT NULL
                );
                CREATE UNIQUE INDEX ix_docker_compose_pending ON docker_compose_operations(engine_hash) WHERE pending=1;
                INSERT INTO relaxkonos_host_schema_migrations(version, applied_at) VALUES (26, CURRENT_TIMESTAMP);
                """, cancellationToken);
        }
        if (!await IsAppliedAsync(connection, transaction, 27, cancellationToken))
        {
            await ExecuteAsync(connection, transaction, """
                CREATE TABLE firewall_rule_responsibilities (
                    binding_hash TEXT PRIMARY KEY NOT NULL,
                    receipt_id TEXT NOT NULL UNIQUE,
                    generation INTEGER NOT NULL CHECK(generation >= 0),
                    protected_record BLOB NOT NULL
                );
                INSERT INTO relaxkonos_host_schema_migrations(version, applied_at) VALUES (27, CURRENT_TIMESTAMP);
                """, cancellationToken);
        }
        if (!await IsAppliedAsync(connection, transaction, 28, cancellationToken))
        {
            await ExecuteAsync(connection, transaction, """
                CREATE TABLE firewall_rule_operations (
                    operation_id TEXT PRIMARY KEY NOT NULL,
                    owner_hash TEXT NOT NULL,
                    request_hash TEXT NOT NULL UNIQUE,
                    pending INTEGER NOT NULL CHECK(pending IN (0,1)),
                    generation INTEGER NOT NULL CHECK(generation >= 0),
                    protected_record BLOB NOT NULL
                );
                CREATE UNIQUE INDEX ix_firewall_host_pending ON firewall_rule_operations(pending) WHERE pending=1;
                INSERT INTO relaxkonos_host_schema_migrations(version, applied_at) VALUES (28, CURRENT_TIMESTAMP);
                """, cancellationToken);
        }
        if (!await IsAppliedAsync(connection, transaction, 29, cancellationToken))
        {
            await ExecuteAsync(connection, transaction, """
                CREATE TABLE docker_container_operations (
                    operation_id TEXT PRIMARY KEY NOT NULL,
                    owner_hash TEXT NOT NULL,
                    target_hash TEXT NOT NULL,
                    pending INTEGER NOT NULL CHECK(pending IN (0,1)),
                    protected_record BLOB NOT NULL
                );
                CREATE UNIQUE INDEX ix_docker_container_pending ON docker_container_operations(target_hash) WHERE pending=1;
                INSERT INTO relaxkonos_host_schema_migrations(version, applied_at) VALUES (29, CURRENT_TIMESTAMP);
                """, cancellationToken);
        }
        if (!await IsAppliedAsync(connection, transaction, 30, cancellationToken))
        {
            await ExecuteAsync(connection, transaction, """
                CREATE TABLE docker_network_operations (
                    operation_id TEXT PRIMARY KEY NOT NULL,
                    owner_hash TEXT NOT NULL,
                    target_hash TEXT NOT NULL,
                    pending INTEGER NOT NULL CHECK(pending IN (0,1)),
                    protected_record BLOB NOT NULL
                );
                CREATE UNIQUE INDEX ix_docker_network_pending ON docker_network_operations(target_hash) WHERE pending=1;
                INSERT INTO relaxkonos_host_schema_migrations(version, applied_at) VALUES (30, CURRENT_TIMESTAMP);
                """, cancellationToken);
        }
        if (!await IsAppliedAsync(connection, transaction, 31, cancellationToken))
        {
            await ExecuteAsync(connection, transaction, """
                CREATE TABLE docker_network_creation_operations (
                    operation_id TEXT PRIMARY KEY NOT NULL,
                    owner_hash TEXT NOT NULL,
                    target_hash TEXT NOT NULL,
                    pending INTEGER NOT NULL CHECK(pending IN (0,1)),
                    protected_record BLOB NOT NULL
                );
                CREATE UNIQUE INDEX ix_docker_network_creation_pending ON docker_network_creation_operations(target_hash) WHERE pending=1;
                INSERT INTO relaxkonos_host_schema_migrations(version, applied_at) VALUES (31, CURRENT_TIMESTAMP);
                """, cancellationToken);
        }
        if (!await IsAppliedAsync(connection, transaction, 32, cancellationToken))
        {
            await ExecuteAsync(connection, transaction, """
                CREATE TABLE docker_volume_operations (
                    operation_id TEXT PRIMARY KEY NOT NULL,
                    owner_hash TEXT NOT NULL,
                    target_hash TEXT NOT NULL,
                    pending INTEGER NOT NULL CHECK(pending IN (0,1)),
                    protected_record BLOB NOT NULL
                );
                CREATE UNIQUE INDEX ix_docker_volume_pending ON docker_volume_operations(target_hash) WHERE pending=1;
                INSERT INTO relaxkonos_host_schema_migrations(version, applied_at) VALUES (32, CURRENT_TIMESTAMP);
                """, cancellationToken);
        }
        if (!await IsAppliedAsync(connection, transaction, 33, cancellationToken))
        {
            await ExecuteAsync(connection, transaction, """
                CREATE TABLE docker_image_operations (
                    operation_id TEXT PRIMARY KEY NOT NULL,
                    owner_hash TEXT NOT NULL,
                    target_hash TEXT NOT NULL,
                    pending INTEGER NOT NULL CHECK(pending IN (0,1)),
                    protected_record BLOB NOT NULL
                );
                CREATE UNIQUE INDEX ix_docker_image_pending ON docker_image_operations(target_hash) WHERE pending=1;
                INSERT INTO relaxkonos_host_schema_migrations(version, applied_at) VALUES (33, CURRENT_TIMESTAMP);
                """, cancellationToken);
        }
        if (!await IsAppliedAsync(connection, transaction, 34, cancellationToken))
        {
            await ExecuteAsync(connection, transaction, """
                CREATE TABLE docker_image_pull_operations (
                    operation_id TEXT PRIMARY KEY NOT NULL,
                    owner_hash TEXT NOT NULL,
                    target_hash TEXT NOT NULL,
                    pending INTEGER NOT NULL CHECK(pending IN (0,1)),
                    protected_record BLOB NOT NULL
                );
                CREATE UNIQUE INDEX ix_docker_image_pull_pending ON docker_image_pull_operations(target_hash) WHERE pending=1;
                INSERT INTO relaxkonos_host_schema_migrations(version, applied_at) VALUES (34, CURRENT_TIMESTAMP);
                """, cancellationToken);
        }
        if (!await IsAppliedAsync(connection, transaction, 35, cancellationToken))
        {
            await ExecuteAsync(connection, transaction, """
                CREATE TABLE docker_container_creation_operations (
                    operation_id TEXT PRIMARY KEY NOT NULL,
                    owner_hash TEXT NOT NULL,
                    target_hash TEXT NOT NULL,
                    pending INTEGER NOT NULL CHECK(pending IN (0,1)),
                    protected_record BLOB NOT NULL
                );
                CREATE UNIQUE INDEX ix_docker_container_creation_pending ON docker_container_creation_operations(target_hash) WHERE pending=1;
                INSERT INTO relaxkonos_host_schema_migrations(version, applied_at) VALUES (35, CURRENT_TIMESTAMP);
                """, cancellationToken);
        }
        if (!await IsAppliedAsync(connection, transaction, 36, cancellationToken))
        {
            await ExecuteAsync(connection, transaction, """
                CREATE TABLE docker_image_import_operations (
                    operation_id TEXT PRIMARY KEY NOT NULL,
                    owner_hash TEXT NOT NULL,
                    target_hash TEXT NOT NULL,
                    pending INTEGER NOT NULL CHECK(pending IN (0,1)),
                    protected_record BLOB NOT NULL
                );
                CREATE UNIQUE INDEX ix_docker_image_import_pending ON docker_image_import_operations(target_hash) WHERE pending=1;
                INSERT INTO relaxkonos_host_schema_migrations(version, applied_at) VALUES (36, CURRENT_TIMESTAMP);
                """, cancellationToken);
        }
        if (!await IsAppliedAsync(connection, transaction, 37, cancellationToken))
        {
            await ExecuteAsync(connection, transaction, """
                CREATE TABLE docker_engine_operations (
                    operation_id TEXT PRIMARY KEY NOT NULL,
                    owner_hash TEXT NOT NULL,
                    target_hash TEXT NOT NULL,
                    pending INTEGER NOT NULL CHECK(pending IN (0,1)),
                    protected_record BLOB NOT NULL
                );
                CREATE UNIQUE INDEX ix_docker_engine_pending ON docker_engine_operations(pending) WHERE pending=1;
                INSERT INTO relaxkonos_host_schema_migrations(version, applied_at) VALUES (37, CURRENT_TIMESTAMP);
                """, cancellationToken);
        }
        if (!await IsAppliedAsync(connection, transaction, 38, cancellationToken))
        {
            await ExecuteAsync(connection, transaction, """
                CREATE TABLE docker_proxy_operations (
                    operation_id TEXT PRIMARY KEY NOT NULL,
                    owner_hash TEXT NOT NULL,
                    target_hash TEXT NOT NULL,
                    pending INTEGER NOT NULL CHECK(pending IN (0,1)),
                    protected_record BLOB NOT NULL
                );
                CREATE UNIQUE INDEX ix_docker_proxy_pending ON docker_proxy_operations(pending) WHERE pending=1;
                INSERT INTO relaxkonos_host_schema_migrations(version, applied_at) VALUES (38, CURRENT_TIMESTAMP);
                """, cancellationToken);
        }
        if (!await IsAppliedAsync(connection, transaction, 39, cancellationToken))
        {
            await ExecuteAsync(connection, transaction, """
                CREATE TABLE application_deployment_roots (
                    relative_path TEXT NOT NULL PRIMARY KEY
                ) STRICT;
                INSERT INTO relaxkonos_host_schema_migrations(version, applied_at) VALUES (39, CURRENT_TIMESTAMP);
                """, cancellationToken);
        }
        if (!await IsAppliedAsync(connection, transaction, 40, cancellationToken))
        {
            await ExecuteAsync(connection, transaction, """
                CREATE TABLE docker_image_build_operations (
                    operation_id TEXT PRIMARY KEY NOT NULL,
                    owner_hash TEXT NOT NULL,
                    target_hash TEXT NOT NULL,
                    pending INTEGER NOT NULL CHECK(pending IN (0,1)),
                    protected_record BLOB NOT NULL
                );
                CREATE UNIQUE INDEX ix_docker_image_build_pending ON docker_image_build_operations(target_hash) WHERE pending=1;
                INSERT INTO relaxkonos_host_schema_migrations(version, applied_at) VALUES (40, CURRENT_TIMESTAMP);
                """, cancellationToken);
        }
        if (!await IsAppliedAsync(connection, transaction, 41, cancellationToken))
        {
            // The retry budget can change between an offline pass and Core restart.
            // No past threshold crossing can be inferred for pre-existing attempts.
            await ExecuteAsync(connection, transaction, """
                ALTER TABLE certificate_renewal_attempts ADD COLUMN reached_retry_limit INTEGER NOT NULL DEFAULT 0
                    CHECK (reached_retry_limit IN (0,1) AND (reached_retry_limit=0 OR problem_code IS NOT NULL));
                INSERT INTO relaxkonos_host_schema_migrations(version, applied_at) VALUES (41, CURRENT_TIMESTAMP);
                """, cancellationToken);
        }
        if (!await IsAppliedAsync(connection, transaction, 42, cancellationToken))
        {
            await ExecuteAsync(connection, transaction, """
                CREATE TABLE certificate_material_roots (
                    relative_path TEXT NOT NULL PRIMARY KEY
                ) STRICT;
                INSERT INTO relaxkonos_host_schema_migrations(version, applied_at) VALUES (42, CURRENT_TIMESTAMP);
                """, cancellationToken);
        }
        if (!await IsAppliedAsync(connection, transaction, 43, cancellationToken))
        {
            await ExecuteAsync(connection, transaction, """
                CREATE TABLE docker_compose_roots (
                    relative_path TEXT NOT NULL PRIMARY KEY
                ) STRICT;
                INSERT INTO relaxkonos_host_schema_migrations(version, applied_at) VALUES (43, CURRENT_TIMESTAMP);
                """, cancellationToken);
        }
        if (!await IsAppliedAsync(connection, transaction, 44, cancellationToken))
        {
            await ExecuteAsync(connection, transaction, """
                CREATE TABLE nginx_storage_roots (
                    relative_path TEXT NOT NULL PRIMARY KEY
                ) STRICT;
                INSERT INTO relaxkonos_host_schema_migrations(version, applied_at) VALUES (44, CURRENT_TIMESTAMP);
                """, cancellationToken);
        }
        if (!await IsAppliedAsync(connection, transaction, 45, cancellationToken))
        {
            await ExecuteAsync(connection, transaction, """
                CREATE TABLE git_build_roots (
                    relative_path TEXT NOT NULL PRIMARY KEY
                ) STRICT;
                INSERT INTO relaxkonos_host_schema_migrations(version, applied_at) VALUES (45, CURRENT_TIMESTAMP);
                """, cancellationToken);
        }
        if (!await IsAppliedAsync(connection, transaction, 46, cancellationToken))
        {
            // Never infer the owner of an interrupted write from a mutable claim.
            await ExecuteAsync(connection, transaction, """
                ALTER TABLE proxy_subscriptions ADD COLUMN pending_draft_executor TEXT;
                ALTER TABLE proxy_subscriptions ADD COLUMN pending_draft_slot INTEGER;
                ALTER TABLE proxy_subscriptions ADD COLUMN last_draft_executor TEXT;
                ALTER TABLE proxy_subscriptions ADD COLUMN last_draft_slot INTEGER;
                INSERT INTO relaxkonos_host_schema_migrations(version, applied_at) VALUES (46, CURRENT_TIMESTAMP);
                """, cancellationToken);
        }
        if (!await IsAppliedAsync(connection, transaction, 47, cancellationToken))
        {
            // An existing plaintext row is not proof of an authorized change.
            await ExecuteAsync(connection, transaction, """
                ALTER TABLE smb_windows_ownership_ledger ADD COLUMN protected_state BLOB;
                INSERT INTO relaxkonos_host_schema_migrations(version, applied_at) VALUES (47, CURRENT_TIMESTAMP);
                """, cancellationToken);
        }
        // Record before a writer can start. Configuration changes never relinquish
        // protection of a previous location, including when the module is disabled.
        foreach (var root in deploymentRoots ?? [])
            await RegisterAsync("application_deployment_roots", root);
        if (certificateRoot is not null)
            await RegisterAsync("certificate_material_roots", certificateRoot);
        if (composeRoot is not null)
            await RegisterAsync("docker_compose_roots", composeRoot);
        if (nginxRoot is not null)
            await RegisterAsync("nginx_storage_roots", nginxRoot);
        if (gitBuildRoot is not null)
            await RegisterAsync("git_build_roots", gitBuildRoot);
        transaction.Commit();

        async Task RegisterAsync(string table, string relative)
        {
            DeploymentStorageRoots.Validate(relative);
            await using var record = connection.CreateCommand();
            record.Transaction = transaction;
            record.CommandText = $"""
                INSERT INTO {table}(relative_path) VALUES ($root)
                ON CONFLICT(relative_path) DO NOTHING;
                """;
            record.Parameters.AddWithValue("$root", relative);
            await record.ExecuteNonQueryAsync(cancellationToken);
            record.CommandText = $"SELECT COUNT(*) FROM {table}";
            if (Convert.ToInt64(await record.ExecuteScalarAsync(cancellationToken)) > DeploymentStorageRoots.Limit)
                throw new InvalidDataException("Too many recorded storage directories.");
        }
    }

    private static async Task<bool> IsAppliedAsync(SqliteConnection connection, SqliteTransaction transaction, int version, CancellationToken ct)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT EXISTS(SELECT 1 FROM relaxkonos_host_schema_migrations WHERE version = $version);";
        command.Parameters.AddWithValue("$version", version);
        return Convert.ToInt64(await command.ExecuteScalarAsync(ct)) != 0;
    }

    private static async Task ExecuteAsync(SqliteConnection connection, SqliteTransaction transaction, string sql, CancellationToken ct)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync(ct);
    }

    private static async Task<bool> HasColumnAsync(SqliteConnection connection, SqliteTransaction transaction, string table, string column, CancellationToken ct)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"SELECT EXISTS(SELECT 1 FROM pragma_table_info('{table}') WHERE name = $column);";
        command.Parameters.AddWithValue("$column", column);
        return Convert.ToInt64(await command.ExecuteScalarAsync(ct)) != 0;
    }
}
