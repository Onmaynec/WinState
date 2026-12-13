using System.Security.Cryptography;
using System.Text;
using WinState.Domain.Security;

namespace WinState.App;

public sealed record ArtifactSignatureResult(string ArtifactSha256, string PublicKeySha256);

/// <summary>Detached ECDSA P-256/SHA-256 (IEEE P1363, 64 bytes); доверенный ключ передаётся отдельно.</summary>
public static class ArtifactSignature
{
    private const long MaxArtifact = 1024L * 1024 * 1024;
    private const int MaxKey = 16384;

    public static async Task<ArtifactSignatureResult> SignAsync(string artifact, string privateKey,
        string signaturePath, CancellationToken token)
    {
        SnapshotFiles.RequireNew(signaturePath);
        using var ecdsa = await ReadKeyAsync(privateKey, privateRequired: true, token);
        var hash = await HashAsync(artifact, token);
        var signature = ecdsa.SignHash(hash, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        await SnapshotFiles.WriteNewAsync(signaturePath, signature, token);
        return Result(ecdsa, hash);
    }

    public static async Task<ArtifactSignatureResult> VerifyAsync(string artifact, string publicKey,
        string signaturePath, CancellationToken token)
    {
        using var ecdsa = await ReadKeyAsync(publicKey, privateRequired: false, token);
        SafePaths.RejectLinks(signaturePath);
        if (new FileInfo(signaturePath).Length != 64) throw new InvalidDataException("ECDSA signature должна иметь размер 64 байта.");
        var signature = await SnapshotFiles.ReadAsync(signaturePath, token);
        var hash = await HashAsync(artifact, token);
        if (signature.Length != 64 || !ecdsa.VerifyHash(hash, signature, DSASignatureFormat.IeeeP1363FixedFieldConcatenation))
            throw new InvalidDataException("Цифровая подпись артефакта не совпадает с доверенным ключом.");
        return Result(ecdsa, hash);
    }

    private static ArtifactSignatureResult Result(ECDsa key, byte[] hash) =>
        new(Convert.ToHexString(hash).ToLowerInvariant(), SnapshotFiles.Sha256(key.ExportSubjectPublicKeyInfo()));

    internal static async Task<ECDsa> ReadKeyAsync(string path, bool privateRequired, CancellationToken token)
    {
        SafePaths.RejectLinks(path);
        if (new FileInfo(path).Length > MaxKey) throw new InvalidDataException("PEM превышает допустимый размер.");
        var bytes = await SnapshotFiles.ReadAsync(path, token);
        if (bytes.Length > MaxKey) throw new InvalidDataException("PEM превышает допустимый размер.");
        var key = ECDsa.Create();
        try
        {
            var pem = Encoding.UTF8.GetString(bytes).Trim();
            if (privateRequired
                ? !pem.StartsWith("-----BEGIN PRIVATE KEY-----", StringComparison.Ordinal) ||
                  !pem.EndsWith("-----END PRIVATE KEY-----", StringComparison.Ordinal)
                : !pem.StartsWith("-----BEGIN PUBLIC KEY-----", StringComparison.Ordinal) ||
                  !pem.EndsWith("-----END PUBLIC KEY-----", StringComparison.Ordinal) ||
                  pem.Contains("PRIVATE KEY", StringComparison.Ordinal))
                throw new InvalidDataException(privateRequired ? "Ожидается локальный PKCS#8 private PEM." : "Ожидается SubjectPublicKeyInfo public PEM.");
            key.ImportFromPem(pem);
            if (key.KeySize != 256 || key.ExportParameters(false).Curve.Oid.Value != "1.2.840.10045.3.1.7")
                throw new InvalidDataException("Поддерживается только ECDSA NIST P-256.");
            return key;
        }
        catch (Exception exception) when (exception is CryptographicException or ArgumentException)
        {
            key.Dispose();
            throw new InvalidDataException("Не удалось импортировать ключ ECDSA; содержимое не выводится.");
        }
        catch
        {
            key.Dispose();
            throw;
        }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }

    private static async Task<byte[]> HashAsync(string path, CancellationToken token)
    {
        SafePaths.RejectLinks(path);
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (stream.Length > MaxArtifact) throw new InvalidDataException("Артефакт превышает лимит 1 ГиБ.");
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[128 * 1024];
        int read;
        long total = 0;
        while ((read = await stream.ReadAsync(buffer, token)) != 0)
        {
            if ((total += read) > MaxArtifact) throw new InvalidDataException("Артефакт превышает лимит 1 ГиБ.");
            hash.AppendData(buffer, 0, read);
        }
        return hash.GetHashAndReset();
    }
}
