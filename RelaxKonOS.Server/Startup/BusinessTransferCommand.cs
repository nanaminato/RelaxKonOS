using System.Security.Cryptography;
using RelaxKonOS.Protocol.Browser;
using RelaxKonOS.Protocol.Proxy;
using RelaxKonOS.Server.Proxy;
using RelaxKonOS.Server.Stateless;

namespace RelaxKonOS.Server.Startup;

// Offline operator action. Neither server needs the other host's lasting key.
// Only descriptive, zero-watermark payloads with a typed validator can cross hosts.
internal static class BusinessTransferCommand
{
    internal static int Run(string[] args)
    {
        if (!Console.IsInputRedirected || !Console.IsOutputRedirected) return 64;
        using var input = Console.OpenStandardInput();
        using var output = Console.OpenStandardOutput();
        var status = Transform(args, input, output);
        if (status != 0) Console.Error.WriteLine("business.transfer_refused");
        return status;
    }

    internal static int Transform(string[] args, Stream input, Stream output)
    {
        static bool Id(string text, out Guid value) =>
            Guid.TryParseExact(text, "D", out value) && value != Guid.Empty;

        if (args is not ["business-transfer", "send" or "receive", "bookmarks" or "subscription",
                var fromHost, var fromSubject, var toHost, var toSubject, var fingerprint] ||
            !Id(fromHost, out var source) || !Id(fromSubject, out var owner) ||
            !Id(toHost, out var destination) || !Id(toSubject, out var recipient) ||
            source == destination || fingerprint.Length != 64 || !fingerprint.All(char.IsAsciiHexDigitUpper))
            return 64;

        var sending = args[1] == "send";
        var bookmarks = args[2] == "bookmarks";
        var limit = bookmarks ? BrowserBackup.MaximumBytes : ProxySubscriptionBackup.MaximumBytes;
        var domain = bookmarks ? BrowserStateBoundary.BookmarkDomain : ProxySubscriptionRecovery.Domain;
        // The recipient is bound by the transfer manifest, the sender by its authenticated domain.
        var transfer = $"transfer.{domain}.{source:D}.{owner:D}";
        var inputKey = new byte[32];
        var outputKey = new byte[32];
        try
        {
            input.ReadExactly(inputKey);
            input.ReadExactly(outputKey);
            if (!EncryptedBusinessStateVault.ValidKey(inputKey) || !EncryptedBusinessStateVault.ValidKey(outputKey) ||
                CryptographicOperations.FixedTimeEquals(inputKey, outputKey) ||
                EncryptedBusinessStateVault.KeyFingerprint(outputKey) != fingerprint)
                return 66;

            // The transfer envelope has a longer domain. Apply the original application
            // limit again when converting it back to a native artifact.
            const int overhead = 256;
            var data = new byte[limit + (sending ? 0 : overhead) + 1];
            var length = input.ReadAtLeast(data, data.Length, throwOnEndOfStream: false);
            if (length == 0 || length == data.Length) return 66;
            var bundle = EncryptedBusinessStateVault.Decode(data.AsSpan(0, length));
            if (bundle.Manifest is not { RevocationWatermark: 0 }) return 66;

            byte[] ConvertPayload<T>(Func<T, bool> valid) where T : class
            {
                var result = EncryptedBusinessStateVault.Restore<T>(bundle,
                    sending ? domain : transfer, (sending ? source : destination).ToString("D"),
                    sending ? owner : recipient, 0, inputKey);
                if (result.Outcome != StateRestoreOutcome.Restored || result.Value is not { } value || !valid(value))
                    throw new InvalidDataException();
                return EncryptedBusinessStateVault.Encode(EncryptedBusinessStateVault.Export(
                    sending ? transfer : domain, destination.ToString("D"), recipient, 0, outputKey, value));
            }

            var bytes = bookmarks
                ? ConvertPayload<BrowserExportBundle>(BrowserStateBoundary.ValidBackup)
                : ConvertPayload<ProxySubscriptionRecovery.Intent>(ProxySubscriptionRecovery.ValidIntent);
            if (bytes.Length > limit + (sending ? overhead : 0)) return 66;
            output.Write(bytes);
            return 0;
        }
        catch (Exception)
        {
            // Do not echo untrusted payloads, paths, key material, or parse errors.
            return 66;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(inputKey);
            CryptographicOperations.ZeroMemory(outputKey);
        }
    }
}
