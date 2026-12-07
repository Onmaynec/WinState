using System.Security.Cryptography;
using WinState.App;
using Xunit;

namespace WinState.Apply.Tests;

public sealed class ArtifactSignatureTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "winstate-signature-" + Guid.NewGuid().ToString("N"));
    private static readonly CancellationToken Token = CancellationToken.None;
    public ArtifactSignatureTests() => Directory.CreateDirectory(_root);
    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Fact]
    public async Task DetachedSignaturePinsArtifactAndPublicKeyAndDoesNotOverwrite()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var wrong = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var artifact = Path.Combine(_root, "bundle.zip");
        var privatePem = Path.Combine(_root, "private.pem");
        var publicPem = Path.Combine(_root, "public.pem");
        var wrongPem = Path.Combine(_root, "wrong.pem");
        var signature = Path.Combine(_root, "bundle.sig");
        await File.WriteAllTextAsync(artifact, "portable bundle", Token);
        await File.WriteAllTextAsync(privatePem, key.ExportPkcs8PrivateKeyPem(), Token);
        await File.WriteAllTextAsync(publicPem, key.ExportSubjectPublicKeyInfoPem(), Token);
        await File.WriteAllTextAsync(wrongPem, wrong.ExportSubjectPublicKeyInfoPem(), Token);

        var signed = await ArtifactSignature.SignAsync(artifact, privatePem, signature, Token);
        Assert.Equal(64, new FileInfo(signature).Length);
        Assert.Equal(signed, await ArtifactSignature.VerifyAsync(artifact, publicPem, signature, Token));
        Assert.Equal(Convert.ToHexString(SHA256.HashData(key.ExportSubjectPublicKeyInfo())).ToLowerInvariant(), signed.PublicKeySha256);
        await Assert.ThrowsAsync<IOException>(() => ArtifactSignature.SignAsync(artifact, privatePem, signature, Token));
        await Assert.ThrowsAsync<InvalidDataException>(() => ArtifactSignature.VerifyAsync(artifact, wrongPem, signature, Token));
        await Assert.ThrowsAsync<InvalidDataException>(() => ArtifactSignature.VerifyAsync(artifact, privatePem, signature, Token));
        await File.AppendAllTextAsync(artifact, "modified", Token);
        await Assert.ThrowsAsync<InvalidDataException>(() => ArtifactSignature.VerifyAsync(artifact, publicPem, signature, Token));
    }

    [Fact]
    public async Task WrongCurveOrMissingPrivateKeyCannotSign()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP384);
        var artifact = Path.Combine(_root, "artifact");
        var pem = Path.Combine(_root, "p384.pem");
        var sig = Path.Combine(_root, "artifact.sig");
        await File.WriteAllTextAsync(artifact, "hello", Token);
        await File.WriteAllTextAsync(pem, key.ExportPkcs8PrivateKeyPem(), Token);
        await Assert.ThrowsAsync<InvalidDataException>(() => ArtifactSignature.SignAsync(artifact, pem, sig, Token));
        await File.WriteAllTextAsync(pem, key.ExportSubjectPublicKeyInfoPem(), Token);
        await Assert.ThrowsAsync<InvalidDataException>(() => ArtifactSignature.SignAsync(artifact, pem, sig, Token));
        Assert.False(File.Exists(sig));
    }
}
