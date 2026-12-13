using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace WinState.App;

public sealed record ProfileApproval(
    [property: JsonRequired] string Product,
    [property: JsonRequired] int SchemaVersion,
    [property: JsonRequired] string DeviceId,
    [property: JsonRequired] long Revision,
    [property: JsonRequired] string BundleSha256,
    [property: JsonRequired] byte[] Bundle);

public sealed record ApprovedProfileReceipt(string DeviceId, long Revision, string BundleSha256,
    string PublisherSha256, string ProfilePath);

/// <summary>Signed source bundle, device-bound revision, explicit local staging. Never applies a profile.</summary>
public static class ApprovedProfiles
{
    // Signature is the first 64 bytes (P1363). Exact remaining bytes are signed JSON.
    public const int MaxBundle = 12 * 1024 * 1024;
    public const int MaxPackage = 17 * 1024 * 1024;
    private const string Product = "WinState.ApprovedProfile";

    public static async Task CreateAsync(string device, long revision, string bundlePath,
        string privateKey, string output, CancellationToken ct)
    {
        if (!FleetStore.ValidDevice(device) || revision < 1) throw new ArgumentException("Invalid approval identity.");
        SnapshotFiles.RequireNew(output);
        var bundle = await ReadBoundedAsync(bundlePath, MaxBundle, ct);
        // Verify the exact captured bundle, not a separately opened mutable source.
        var temp = Path.Combine(Path.GetTempPath(), "winstate-approval-" + Guid.NewGuid().ToString("N") + ".zip");
        try
        {
            await SnapshotFiles.WriteNewAsync(temp, bundle, ct);
            _ = await PortableBundle.VerifyAsync(temp, ct);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }

        var payload = JsonSerializer.SerializeToUtf8Bytes(
            new ProfileApproval(Product, 1, device, revision, SnapshotFiles.Sha256(bundle), bundle), FleetStore.Json);
        using var key = await ArtifactSignature.ReadKeyAsync(privateKey, privateRequired: true, ct);
        var signature = key.SignData(payload, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        var package = new byte[signature.Length + payload.Length];
        signature.CopyTo(package, 0);
        payload.CopyTo(package, signature.Length);
        if (package.Length > MaxPackage) throw new InvalidDataException("Approval package too large.");
        await SnapshotFiles.WriteNewAsync(output, package, ct);
    }

    private static async Task<byte[]> ReadBoundedAsync(string path, int max, CancellationToken ct)
    {
        SnapshotFiles.RejectLinks(path);
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (stream.Length > max) throw new InvalidDataException("Approval input too large.");
        var bytes = new byte[(int)stream.Length];
        await stream.ReadExactlyAsync(bytes, ct);
        if (stream.ReadByte() != -1) throw new IOException("Approval input changed.");
        return bytes;
    }

    public static Task<byte[]> ReadPackageAsync(string path, CancellationToken ct)
        => ReadBoundedAsync(path, MaxPackage, ct);

    private static async Task<(ProfileApproval Approval, string Publisher)> VerifyAsync(byte[] package, string device,
        string publicKey, CancellationToken ct)
    {
        if (!FleetStore.ValidDevice(device) || package.Length is <= 64 or > MaxPackage)
            throw new InvalidDataException("Invalid approval package.");
        using var key = await ArtifactSignature.ReadKeyAsync(publicKey, privateRequired: false, ct);
        if (!key.VerifyData(package.AsSpan(64), package.AsSpan(0, 64), HashAlgorithmName.SHA256,
            DSASignatureFormat.IeeeP1363FixedFieldConcatenation))
            throw new InvalidDataException("Approval signature does not match the trusted key.");
        using var doc = JsonDocument.Parse(package.AsMemory(64), new JsonDocumentOptions { MaxDepth = 8 });
        var fields = new HashSet<string>(["product", "schemaVersion", "deviceId", "revision", "bundleSha256", "bundle"],
            StringComparer.Ordinal);
        if (doc.RootElement.ValueKind != JsonValueKind.Object ||
            doc.RootElement.EnumerateObject().Any(p => !fields.Remove(p.Name)) || fields.Count != 0)
            throw new InvalidDataException("Invalid approval fields.");
        var approval = doc.RootElement.Deserialize<ProfileApproval>(FleetStore.Json)
            ?? throw new InvalidDataException("Invalid approval.");
        if (approval.Product != Product || approval.SchemaVersion != 1 || approval.DeviceId != device ||
            approval.Revision < 1 || approval.Bundle is null || approval.Bundle.Length > MaxBundle ||
            approval.BundleSha256 != SnapshotFiles.Sha256(approval.Bundle))
            throw new InvalidDataException("Invalid approval identity or digest.");
        return (approval, SnapshotFiles.Sha256(key.ExportSubjectPublicKeyInfo()));
    }

    private static string DeviceRoot(string root, string device)
    {
        if (!FleetStore.ValidDevice(device)) throw new ArgumentException("Invalid device ID.");
        var path = Path.Combine(Path.GetFullPath(root), "device-" + device);
        SnapshotFiles.RejectLinks(path);
        return path;
    }

    private static string RevisionName(long revision) => "revision-" + revision.ToString("D19", CultureInfo.InvariantCulture);

    private static long Latest(string root)
    {
        if (!Directory.Exists(root)) return 0;
        long latest = 0;
        foreach (var directory in Directory.EnumerateDirectories(root, "revision-*"))
        {
            SnapshotFiles.RejectLinks(directory);
            var name = Path.GetFileName(directory);
            if (!long.TryParse(name.AsSpan(9), NumberStyles.None, CultureInfo.InvariantCulture, out var revision) ||
                revision < 1 || name != RevisionName(revision) ||
                !File.Exists(Path.Combine(directory, "approved.wsa")) ||
                !File.Exists(Path.Combine(directory, "receipt.json")))
                throw new InvalidDataException("Invalid approval revision ledger.");
            latest = Math.Max(latest, revision);
        }
        return latest;
    }

    public static async Task<ApprovedProfileReceipt> StageAsync(string root, string device, byte[] package,
        string publicKey, CancellationToken ct)
    {
        var (approval, publisher) = await VerifyAsync(package, device, publicKey, ct);
        var deviceRoot = DeviceRoot(root, device);
        Directory.CreateDirectory(deviceRoot);
        var lockPath = Path.Combine(deviceRoot, ".approval.lock");
        SnapshotFiles.RejectLinks(lockPath);
        using var gate = new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        if (approval.Revision <= Latest(deviceRoot)) throw new InvalidDataException("Approval revision is stale or already staged.");
        var final = Path.Combine(deviceRoot, RevisionName(approval.Revision));
        SnapshotFiles.RequireNew(final);
        var temp = Path.Combine(deviceRoot, ".pending-" + Guid.NewGuid().ToString("N"));
        SnapshotFiles.RequireNew(temp);
        Directory.CreateDirectory(temp);
        try
        {
            var bundle = Path.Combine(temp, "bundle.zip");
            await SnapshotFiles.WriteNewAsync(bundle, approval.Bundle, ct);
            var profile = await PortableBundle.UnpackAsync(bundle, Path.Combine(temp, "profile"), ct);
            var receipt = new ApprovedProfileReceipt(device, approval.Revision, approval.BundleSha256, publisher,
                Path.Combine(final, Path.GetRelativePath(temp, profile)));
            await SnapshotFiles.WriteNewAsync(Path.Combine(temp, "approved.wsa"), package, ct);
            await SnapshotFiles.WriteNewAsync(Path.Combine(temp, "receipt.json"),
                JsonSerializer.SerializeToUtf8Bytes(receipt, FleetStore.Json), ct);
            File.Delete(bundle);
            ct.ThrowIfCancellationRequested();
            SnapshotFiles.RequireNew(final);
            Directory.Move(temp, final);
            return receipt;
        }
        finally { if (Directory.Exists(temp)) Directory.Delete(temp, recursive: true); }
    }

    public static async Task<byte[]> GetLatestAsync(string root, string device, CancellationToken ct)
    {
        var deviceRoot = DeviceRoot(root, device);
        var latest = Latest(deviceRoot);
        if (latest == 0) throw new FileNotFoundException("No approved profile.");
        return await ReadPackageAsync(Path.Combine(deviceRoot, RevisionName(latest), "approved.wsa"), ct);
    }
}
