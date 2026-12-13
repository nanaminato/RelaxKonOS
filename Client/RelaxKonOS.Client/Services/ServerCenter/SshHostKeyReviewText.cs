namespace RelaxKonOS.Client.Services.ServerCenter;

internal static class SshHostKeyReviewText
{
    public static string HostKeyGuidance(this LoginLocalizationService language, bool changed) => changed
        ? language.Get("server_center.host_key_replace_message", "This address may now point to another host. Verify the new fingerprint with the administrator. Confirming replaces the fingerprint saved on this device.")
        : language.Get("server_center.host_key_review", "Verify the fingerprint with the administrator before trusting this host.");
    public static string SavedFingerprint(this LoginLocalizationService language) => language.Get("server_center.pinned_fingerprint", "Saved fingerprint");
    public static string CurrentFingerprint(this LoginLocalizationService language) => language.Get("server_center.observed_fingerprint", "Current fingerprint");
}
