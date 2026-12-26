using System.Security.Principal;
using System.ServiceProcess;
using System.Text;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.DependencyInjection;
using RelaxKonOS.Server.Secrets;

// Fixed public test vectors only. This one-shot service never reads a subscription,
// opens the installation database or communicates with the Helper.
internal sealed class WindowsSubscriptionFixture : ServiceBase
{
    protected override void OnStart(string[] args)
    {
        using var identity = WindowsIdentity.GetCurrent();
        var folder = Path.Combine(AppContext.BaseDirectory, "fixture");
        if (identity.User?.IsWellKnown(WellKnownSidType.LocalServiceSid) != true ||
            !new WindowsPrincipal(identity).IsInRole((SecurityIdentifier)new NTAccount("NT SERVICE", ServiceName)
                .Translate(typeof(SecurityIdentifier))) ||
            !Directory.Exists(folder) || new DirectoryInfo(folder).LinkTarget != null ||
            Directory.EnumerateFileSystemEntries(folder).Any())
            throw new InvalidOperationException("Requires a new LocalService fixture directory.");
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddHostDataProtection().DisableAutomaticKeyGeneration();
        using var provider = services.BuildServiceProvider();
        var protector = provider.GetRequiredService<IDataProtectionProvider>()
            .CreateProtector("RelaxKonOS.Proxy.SubscriptionSecretStore.v1");
        Save("valid", "mode: rule\nrules:\n  - MATCH,DIRECT\n");
        Save("invalid", "mode: rule\nrules:\n  - MATCH,NONEXISTENT\n");

        void Save(string name, string content)
        {
            string encoded = Convert.ToBase64String(Encoding.UTF8.GetBytes(content));
            using var output = new FileStream(Path.Combine(folder, name), FileMode.CreateNew, FileAccess.Write);
            output.Write(Encoding.UTF8.GetBytes(protector.Protect("https://httpbingo.org/base64/" + encoded)));
        }
    }
}
