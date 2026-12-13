using WinState.Domain.Configuration;
using WinState.Domain.Planning;
using WinState.Domain.Resources;

namespace WinState.Domain.Providers;

/// <summary>Версия исходного контракта провайдеров; не ABI для динамической загрузки DLL.</summary>
public static class ProviderContract
{
    public const int Version = 1;
    private const ProviderCapabilities KnownCapabilities = ProviderCapabilities.Capture | ProviderCapabilities.Apply |
        ProviderCapabilities.Rollback | ProviderCapabilities.Remove | ProviderCapabilities.Offline |
        ProviderCapabilities.MayRequireAdministrator | ProviderCapabilities.MayRequireReboot;

    public static void ValidateProvider(IStateProvider provider)
    {
        ArgumentNullException.ThrowIfNull(provider);
        if (!IsValidProviderId(provider.Id) || string.IsNullOrWhiteSpace(provider.DisplayName))
            throw new InvalidDataException("provider.identity.invalid");
        if ((provider.Capabilities & ~KnownCapabilities) != 0)
            throw new InvalidDataException("provider.capabilities.unknown");
        if (provider.Capabilities.HasFlag(ProviderCapabilities.Rollback) && provider is not IRollbackProvider)
            throw new InvalidDataException("provider.rollback.contract_missing");
    }

    public static bool IsValidProviderId(string? id) =>
        id is { Length: > 0 and <= 128 } && char.IsAsciiLetterOrDigit(id[0]) &&
        id.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_');

    public static void ValidateResource(string providerId, StateResource resource)
    {
        ArgumentNullException.ThrowIfNull(resource);
        if (!IsValidProviderId(providerId) || !string.Equals(providerId, resource.ProviderId, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("provider.resource.owner_mismatch");
        if (string.IsNullOrWhiteSpace(resource.ResourceType) || string.IsNullOrWhiteSpace(resource.Identity) ||
            !Enum.IsDefined(resource.State))
            throw new InvalidDataException("provider.resource.invalid");
    }

    // Общий структурный gate, также используется ядром перед построением execution graph.
    public static void ValidateAction(PlannedAction action)
    {
        ArgumentNullException.ThrowIfNull(action);
        ValidateResource(action.ProviderId, action.Resource);
        if (!Enum.IsDefined(action.Operation) || !Enum.IsDefined(action.Risk) ||
            !Enum.IsDefined(action.Status) || string.IsNullOrWhiteSpace(action.Id))
            throw new InvalidDataException("provider.action.invalid");
    }

    /// <summary>Проверка discovery не превращает ошибки чтения в отсутствие ресурсов.</summary>
    public static void ValidateDiscovery(IStateProvider provider, ProviderDiscoveryResult result)
    {
        ValidateProvider(provider);
        ArgumentNullException.ThrowIfNull(result);
        foreach (var resource in result.Resources) ValidateResource(provider.Id, resource);
        if (result.Diagnostics.Any(item => string.IsNullOrWhiteSpace(item.Code)))
            throw new InvalidDataException("provider.diagnostic.invalid");
    }

    /// <summary>Проверка действий стороннего провайдера до передачи в движок.</summary>
    public static void ValidatePlan(IStateProvider provider, IReadOnlyCollection<PlannedAction> actions)
    {
        ValidateProvider(provider);
        ArgumentNullException.ThrowIfNull(actions);
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var action in actions)
        {
            ValidateAction(action);
            if (!string.Equals(provider.Id, action.ProviderId, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("provider.action.owner_mismatch");
            if (!ids.Add(action.Id) || string.IsNullOrWhiteSpace(action.Explanation) ||
                action.Status != ActionStatus.Pending)
                throw new InvalidDataException("provider.action.invalid");
            if (action.SupportsRollback && (!provider.Capabilities.HasFlag(ProviderCapabilities.Rollback) ||
                provider is not IRollbackProvider))
                throw new InvalidDataException("provider.action.rollback_unsupported");
            if (action.Operation is not (ActionType.NoOp or ActionType.Manual or ActionType.Unsupported) &&
                !provider.Capabilities.HasFlag(ProviderCapabilities.Apply))
                throw new InvalidDataException("provider.action.apply_unsupported");
        }
    }
}
