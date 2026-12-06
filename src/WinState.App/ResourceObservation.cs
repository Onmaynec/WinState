using System.Text;
using WinState.Domain.Planning;
using WinState.Domain.Resources;

namespace WinState.App;

/// <summary>Состояние соответствия ресурса относительно декларативного профиля, без значений и команд.</summary>
public sealed record ResourceObservation(string Id, string Provider, string ResourceType, string Resource,
    string Status, string? Operation, string? Risk)
{
    public const string Matched = "matched";
    public const string Drift = "drift";
    public const string Blocked = "blocked";
    public const string Unknown = "unknown";

    internal static ResourceObservation Create(StateResource resource, string status, string? operation = null, string? risk = null)
    {
        var identity = resource.ProviderId == "workspace" && !OperatingSystem.IsWindows()
            ? resource.Identity : resource.Identity.ToUpperInvariant();
        var id = SnapshotFiles.Sha256(Encoding.UTF8.GetBytes(resource.ProviderId + "\n" + resource.ResourceType + "\n" + identity));
        var label = new[] { "id", "name", "path" }.Select(key => resource.Properties.GetValueOrDefault(key))
            .FirstOrDefault(value => value is { IsSecret: false, Value: not null })?.Value ?? resource.Identity;
        if (resource.Properties.TryGetValue("scope", out var scope) && scope is { IsSecret: false, Value: not null })
            label = scope.Value + ":" + label;
        return new(id, resource.ProviderId, resource.ResourceType, label, status, operation, risk);
    }

    internal static void Append(ICollection<ResourceObservation>? observations, IEnumerable<StateResource> resources,
        IReadOnlyCollection<PlannedAction>? actions)
    {
        if (observations is null) return;
        var index = (actions ?? []).GroupBy(action => (action.Resource.ResourceType, action.Resource.NormalizedIdentity),
            ResourceKeyComparer.Instance).ToDictionary(group => group.Key, group => group.ToArray(), ResourceKeyComparer.Instance);
        foreach (var resource in resources)
        {
            if (actions is null) { observations.Add(Create(resource, Unknown)); continue; }
            if (!index.TryGetValue((resource.ResourceType, resource.NormalizedIdentity), out var matches))
            { observations.Add(Create(resource, Matched)); continue; }
            var action = matches.FirstOrDefault(item => item.Operation is ActionType.Manual or ActionType.Unsupported)
                ?? matches.FirstOrDefault(item => item.Operation != ActionType.NoOp);
            observations.Add(action is null ? Create(resource, Matched) : Create(resource,
                action.Operation is ActionType.Manual or ActionType.Unsupported ? Blocked : Drift,
                action.Operation.ToString(), action.Risk.ToString()));
        }
    }

    private sealed class ResourceKeyComparer : IEqualityComparer<(string Type, string Identity)>
    {
        internal static ResourceKeyComparer Instance { get; } = new();
        public bool Equals((string Type, string Identity) x, (string Type, string Identity) y) =>
            StringComparer.OrdinalIgnoreCase.Equals(x.Type, y.Type) && StringComparer.OrdinalIgnoreCase.Equals(x.Identity, y.Identity);
        public int GetHashCode((string Type, string Identity) obj) => HashCode.Combine(
            StringComparer.OrdinalIgnoreCase.GetHashCode(obj.Type), StringComparer.OrdinalIgnoreCase.GetHashCode(obj.Identity));
    }
}
