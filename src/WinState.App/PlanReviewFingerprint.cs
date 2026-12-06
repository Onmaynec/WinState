using System.Security.Cryptography;
using System.Text.Json;
using WinState.Core.Profiles;
using WinState.Domain.Planning;

namespace WinState.App;

/// <summary>Привязывает интерактивное подтверждение к конкретным входам и действиям.
/// Отпечаток не является подписью и не заменяет проверку ресурсов перед мутацией.</summary>
public static class PlanReviewFingerprint
{
    public static string ForProfile(UnifiedApplyPlanReport report)
    {
        if (!report.Validation.IsValid || !report.IsSupported)
            throw new InvalidOperationException("Нельзя подтвердить невалидный или недоступный план.");
        return Hash(new
        {
            Scope = "profile",
            Path = report.Loaded.SourceGraph!.RootPath,
            Inputs = ProfileLockFile.Create(report.Loaded),
            Actions = report.Plan.OrderedActions
        });
    }

    internal static string ForWorkspace(string path, string name, IReadOnlyList<PlannedAction> actions)
        => Hash(new { Scope = "workspace", Path = Path.GetFullPath(path), Name = name, Actions = actions });

    internal static void RequireMatch(string expected, string actual)
    {
        if (!string.Equals(expected, actual, StringComparison.Ordinal))
            throw new InvalidOperationException(
                "План изменился после просмотра. Изменения не применены; постройте и подтвердите новый план.");
    }

    private static string Hash<T>(T value)
        => Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(value)));
}
