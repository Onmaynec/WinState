using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using WinState.Core.Profiles;
using WinState.Domain.Configuration;
using WinState.Domain.Providers;
using WinState.Domain.Resources;
using YamlDotNet.Core;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace WinState.Providers.WindowsSettings;

/// <summary>Ограниченный набор настроек; ни произвольных команд, ни пользовательских путей назначения.</summary>
public sealed record WindowsSetting(string Kind, string Key, string Value, string? FontFace = null, int? FontSize = null);

public static class WindowsSettingsProfile
{
    public const string ProviderId = "windows.settings";
    public const string Power = "power";
    public const string Network = "network";
    public const string Terminal = "terminal";
    public const string Font = "font";
    private static readonly Regex Slug = new(@"^[a-z0-9][a-z0-9-]{0,47}$", RegexOptions.CultureInvariant);

    public static DesiredProviderState Load(LoadedProfile profile)
    {
        var graph = profile.SourceGraph ?? throw new InvalidDataException("Нет графа профиля.");
        var reader = new DeserializerBuilder().WithNamingConvention(CamelCaseNamingConvention.Instance)
            .IgnoreUnmatchedProperties().Build();
        var items = new Dictionary<string, WindowsSetting>(StringComparer.OrdinalIgnoreCase);
        foreach (var layer in graph.Layers)
        {
            SettingsDocument? doc;
            try { doc = reader.Deserialize<RootDocument>(layer.Yaml)?.WindowsSettings; }
            catch (YamlException exception) { throw new InvalidDataException($"Некорректная секция windowsSettings в {layer.Origin}.", exception); }
            if (doc is null) continue;
            if (doc.Power is not null)
                Add(new(Power, "active", GuidToken(Expand(doc.Power.ActiveScheme))));
            foreach (var item in doc.Network)
            {
                var family = Expand(item.Family).ToLowerInvariant() switch
                {
                    "ipv4" => "IPv4", "ipv6" => "IPv6",
                    _ => throw new InvalidDataException("network.family: ожидается IPv4 или IPv6.")
                };
                Add(new(Network, GuidToken(Expand(item.AdapterId)) + "/" + family, MetricToken(Expand(item.Metric))));
            }
            foreach (var item in doc.Terminal)
            {
                var size = Expand(item.FontSize ?? "12");
                if (!int.TryParse(size, NumberStyles.None, CultureInfo.InvariantCulture, out var fontSize))
                    throw new InvalidDataException("terminal.fontSize: ожидается целое число.");
                Add(new(Terminal, Expand(item.Id).ToLowerInvariant(), Expand(item.Shell ?? "powershell").ToLowerInvariant(),
                    Expand(item.FontFace ?? "Cascadia Mono"), fontSize));
            }
            foreach (var item in doc.Fonts)
                Add(new(Font, Expand(item.Name), "present"));
        }
        return new DesiredProviderState(items.Values.OrderBy(item => Identity(item), StringComparer.OrdinalIgnoreCase)
            .Select(ToResource).ToArray());

        string Expand(string? value) => graph.Expand(value ?? string.Empty).Trim();
        void Add(WindowsSetting item)
        {
            Validate(item);
            items[Identity(item)] = item;
        }
    }

    public static string Identity(WindowsSetting setting) => setting.Kind + ":" + setting.Key;

    public static StateResource ToResource(WindowsSetting setting)
    {
        Validate(setting);
        return new StateResource
        {
            ProviderId = ProviderId, ResourceType = "windows.settings." + setting.Kind,
            Identity = Identity(setting), State = DesiredState.Configured,
            Properties = new Dictionary<string, StateValue> { ["setting"] = StateValue.From(JsonSerializer.Serialize(setting)) }
        };
    }

    public static WindowsSetting FromResource(StateResource resource)
    {
        if (resource.ProviderId != ProviderId || resource.State != DesiredState.Configured ||
            !resource.Properties.TryGetValue("setting", out var value) || value.IsSecret || value.Value is null)
            throw new InvalidDataException("Некорректный ресурс Windows Settings.");
        var setting = JsonSerializer.Deserialize<WindowsSetting>(value.Value)
            ?? throw new InvalidDataException("Некорректная настройка Windows.");
        Validate(setting);
        if (resource.ResourceType != "windows.settings." + setting.Kind || resource.Identity != Identity(setting))
            throw new InvalidDataException("Идентификатор настройки не соответствует содержимому.");
        return setting;
    }

    public static string DesiredValue(WindowsSetting setting)
    {
        Validate(setting);
        if (setting.Kind != Terminal) return setting.Value;
        // Фрагмент с фиксированным shell и уникальным GUID. Не модифицирует существующие профили.
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes("WinState.Terminal:" + setting.Key));
        var guid = new Guid(hash.AsSpan(0, 16));
        var profile = new
        {
            guid = guid.ToString("B"),
            name = "WinState: " + setting.Key,
            commandline = setting.Value == "cmd" ? "%SystemRoot%\\System32\\cmd.exe" :
                "%SystemRoot%\\System32\\WindowsPowerShell\\v1.0\\powershell.exe",
            font = new { face = setting.FontFace, size = setting.FontSize }
        };
        return Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(new { profiles = new[] { profile } },
            new JsonSerializerOptions { WriteIndented = true }));
    }

    public static void Validate(WindowsSetting setting)
    {
        if (string.IsNullOrWhiteSpace(setting.Kind) || string.IsNullOrWhiteSpace(setting.Key)
            || string.IsNullOrWhiteSpace(setting.Value) ||
            (setting.Kind != Terminal && (setting.FontFace is not null || setting.FontSize is not null)))
            throw new InvalidDataException("Некорректные поля windowsSettings.");
        switch (setting.Kind)
        {
            case Power when setting.Key == "active" && GuidToken(setting.Value) == setting.Value:
                return;
            case Network:
                var parts = setting.Key.Split('/');
                if (parts.Length == 2 && GuidToken(parts[0]) == parts[0] &&
                    (parts[1] is "IPv4" or "IPv6") && MetricToken(setting.Value) == setting.Value) return;
                break;
            case Terminal when Slug.IsMatch(setting.Key) && (setting.Value is "cmd" or "powershell")
                && ValidName(setting.FontFace) && setting.FontSize is >= 6 and <= 72:
                return;
            case Font when ValidName(setting.Key) && setting.Value == "present":
                return;
        }
        throw new InvalidDataException($"Недопустимая настройка Windows: {setting.Kind}.");
    }

    public static string GuidToken(string value) => Guid.TryParse(value, out var guid) && guid != Guid.Empty
        ? guid.ToString("D") : throw new InvalidDataException("Ожидается непустой GUID схемы питания или адаптера.");

    public static string MetricToken(string value)
    {
        if (value.Equals("automatic", StringComparison.OrdinalIgnoreCase)) return "automatic";
        return uint.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var metric) && metric is >= 1 and <= 9999
            ? metric.ToString(CultureInfo.InvariantCulture) : throw new InvalidDataException("Метрика: automatic или число 1–9999.");
    }

    private static bool ValidName(string? value) => !string.IsNullOrWhiteSpace(value) && value.Length <= 200
        && !value.Any(char.IsControl) && !value.Any(c => char.GetUnicodeCategory(c) == UnicodeCategory.Format);

    private sealed class RootDocument { public SettingsDocument? WindowsSettings { get; set; } }
    private sealed class SettingsDocument
    {
        public PowerDocument? Power { get; set; }
        public List<NetworkDocument> Network { get; set; } = [];
        public List<TerminalDocument> Terminal { get; set; } = [];
        public List<FontDocument> Fonts { get; set; } = [];
    }
    private sealed class PowerDocument { public string? ActiveScheme { get; set; } }
    private sealed class NetworkDocument
    {
        public string? AdapterId { get; set; }
        public string? Family { get; set; }
        public string? Metric { get; set; }
    }
    private sealed class TerminalDocument
    {
        public string? Id { get; set; }
        public string? Shell { get; set; }
        public string? FontFace { get; set; }
        public string? FontSize { get; set; }
    }
    private sealed class FontDocument { public string? Name { get; set; } }
}
