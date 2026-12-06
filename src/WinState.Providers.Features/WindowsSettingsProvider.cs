using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using WinState.Domain.Configuration;
using WinState.Domain.Planning;
using WinState.Domain.Providers;
using WinState.Domain.Resources;

namespace WinState.Providers.WindowsSettings;

public sealed record WindowsNetworkAdapter(string Id, string Name);
public sealed record WindowsSettingsInventory(string ActivePowerScheme, IReadOnlyList<string> PowerSchemes,
    IReadOnlyList<WindowsNetworkAdapter> NetworkAdapters, IReadOnlyList<string> RegisteredFonts, string TerminalFragmentsDirectory);

public sealed record WindowsSettingsCapture(IReadOnlyList<WindowsSetting> Settings, IReadOnlyList<string> Diagnostics);

public interface IWindowsSettingsClient
{
    bool IsSupported { get; }
    string GetTargetIdentity(WindowsSetting setting);
    Task<string?> ReadAsync(WindowsSetting setting, CancellationToken token);
    Task<bool> IsPowerSchemeAvailableAsync(string id, CancellationToken token);
    Task WriteAsync(WindowsSetting setting, string? expected, string? desired, CancellationToken token);
    Task<WindowsSettingsInventory> GetInventoryAsync(CancellationToken token);
    Task<WindowsSettingsCapture> CaptureAsync(CancellationToken token);
}

/// <summary>Целевой discovery, checkpoint и проверка результата для ограниченных Windows-настроек.</summary>
public sealed class WindowsSettingsProvider(IWindowsSettingsClient client) : IStateProvider, IRollbackProvider
{
    public string Id => WindowsSettingsProfile.ProviderId;
    public string DisplayName => "Windows Settings";
    public bool IsSupported => client.IsSupported;
    public ProviderCapabilities Capabilities => ProviderCapabilities.Capture | ProviderCapabilities.Apply | ProviderCapabilities.Rollback |
        ProviderCapabilities.MayRequireAdministrator;
    private sealed record Checkpoint(WindowsSetting Setting, string Target, string? Before, string After);

    public Task<WindowsSettingsInventory> GetInventoryAsync(CancellationToken token) => client.GetInventoryAsync(token);

    public Task<ProviderDiscoveryResult> DiscoverAsync(ProviderContext context, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        return Task.FromResult(new ProviderDiscoveryResult([], IsSupported ? [] :
            [new ProviderDiagnostic("windows.settings.unsupported", "Доступно только в Windows.", true)]));
    }

    public async Task<IReadOnlyCollection<PlannedAction>> PlanAsync(DesiredProviderState desiredState,
        CurrentProviderState currentState, PlanningContext context, CancellationToken token)
    {
        if (!IsSupported) throw new PlatformNotSupportedException("Windows Settings доступен только в Windows.");
        var result = new List<PlannedAction>();
        foreach (var resource in desiredState.Resources.Where(item => item.ProviderId == Id))
        {
            token.ThrowIfCancellationRequested();
            var setting = WindowsSettingsProfile.FromResource(resource);
            var desired = WindowsSettingsProfile.DesiredValue(setting);
            var current = await client.ReadAsync(setting, token);
            if (current == desired) continue;
            string? blocked = setting.Kind switch
            {
                WindowsSettingsProfile.Font => "Требуемый зарегистрированный шрифт отсутствует. Установите его вручную.",
                WindowsSettingsProfile.Terminal when current is not null => "Фрагмент уже существует с другим содержимым; перезапись запрещена.",
                WindowsSettingsProfile.Power when current is null => "Не удалось определить действующую схему питания.",
                WindowsSettingsProfile.Network when current is null => "Указанный интерфейс или семейство адресов недоступны.",
                _ => null
            };
            if (setting.Kind == WindowsSettingsProfile.Power && blocked is null &&
                !await client.IsPowerSchemeAvailableAsync(desired, token))
                blocked = "Схема питания не установлена.";
            var operation = blocked is not null ? ActionType.Unsupported :
                setting.Kind == WindowsSettingsProfile.Terminal ? ActionType.Create : ActionType.Modify;
            var risk = setting.Kind switch
            {
                WindowsSettingsProfile.Network => RiskLevel.Critical,
                WindowsSettingsProfile.Power => RiskLevel.Medium,
                _ => RiskLevel.Low
            };
            result.Add(new PlannedAction
            {
                Id = ActionId(setting), ProviderId = Id, Resource = resource, Operation = operation,
                Risk = risk, RequiresAdministrator = setting.Kind is WindowsSettingsProfile.Power or WindowsSettingsProfile.Network,
                SupportsRollback = blocked is null,
                CurrentProperties = new Dictionary<string, StateValue> { ["value"] = StateValue.From(current), ["target"] = StateValue.From(client.GetTargetIdentity(setting)) },
                DesiredProperties = new Dictionary<string, StateValue> { ["value"] = StateValue.From(desired) },
                Explanation = blocked ?? (setting.Kind switch
                {
                    WindowsSettingsProfile.Power => $"Схема питания: {current} → {desired}.",
                    WindowsSettingsProfile.Network => $"Метрика {setting.Key}: {current} → {desired} (ActiveStore).",
                    _ => $"Создать отдельный профиль Terminal WinState: {setting.Key}."
                })
            });
        }
        return result;
    }

    public async Task ValidateBeforeApplyAsync(PlannedAction action, CancellationToken token)
    {
        var setting = ValidateAction(action);
        RequireTarget(setting, Target(action.CurrentProperties));
        var actual = await client.ReadAsync(setting, token);
        if (actual != Value(action.CurrentProperties) || actual == WindowsSettingsProfile.DesiredValue(setting))
            throw new InvalidOperationException("Настройка Windows изменилась после планирования; построите новый план.");
        if (setting.Kind == WindowsSettingsProfile.Power &&
            !await client.IsPowerSchemeAvailableAsync(setting.Value, token))
            throw new InvalidOperationException("Целевая схема питания недоступна.");
    }

    public async Task<RollbackPreparationResult> PrepareRollbackAsync(PlannedAction action,
        ProviderExecutionContext context, CancellationToken token)
    {
        await ValidateBeforeApplyAsync(action, token);
        var setting = ValidateAction(action);
        var before = Value(action.CurrentProperties);
        var checkpoint = new Checkpoint(setting, Target(action.CurrentProperties), before, WindowsSettingsProfile.DesiredValue(setting));
        Directory.CreateDirectory(context.BackupDirectory);
        var path = Path.Combine(context.BackupDirectory, action.Id + ".json");
        await File.WriteAllTextAsync(path, JsonSerializer.Serialize(checkpoint), token);
        return new RollbackPreparationResult(true, path, "Создан checkpoint настройки Windows.");
    }

    public async Task ValidateCheckpointAsync(PlannedAction action, string backupReference, CancellationToken token)
    {
        var checkpoint = await ReadCheckpointAsync(backupReference, token);
        if (checkpoint.Setting != ValidateAction(action) || checkpoint.Target != Target(action.CurrentProperties) || checkpoint.Before != Value(action.CurrentProperties)
            || checkpoint.After != Value(action.DesiredProperties))
            throw new InvalidDataException("Checkpoint настройки Windows не соответствует плану.");
    }

    public async Task<ActionExecutionResult> ApplyAsync(PlannedAction action, ProviderExecutionContext context, CancellationToken token)
    {
        await ValidateBeforeApplyAsync(action, token);
        var setting = ValidateAction(action);
        await client.WriteAsync(setting, Value(action.CurrentProperties), WindowsSettingsProfile.DesiredValue(setting), token);
        return new ActionExecutionResult(ActionStatus.Succeeded, "Настройка передана системному API.", []);
    }

    public async Task<VerificationResult> VerifyAsync(PlannedAction action, ProviderExecutionContext context, CancellationToken token)
    {
        var setting = ValidateAction(action);
        RequireTarget(setting, Target(action.CurrentProperties));
        var matches = await client.ReadAsync(setting, token) == WindowsSettingsProfile.DesiredValue(setting);
        return new VerificationResult(matches, matches ? "Настройка подтверждена." : "Настройка не соответствует плану.");
    }

    public async Task<RollbackExecutionResult> RollbackAsync(RollbackAction action, ProviderExecutionContext context, CancellationToken token)
    {
        var cp = await ReadCheckpointAsync(action.BackupReference, token);
        if (action.ActionId != ActionId(cp.Setting) || action.ProviderId != Id)
            throw new InvalidDataException("Checkpoint принадлежит другому действию.");
        RequireTarget(cp.Setting, cp.Target);
        var current = await client.ReadAsync(cp.Setting, token);
        if (current == cp.Before) return new RollbackExecutionResult(true, "Исходное состояние уже восстановлено.");
        if (current != cp.After)
            return new RollbackExecutionResult(false, "Настройка изменена вне транзакции; автоматический откат остановлен.");
        await client.WriteAsync(cp.Setting, cp.After, cp.Before, token);
        var verified = await client.ReadAsync(cp.Setting, token) == cp.Before;
        return new RollbackExecutionResult(verified, verified ? "Исходное состояние проверено." : "Откат не подтверждён.");
    }

    private static WindowsSetting ValidateAction(PlannedAction action)
    {
        var setting = WindowsSettingsProfile.FromResource(action.Resource);
        var before = Value(action.CurrentProperties);
        if (action.ProviderId != WindowsSettingsProfile.ProviderId || action.Id != ActionId(setting)
            || setting.Kind == WindowsSettingsProfile.Font ||
            action.Operation != (setting.Kind == WindowsSettingsProfile.Terminal ? ActionType.Create : ActionType.Modify) ||
            !action.SupportsRollback || Value(action.DesiredProperties) != WindowsSettingsProfile.DesiredValue(setting))
            throw new InvalidDataException("Недопустимое действие Windows Settings.");
        ValidateBeforeValue(setting, before);
        _ = Target(action.CurrentProperties);
        return setting;
    }

    private static void ValidateBeforeValue(WindowsSetting setting, string? before)
    {
        if (setting.Kind == WindowsSettingsProfile.Terminal && before is null) return;
        if (setting.Kind == WindowsSettingsProfile.Power && before is not null && WindowsSettingsProfile.GuidToken(before) == before) return;
        if (setting.Kind == WindowsSettingsProfile.Network && before is not null && WindowsSettingsProfile.MetricToken(before) == before) return;
        throw new InvalidDataException("Невозможно безопасно восстановить исходную настройку.");
    }

    private static async Task<Checkpoint> ReadCheckpointAsync(string path, CancellationToken token)
    {
        if (new FileInfo(path).Length > 128 * 1024) throw new InvalidDataException("Checkpoint слишком большой.");
        var cp = JsonSerializer.Deserialize<Checkpoint>(await File.ReadAllTextAsync(path, token))
            ?? throw new InvalidDataException("Checkpoint Windows Settings повреждён.");
        if (cp.Setting is null || string.IsNullOrWhiteSpace(cp.Target)) throw new InvalidDataException("Неполный checkpoint.");
        WindowsSettingsProfile.Validate(cp.Setting);
        if (cp.Setting.Kind == WindowsSettingsProfile.Font || cp.After != WindowsSettingsProfile.DesiredValue(cp.Setting))
            throw new InvalidDataException("Некорректная настройка в checkpoint.");
        ValidateBeforeValue(cp.Setting, cp.Before);
        return cp;
    }

    private void RequireTarget(WindowsSetting setting, string target)
    {
        if (!string.Equals(client.GetTargetIdentity(setting), target, StringComparison.Ordinal))
            throw new InvalidOperationException("Checkpoint или план относится к другой машине/пользователю.");
    }

    private static string Target(IReadOnlyDictionary<string, StateValue> properties)
        => properties.TryGetValue("target", out var value) && !value.IsSecret && !string.IsNullOrWhiteSpace(value.Value)
            ? value.Value! : throw new InvalidDataException("В плане отсутствует идентификатор назначения.");

    private static string? Value(IReadOnlyDictionary<string, StateValue> properties)
        => properties.TryGetValue("value", out var value) && !value.IsSecret
            ? value.Value : throw new InvalidDataException("В плане отсутствует значение Windows Settings.");

    private static string ActionId(WindowsSetting setting) => "winsetting-" + Convert.ToHexString(
        SHA256.HashData(Encoding.UTF8.GetBytes(WindowsSettingsProfile.Identity(setting).ToLowerInvariant())).AsSpan(0, 12)).ToLowerInvariant();
}
