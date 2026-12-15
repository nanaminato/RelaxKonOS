using Microsoft.Data.Sqlite;

namespace RelaxKonOS.Server.WebServer;

internal sealed record NginxCertificateBinding(string InstanceId, string SiteId, Guid CertificateId, string DeploymentStamp);

internal sealed partial class WebServerMetadataRepository
{
    internal async Task SetBindingAsync(string instanceId, string siteId, NginxCertificateBinding? binding, CancellationToken ct)
    {
        if (!_enabled) return;
        if (binding != null && (binding.InstanceId != instanceId || binding.SiteId != siteId
            || binding.CertificateId == Guid.Empty || binding.DeploymentStamp.Length != 64
            || !binding.DeploymentStamp.All(Uri.IsHexDigit))) throw new ArgumentException("Invalid Nginx binding.");
        await using var db = new SqliteConnection(_connectionString);
        await db.OpenAsync(ct);
        await using var command = db.CreateCommand();
        command.Parameters.AddWithValue("$instance", instanceId);
        command.Parameters.AddWithValue("$site", siteId);
        if (binding == null)
            command.CommandText = "DELETE FROM nginx_certificate_bindings WHERE instance_id=$instance AND site_id=$site";
        else
        {
            command.CommandText = """
                INSERT INTO nginx_certificate_bindings(instance_id,site_id,certificate_id,deployment_stamp)
                VALUES($instance,$site,$certificate,$stamp)
                ON CONFLICT(instance_id,site_id) DO UPDATE SET
                    certificate_id=excluded.certificate_id, deployment_stamp=excluded.deployment_stamp
                """;
            command.Parameters.AddWithValue("$certificate", binding.CertificateId.ToString("D"));
            command.Parameters.AddWithValue("$stamp", binding.DeploymentStamp);
        }
        await command.ExecuteNonQueryAsync(ct);
    }

    internal async Task<IReadOnlyList<NginxCertificateBinding>> BindingsAsync(Guid certificate, CancellationToken ct)
    {
        if (!_enabled) return [];
        await using var db = new SqliteConnection(_connectionString);
        await db.OpenAsync(ct);
        await using var command = db.CreateCommand();
        command.CommandText = """
            SELECT instance_id,site_id,deployment_stamp FROM nginx_certificate_bindings
            WHERE certificate_id=$certificate ORDER BY instance_id,site_id
            """;
        command.Parameters.AddWithValue("$certificate", certificate.ToString("D"));
        await using var rows = await command.ExecuteReaderAsync(ct);
        var result = new List<NginxCertificateBinding>();
        while (await rows.ReadAsync(ct))
            result.Add(new(rows.GetString(0), rows.GetString(1), certificate, rows.GetString(2)));
        return result;
    }
}
