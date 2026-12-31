namespace RelaxKonOS.Server.Certificate;

public sealed class CertificateOptions
{
    public string DirectoryUrl { get; set; } = "https://acme-v02.api.letsencrypt.org/directory";
    public string? DirectoryRootDer { get; set; }
    public string? StorageRoot { get; set; }
    public string? ChallengeRoot { get; set; }
    public int RenewalFallbackDays { get; set; } = 30;
    internal int EffectiveFallbackDays => Math.Clamp(RenewalFallbackDays, 1, 90);
    public int RenewalRetryMaxAttempts { get; set; } = 6;
    // The worker scans daily, so retry intervals shorter than a day cannot be observed.
    public int RenewalRetryBaseDelayMinutes { get; set; } = 24 * 60;
    public int VersionRetentionCount { get; set; } = 3;
}
