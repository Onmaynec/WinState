using System.Security.Cryptography;
using WinState.App;
using Xunit;

namespace WinState.Apply.Tests;

public sealed class ApprovedProfileTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "winstate-approval-test-" + Guid.NewGuid().ToString("N"));
    private static readonly CancellationToken Ct = CancellationToken.None;
    public ApprovedProfileTests() => Directory.CreateDirectory(_root);
    public void Dispose() => Directory.Delete(_root, true);
    private string P(string name) => Path.Combine(_root, name);

    [Fact]
    public async Task SignedBundleStagesOnlyForExpectedDeviceAndIncreasingRevision()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var other = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        await File.WriteAllTextAsync(P("private.pem"), key.ExportPkcs8PrivateKeyPem(), Ct);
        await File.WriteAllTextAsync(P("public.pem"), key.ExportSubjectPublicKeyInfoPem(), Ct);
        await File.WriteAllTextAsync(P("wrong.pem"), other.ExportSubjectPublicKeyInfoPem(), Ct);
        await File.WriteAllTextAsync(P("profile.yaml"), """
            schemaVersion: 2
            metadata:
              name: Approval test
            workspace:
              files:
                - path: managed.txt
                  content: approved
            """, Ct);
        await PortableBundle.PackAsync(P("profile.yaml"), P("bundle.zip"), Ct);
        await ApprovedProfiles.CreateAsync("pc-1", 1, P("bundle.zip"), P("private.pem"), P("one.wsa"), Ct);
        var package = await ApprovedProfiles.ReadPackageAsync(P("one.wsa"), Ct);
        var modified = package.ToArray();
        modified[^1] ^= 1;
        await Assert.ThrowsAsync<InvalidDataException>(() => ApprovedProfiles.StageAsync(P("agent"), "pc-1", modified, P("public.pem"), Ct));
        await Assert.ThrowsAsync<InvalidDataException>(() => ApprovedProfiles.StageAsync(P("agent"), "pc-1", package, P("wrong.pem"), Ct));
        await Assert.ThrowsAsync<InvalidDataException>(() => ApprovedProfiles.StageAsync(P("agent"), "pc-2", package, P("public.pem"), Ct));
        Assert.False(Directory.Exists(P("agent")));
        var receipt = await ApprovedProfiles.StageAsync(P("agent"), "pc-1", package, P("public.pem"), Ct);
        Assert.Equal(1L, receipt.Revision);
        Assert.True(File.Exists(receipt.ProfilePath));
        Assert.False(File.Exists(Path.Combine(Path.GetDirectoryName(receipt.ProfilePath)!, "managed.txt")));
        Assert.Equal(package, await ApprovedProfiles.GetLatestAsync(P("agent"), "pc-1", Ct));
        await Assert.ThrowsAsync<InvalidDataException>(() => ApprovedProfiles.StageAsync(P("agent"), "pc-1", package, P("public.pem"), Ct));
        await ApprovedProfiles.CreateAsync("pc-1", 2, P("bundle.zip"), P("private.pem"), P("two.wsa"), Ct);
        var newer = await ApprovedProfiles.ReadPackageAsync(P("two.wsa"), Ct);
        Assert.Equal(2L, (await ApprovedProfiles.StageAsync(P("agent"), "pc-1", newer, P("public.pem"), Ct)).Revision);
        await Assert.ThrowsAsync<InvalidDataException>(() => ApprovedProfiles.StageAsync(P("agent"), "pc-1", package, P("public.pem"), Ct));
        Assert.Equal(newer, await ApprovedProfiles.GetLatestAsync(P("agent"), "pc-1", Ct));
    }
}
