using System.Security.Cryptography;
using System.Text;

namespace Ryadom.Core;

public static class IdentityCrypto
{
    public static (string DeviceId, string PrivateKey) Create()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var privateKey = Convert.ToBase64String(key.ExportPkcs8PrivateKey());
        var deviceId = Fingerprint(key.ExportSubjectPublicKeyInfo());
        return (deviceId, privateKey);
    }

    public static bool IsValidIdentity(string? deviceId, string? privateKey)
    {
        if (string.IsNullOrWhiteSpace(deviceId) || string.IsNullOrWhiteSpace(privateKey))
        {
            return false;
        }

        try
        {
            using var key = LoadPrivate(privateKey);
            var fingerprint = Fingerprint(key.ExportSubjectPublicKeyInfo());
            return CryptographicOperations.FixedTimeEquals(
                Encoding.ASCII.GetBytes(fingerprint),
                Encoding.ASCII.GetBytes(deviceId.ToLowerInvariant()));
        }
        catch
        {
            return false;
        }
    }

    public static string Fingerprint(byte[] subjectPublicKeyInfo) =>
        Convert.ToHexString(SHA256.HashData(subjectPublicKeyInfo)).ToLowerInvariant();

    public static ECDsa LoadPrivate(string privateKeyBase64)
    {
        var key = ECDsa.Create();
        try
        {
            key.ImportPkcs8PrivateKey(Convert.FromBase64String(privateKeyBase64), out _);
            return key;
        }
        catch
        {
            key.Dispose();
            throw;
        }
    }

    public static string GetPublicKeyBase64(string privateKeyBase64)
    {
        using var key = LoadPrivate(privateKeyBase64);
        return Convert.ToBase64String(key.ExportSubjectPublicKeyInfo());
    }

    public static string Sign(string privateKeyBase64, string payload)
    {
        using var key = LoadPrivate(privateKeyBase64);
        return Convert.ToBase64String(key.SignData(Encoding.UTF8.GetBytes(payload), HashAlgorithmName.SHA256));
    }

    public static bool Verify(string publicKeyBase64, string payload, string signatureBase64)
    {
        try
        {
            using var key = ECDsa.Create();
            key.ImportSubjectPublicKeyInfo(Convert.FromBase64String(publicKeyBase64), out _);
            return key.VerifyData(
                Encoding.UTF8.GetBytes(payload),
                Convert.FromBase64String(signatureBase64),
                HashAlgorithmName.SHA256);
        }
        catch
        {
            return false;
        }
    }

    public static string BuildOfferPayload(
        string transferId,
        string senderId,
        string senderName,
        IReadOnlyList<TransferFile> files)
    {
        var builder = new StringBuilder();
        builder.Append("ryadom-offer-v1\n");
        builder.Append(transferId).Append('\n');
        builder.Append(senderId).Append('\n');
        builder.Append(senderName).Append('\n');
        foreach (var file in files)
        {
            builder.Append(file.RelativePath).Append('\t').Append(file.Size).Append('\n');
        }

        return builder.ToString();
    }

    public static string BuildClipboardPayload(string requestId, string requesterId)
    {
        return $"ryadom-clipboard-v1\n{requestId}\n{requesterId}\n";
    }
}
