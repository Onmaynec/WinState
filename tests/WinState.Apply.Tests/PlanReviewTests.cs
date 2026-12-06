using WinState.App;
using WinState.Apply;
using Xunit;

namespace WinState.Apply.Tests;

public sealed class PlanReviewTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task UnifiedApplyRejectsStaleReviewAndAcceptsFreshReview(bool changeResource)
    {
        var root = Path.Combine(Path.GetTempPath(), $"winstate-reviewed-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        var path = Path.Combine(root, "profile.yaml");
        var target = Path.Combine(root, "target.txt");
        var home = Path.Combine(root, "home");
        const string yaml = """
            schemaVersion: 2
            metadata:
              name: Reviewed workspace
            workspace:
              files:
                - path: target.txt
                  content: first
            """;
        try
        {
            await File.WriteAllTextAsync(path, yaml);
            await using var application = WinStateApplication.Create(home, root, quiet: true);
            var token = CancellationToken.None;
            var plan = await application.PlanUnifiedApplyAsync(path, null, token);
            Assert.True(plan.Validation.IsValid);
            Assert.True(plan.IsSupported);
            Assert.Single(plan.Plan.OrderedActions);
            var reviewed = PlanReviewFingerprint.ForProfile(plan);
            Assert.Equal(reviewed, PlanReviewFingerprint.ForProfile(
                await application.PlanUnifiedApplyAsync(path, null, token)));

            if (changeResource) await File.WriteAllTextAsync(target, "external");
            else await File.WriteAllTextAsync(path, yaml.Replace("first", "second", StringComparison.Ordinal));

            var exception = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                application.ApplyReviewedUnifiedAsync(path, null, reviewed, new ApplyEngineOptions(), token));
            Assert.Contains("План изменился после просмотра", exception.Message);
            Assert.Equal(changeResource, File.Exists(target));
            if (changeResource) Assert.Equal("external", await File.ReadAllTextAsync(target));
            Assert.Empty(await application.ListTransactionsAsync(token));

            var fresh = PlanReviewFingerprint.ForProfile(await application.PlanUnifiedApplyAsync(path, null, token));
            Assert.NotEqual(reviewed, fresh);
            var result = await application.ApplyReviewedUnifiedAsync(path, null, fresh, new ApplyEngineOptions(), token);
            Assert.True(result.Succeeded);
            Assert.Equal(changeResource ? "first" : "second", await File.ReadAllTextAsync(target));
            var rollback = await application.RollbackUnifiedApplyAsync(result.ManifestPath, token);
            Assert.True(rollback.RolledBack);
            Assert.Equal(changeResource, File.Exists(target));
            if (changeResource) Assert.Equal("external", await File.ReadAllTextAsync(target));
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public async Task WorkspaceRejectsChangedSourceBeforeMutation()
    {
        var root = Path.Combine(Path.GetTempPath(), $"winstate-reviewed-workspace-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        var path = Path.Combine(root, "workspace.json");
        var source = Path.Combine(root, "source.txt");
        var target = Path.Combine(root, "target.txt");
        var home = Path.Combine(root, "home");
        try
        {
            await File.WriteAllTextAsync(path, """
                {
                  "schemaVersion": 1,
                  "name": "Reviewed source",
                  "files": [{"path":"target.txt","source":"source.txt"}]
                }
                """);
            await File.WriteAllTextAsync(source, "original");
            var token = CancellationToken.None;
            var workflow = new WorkspaceControlWorkflow(home);
            var review = await workflow.ReviewAsync(path, null, token);
            Assert.NotNull(review.Fingerprint);
            Assert.Equal(review.Fingerprint, (await workflow.ReviewAsync(path, null, token)).Fingerprint);
            await File.WriteAllTextAsync(source, "changed");
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                workflow.ApplyReviewedAsync(path, review.Fingerprint!, false, false, null, token));
            Assert.False(File.Exists(target));
            var fresh = await workflow.ReviewAsync(path, null, token);
            Assert.NotNull(fresh.Fingerprint);
            Assert.NotEqual(review.Fingerprint, fresh.Fingerprint);
            var result = await workflow.ApplyReviewedAsync(path, fresh.Fingerprint!, false, false, null, token);
            Assert.True(result.Succeeded);
            Assert.Equal("changed", await File.ReadAllTextAsync(target));
        }
        finally { Directory.Delete(root, true); }
    }
}
