using System.Diagnostics;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Win32;
using WinState.Domain.Providers;

namespace WinState.Providers.WindowsSettings;

/// <summary>Только фиксированные системные команды и ограниченная директория фрагментов текущего пользователя.</summary>
public sealed class WindowsSettingsClient : IWindowsSettingsClient
{
    private static readonly Regex GuidPattern = new(@"[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}",
        RegexOptions.CultureInvariant);
    private const int MaxFragmentLength = 64 * 1024;
    private const string FontsKey = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Fonts";
    private readonly string? _fragmentsOverride;

    public WindowsSettingsClient() { }

    // Для интеграционных тестов файлового адаптера: системные пути остаются неизменными в production.
    internal WindowsSettingsClient(string fragmentsDirectory) => _fragmentsOverride = Path.GetFullPath(fragmentsDirectory);

    public bool IsSupported => OperatingSystem.IsWindows();

    private string FragmentsDirectory
    {
        get
        {
            if (_fragmentsOverride is not null) return _fragmentsOverride;
            var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (string.IsNullOrWhiteSpace(local)) throw new InvalidOperationException("Не найден LocalApplicationData текущего пользователя.");
            return Path.GetFullPath(Path.Combine(local, "Microsoft", "Windows Terminal", "Fragments", "WinState"));
        }
    }

    public string GetTargetIdentity(WindowsSetting setting)
    {
        WindowsSettingsProfile.Validate(setting);
        if (_fragmentsOverride is not null && setting.Kind == WindowsSettingsProfile.Terminal)
            return HashIdentity(_fragmentsOverride);
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("Windows Settings доступен только в Windows.");
        return GetWindowsTargetIdentity(setting);
    }

    [SupportedOSPlatform("windows")]
    private string GetWindowsTargetIdentity(WindowsSetting setting)
    {
        using var root = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
        using var key = root.OpenSubKey(@"SOFTWARE\Microsoft\Cryptography");
        var machine = key?.GetValue("MachineGuid") as string;
        if (string.IsNullOrWhiteSpace(machine)) throw new InvalidOperationException("Не удалось определить идентификатор машины.");
        if (setting.Kind != WindowsSettingsProfile.Terminal) return HashIdentity(machine);
        using var identity = WindowsIdentity.GetCurrent();
        var sid = identity.User?.Value ?? throw new InvalidOperationException("Не найден SID текущего пользователя.");
        return HashIdentity(machine + "|" + sid + "|" + FragmentsDirectory.ToUpperInvariant());
    }

    private static string HashIdentity(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

    public async Task<string?> ReadAsync(WindowsSetting setting, CancellationToken token)
    {
        EnsureSupported();
        WindowsSettingsProfile.Validate(setting);
        token.ThrowIfCancellationRequested();
        return setting.Kind switch
        {
            WindowsSettingsProfile.Power => await GetActiveSchemeAsync(token),
            WindowsSettingsProfile.Network => await ReadMetricAsync(setting, token),
            WindowsSettingsProfile.Terminal => await ReadFragmentAsync(FragmentPath(setting), token),
            WindowsSettingsProfile.Font => GetFonts().Contains(setting.Key, StringComparer.OrdinalIgnoreCase) ? "present" : null,
            _ => throw new InvalidDataException("Неизвестный вид настройки.")
        };
    }

    public async Task<bool> IsPowerSchemeAvailableAsync(string id, CancellationToken token)
        => (await GetPowerSchemesAsync(token)).Contains(WindowsSettingsProfile.GuidToken(id), StringComparer.Ordinal);

    public async Task WriteAsync(WindowsSetting setting, string? expected, string? desired, CancellationToken token)
    {
        EnsureSupported();
        WindowsSettingsProfile.Validate(setting);
        if (expected == desired) return;
        if (await ReadAsync(setting, token) != expected)
            throw new InvalidOperationException("Настройка изменилась перед записью.");
        token.ThrowIfCancellationRequested();
        switch (setting.Kind)
        {
            case WindowsSettingsProfile.Power:
                if (desired is null || !await IsPowerSchemeAvailableAsync(desired, token))
                    throw new InvalidOperationException("Схема питания недоступна.");
                if (await GetActiveSchemeAsync(token) != expected) throw new InvalidOperationException("Активная схема изменилась.");
                await RunAsync(SystemExecutable("powercfg.exe"), ["/setactive", WindowsSettingsProfile.GuidToken(desired)], token);
                break;
            case WindowsSettingsProfile.Network:
                if (expected is null || desired is null) throw new InvalidDataException("Нет исходной или целевой метрики.");
                await SetMetricAsync(setting, expected, desired, token);
                break;
            case WindowsSettingsProfile.Terminal:
                await WriteFragmentAsync(setting, expected, desired, token);
                break;
            default:
                throw new InvalidOperationException("Эта настройка доступна только для чтения.");
        }
    }

    public async Task<WindowsSettingsInventory> GetInventoryAsync(CancellationToken token)
    {
        EnsureSupported();
        var active = await GetActiveSchemeAsync(token);
        var schemes = await GetPowerSchemesAsync(token);
        var output = await RunPowerShellAsync("""
            Get-NetAdapter -IncludeHidden | ForEach-Object {
                if ($_.InterfaceGuid) {
                    [pscustomobject]@{Id=([guid]$_.InterfaceGuid).ToString('D');Name=$_.Name}
                }
            } | ConvertTo-Json -Compress
            """, token, netAdapter: true);
        // PowerShell 5.1 не поддерживает -AsArray; JSON может быть объектом или массивом.
        var adapters = new List<WindowsNetworkAdapter>();
        if (!string.IsNullOrWhiteSpace(output))
        {
            using var json = JsonDocument.Parse(output);
            var values = json.RootElement.ValueKind == JsonValueKind.Array
                ? json.RootElement.EnumerateArray().ToArray() : [json.RootElement];
            foreach (var item in values)
            {
                var id = WindowsSettingsProfile.GuidToken(item.GetProperty("Id").GetString() ?? "");
                var name = item.GetProperty("Name").GetString() ?? "";
                adapters.Add(new(id, name));
            }
        }
        return new WindowsSettingsInventory(active, schemes,
            adapters.OrderBy(adapter => adapter.Id, StringComparer.Ordinal).ToArray(),
            GetFonts(), FragmentsDirectory);
    }

    public async Task<WindowsSettingsCapture> CaptureAsync(CancellationToken token)
    {
        EnsureSupported();
        var settings = new List<WindowsSetting>();
        var diagnostics = new List<string>();
        settings.Add(new(WindowsSettingsProfile.Power, "active", await GetActiveSchemeAsync(token)));
        foreach (var name in GetFonts())
            Add(new(WindowsSettingsProfile.Font, name, "present"));

        // Один read-only запрос вместо запуска PowerShell для каждого адаптера. Loopback без GUID не управляется.
        var output = await RunPowerShellAsync("""
            $adapters = @(Get-NetAdapter -IncludeHidden | Where-Object { $_.InterfaceGuid })
            $interfaces = @(Get-NetIPInterface -PolicyStore ActiveStore)
            $rows = @(foreach ($ip in $interfaces) {
                $matches = @($adapters | Where-Object { $_.ifIndex -eq $ip.InterfaceIndex })
                if ($matches.Count -ne 1) { continue }
                $id = ([guid]$matches[0].InterfaceGuid).ToString('D')
                if (@($adapters | Where-Object { ([guid]$_.InterfaceGuid).ToString('D') -eq $id }).Count -ne 1) { continue }
                $family = [string]$ip.AddressFamily
                $metric = if ($ip.AutomaticMetric -eq 'Enabled') { 'automatic' } elseif ($ip.AutomaticMetric -eq 'Disabled') { [string]$ip.InterfaceMetric } else { '' }
                [pscustomobject]@{Id=$id;Family=$family;Metric=$metric}
            })
            ConvertTo-Json -InputObject $rows -Compress
            """, token, netAdapter: true);
        using (var json = JsonDocument.Parse(output))
        {
            var rows = json.RootElement.EnumerateArray().Select(row => new WindowsSetting(WindowsSettingsProfile.Network,
                (row.GetProperty("Id").GetString() ?? "") + "/" + (row.GetProperty("Family").GetString() ?? ""),
                row.GetProperty("Metric").GetString() ?? ""));
            foreach (var group in rows.GroupBy(item => item.Key, StringComparer.OrdinalIgnoreCase))
            {
                if (group.Count() == 1) Add(group.Single());
                else diagnostics.Add("Пропущен неоднозначный IP-интерфейс.");
            }
        }
        RejectReparsePoints(FragmentsDirectory);
        if (Directory.Exists(FragmentsDirectory))
        {
            foreach (var path in Directory.EnumerateFiles(FragmentsDirectory, "winstate-*.json").OrderBy(path => path, StringComparer.OrdinalIgnoreCase))
            {
                token.ThrowIfCancellationRequested();
                try
                {
                    var slug = Path.GetFileNameWithoutExtension(path)["winstate-".Length..];
                    var raw = await ReadFragmentAsync(path, token);
                    if (raw is null) throw new InvalidDataException("Фрагмент исчез.");
                    using var json = JsonDocument.Parse(Convert.FromBase64String(raw));
                    var profile = json.RootElement.GetProperty("profiles")[0];
                    var shell = profile.GetProperty("commandline").GetString() == "%SystemRoot%\\System32\\cmd.exe" ? "cmd" : "powershell";
                    var font = profile.GetProperty("font");
                    var setting = new WindowsSetting(WindowsSettingsProfile.Terminal, slug, shell,
                        font.GetProperty("face").GetString(), font.GetProperty("size").GetInt32());
                    // Проверяем точное каноническое содержимое, не экспортируем чужие команды или произвольный JSON.
                    if (WindowsSettingsProfile.DesiredValue(setting) != raw) throw new InvalidDataException("Неканонический фрагмент.");
                    Add(setting);
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException or
                    InvalidOperationException or JsonException or KeyNotFoundException or FormatException or ArgumentException or IndexOutOfRangeException)
                {
                    diagnostics.Add("Пропущен чужой, изменённый или недоступный Terminal-фрагмент.");
                }
            }
        }
        return new WindowsSettingsCapture(settings, diagnostics);

        void Add(WindowsSetting setting)
        {
            try { WindowsSettingsProfile.Validate(setting); settings.Add(setting); }
            catch (InvalidDataException) { diagnostics.Add("Пропущена неподдерживаемая настройка " + setting.Kind + "."); }
        }
    }

    private static string SystemExecutable(string name) => Path.Combine(Environment.SystemDirectory, name);

    private static async Task<string> GetActiveSchemeAsync(CancellationToken token)
    {
        var output = await RunAsync(SystemExecutable("powercfg.exe"), ["/getactivescheme"], token);
        var match = GuidPattern.Match(output);
        return match.Success ? WindowsSettingsProfile.GuidToken(match.Value)
            : throw new InvalidDataException("powercfg не вернул GUID активной схемы.");
    }

    private static async Task<IReadOnlyList<string>> GetPowerSchemesAsync(CancellationToken token)
    {
        var output = await RunAsync(SystemExecutable("powercfg.exe"), ["/list"], token);
        var values = output.Split(['\r','\n'], StringSplitOptions.RemoveEmptyEntries)
            .Select(line => GuidPattern.Match(line)).Where(match => match.Success)
            .Select(match => WindowsSettingsProfile.GuidToken(match.Value)).Distinct(StringComparer.Ordinal)
            .OrderBy(id => id, StringComparer.Ordinal).ToArray();
        if (values.Length == 0) throw new InvalidDataException("powercfg не вернул список схем.");
        return values;
    }

    // В скрипт попадают исключительно канонический GUID, IPv4/IPv6 и проверенные числа.
    private static string MetricScriptPrefix(WindowsSetting setting)
    {
        WindowsSettingsProfile.Validate(setting);
        if (setting.Kind != WindowsSettingsProfile.Network) throw new InvalidDataException("Ожидается network resource.");
        var parts = setting.Key.Split('/');
        return $$"""
            $guid = [guid]'{{parts[0]}}'
            $adapters = @(Get-NetAdapter -IncludeHidden | Where-Object { $_.InterfaceGuid -and ([guid]$_.InterfaceGuid) -eq $guid })
            if ($adapters.Count -ne 1) { throw 'Network adapter GUID not found or ambiguous' }
            $index = $adapters[0].ifIndex
            $ip = @(Get-NetIPInterface -PolicyStore ActiveStore -InterfaceIndex $index -AddressFamily {{parts[1]}})
            if ($ip.Count -ne 1) { throw 'IP interface not found or ambiguous' }
            if ($ip[0].AutomaticMetric -eq 'Enabled') { $current = 'automatic' }
            elseif ($ip[0].AutomaticMetric -eq 'Disabled') { $current = [string]$ip[0].InterfaceMetric }
            else { throw 'Unknown automatic metric state' }
            """;
    }

    private static async Task<string> ReadMetricAsync(WindowsSetting setting, CancellationToken token)
    {
        var output = await RunPowerShellAsync(MetricScriptPrefix(setting) + "\n$current", token, netAdapter: true);
        return WindowsSettingsProfile.MetricToken(output.Trim());
    }

    private static async Task SetMetricAsync(WindowsSetting setting, string expected, string desired, CancellationToken token)
    {
        var old = WindowsSettingsProfile.MetricToken(expected);
        var next = WindowsSettingsProfile.MetricToken(desired);
        var family = setting.Key.Split('/')[1];
        var option = next == "automatic" ? "-AutomaticMetric Enabled" : "-InterfaceMetric " + next;
        await RunPowerShellAsync(MetricScriptPrefix(setting) + $$"""

            if ($current -cne '{{old}}') { throw 'Metric changed after planning' }
            $check = @(Get-NetAdapter -IncludeHidden -InterfaceIndex $index)
            if ($check.Count -ne 1 -or ([guid]$check[0].InterfaceGuid) -ne $guid) { throw 'Adapter identity changed' }
            Set-NetIPInterface -PolicyStore ActiveStore -InterfaceIndex $index -AddressFamily {{family}} {{option}} -Confirm:$false
            """, token, netAdapter: true);
    }

    private static async Task<string> RunPowerShellAsync(string body, CancellationToken token, bool netAdapter)
    {
        var prefix = """
            $ErrorActionPreference = 'Stop'
            $ProgressPreference = 'SilentlyContinue'
            $WarningPreference = 'SilentlyContinue'
            [Console]::OutputEncoding = [System.Text.UTF8Encoding]::new($false)
            $env:PSModulePath = Join-Path $PSHOME 'Modules'
            """;
        var modules = netAdapter
            ? "\nImport-Module (Join-Path $PSHOME 'Modules\\NetAdapter\\NetAdapter.psd1') -ErrorAction Stop\nImport-Module (Join-Path $PSHOME 'Modules\\NetTCPIP\\NetTCPIP.psd1') -ErrorAction Stop\n"
            : "\n";
        var script = prefix + modules + body;
        var encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(script));
        return await RunAsync(SystemExecutable(@"WindowsPowerShell\v1.0\powershell.exe"),
            ["-NoLogo", "-NoProfile", "-NonInteractive", "-EncodedCommand", encoded], token);
    }

    private static async Task<string> RunAsync(string executable, IReadOnlyList<string> args, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var process = new Process
        {
            StartInfo = new ProcessStartInfo
            {
                FileName = executable, WorkingDirectory = Environment.SystemDirectory,
                UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardOutput = true, RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8
            }
        };
        foreach (var arg in args) process.StartInfo.ArgumentList.Add(arg);
        if (!process.Start()) throw new InvalidOperationException("Не удалось запустить системный процесс.");
        var read = process.StandardOutput.ReadToEndAsync();
        var errors = process.StandardError.ReadToEndAsync();
        await ExternalProcess.WaitForExitAsync(process, token, TimeSpan.FromMinutes(2));
        var output = await read;
        var error = await errors;
        if (process.ExitCode != 0)
            throw new InvalidOperationException($"{Path.GetFileName(executable)}: код {process.ExitCode}; " +
                string.Concat(error.Take(1500)));
        return output.Trim();
    }

    [SupportedOSPlatform("windows")]
    private static string[] GetFontsWindows()
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var hive in new[] { RegistryHive.LocalMachine, RegistryHive.CurrentUser })
        {
            using var root = RegistryKey.OpenBaseKey(hive, RegistryView.Default);
            using var key = root.OpenSubKey(FontsKey);
            if (key is null) continue;
            foreach (var name in key.GetValueNames())
                if (name.Length > 0) names.Add(name);
        }
        return names.OrderBy(name => name, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    private static string[] GetFonts() => OperatingSystem.IsWindows() ? GetFontsWindows()
        : throw new PlatformNotSupportedException("Инвентаризация шрифтов доступна только в Windows.");

    private string FragmentPath(WindowsSetting setting)
    {
        WindowsSettingsProfile.Validate(setting);
        if (setting.Kind != WindowsSettingsProfile.Terminal) throw new InvalidDataException("Некорректный Terminal resource.");
        return Path.Combine(FragmentsDirectory, "winstate-" + setting.Key + ".json");
    }

    private static void RejectReparsePoints(string path)
    {
        for (string? item = Path.GetFullPath(path); item is not null; item = Path.GetDirectoryName(item))
        {
            try
            {
                if ((File.GetAttributes(item) & FileAttributes.ReparsePoint) != 0)
                    throw new InvalidOperationException("Символические ссылки и junctions в пути фрагмента запрещены.");
            }
            catch (FileNotFoundException) { }
            catch (DirectoryNotFoundException) { }
        }
    }

    private static async Task<string?> ReadFragmentAsync(string path, CancellationToken token)
    {
        RejectReparsePoints(path);
        if (Directory.Exists(path)) throw new InvalidOperationException("Место фрагмента занято каталогом.");
        if (!File.Exists(path)) return null;
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (stream.Length > MaxFragmentLength) throw new InvalidDataException("Фрагмент превышает допустимый размер.");
        var bytes = new byte[(int)stream.Length];
        await stream.ReadExactlyAsync(bytes, token);
        return Convert.ToBase64String(bytes);
    }

    private async Task WriteFragmentAsync(WindowsSetting setting, string? expected, string? desired, CancellationToken token)
    {
        var path = FragmentPath(setting);
        var canonical = WindowsSettingsProfile.DesiredValue(setting);
        if (await ReadFragmentAsync(path, token) != expected)
            throw new InvalidOperationException("Фрагмент изменён перед записью.");
        if (desired is null && expected == canonical)
        {
            token.ThrowIfCancellationRequested();
            RejectReparsePoints(path);
            File.Delete(path);
            return;
        }
        if (expected is not null || desired != canonical)
            throw new InvalidOperationException("Разрешены только создание нового фрагмента и откат точного содержимого.");
        RejectReparsePoints(path);
        Directory.CreateDirectory(FragmentsDirectory);
        RejectReparsePoints(path);
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                4096, FileOptions.WriteThrough))
            {
                await stream.WriteAsync(Convert.FromBase64String(canonical), token);
                stream.Flush(flushToDisk: true);
            }
            token.ThrowIfCancellationRequested();
            RejectReparsePoints(path);
            File.Move(temporary, path, overwrite: false);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    private void EnsureSupported()
    {
        if (!IsSupported && _fragmentsOverride is null)
            throw new PlatformNotSupportedException("Windows Settings доступен только в Windows.");
    }
}
