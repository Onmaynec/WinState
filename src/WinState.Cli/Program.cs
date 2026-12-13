using System.Text;
using System.Text.Json;
using WinState.App;
using WinState.Apply;
using WinState.Core.Profiles;
using WinState.App.Diagnostics;
using WinState.Terminal;
using WinState.Update;

Console.OutputEncoding = Encoding.UTF8;
using var cancellation = new CancellationTokenSource();
Console.CancelKeyPress += (_, eventArgs) =>
{
    eventArgs.Cancel = true;
    cancellation.Cancel();
};
return await WinStateCli.RunAsync(args, cancellation.Token);

internal static class WinStateCli
{
    public static async Task<int> RunAsync(string[] args, CancellationToken cancellationToken)
    {
        CliInvocation invocation;
        try
        {
            invocation = CliInvocation.Parse(args);
        }
        catch (ArgumentException exception)
        {
            Console.Error.WriteLine($"[ОШИБКА] {exception.Message}");
            return 2;
        }

        if (invocation.Arguments.Count == 0)
        {
            if (Console.IsInputRedirected || Console.IsOutputRedirected)
            {
                PrintHelp();
                return 0;
            }

            await using var interactiveApplication = WinStateApplication.Create(invocation.HomeOverride, quiet: true);
            return await new ForgeShell(interactiveApplication, variables: invocation.Variables).RunAsync(false, cancellationToken);
        }

        if (invocation.Arguments[0] is "--help" or "-h" or "help")
        {
            PrintHelp();
            return 0;
        }

        var command = invocation.Arguments[0].ToLowerInvariant();
        if (command is "--version" or "version")
        {
            Console.WriteLine($"WinState {WinStateApplication.Version}");
            return 0;
        }

        if (command == "architecture")
        {
            PrintArchitecture();
            return 0;
        }

        try
        {
            var quiet = command is "ui" or "policy" or "readiness" or "fleet";
            await using var application = WinStateApplication.Create(invocation.HomeOverride, quiet: quiet);
            return command switch
            {
                "ui" => await UiAsync(application, invocation, cancellationToken),
                "doctor" => await DoctorAsync(application, cancellationToken),
                "readiness" => Readiness(application, invocation),
                "fleet" => await FleetAsync(application, invocation, cancellationToken),
                "windows" => await WindowsAsync(application, invocation.Arguments, cancellationToken),
                "validate" => await ValidateAsync(application, invocation.Arguments, invocation.Variables, cancellationToken),
                "capture" => await CaptureAsync(application, invocation.Arguments, cancellationToken),
                "snapshot" => await SnapshotAsync(application, invocation, cancellationToken),
                "policy" => await PolicyAsync(application, invocation, cancellationToken),
                "bundle" => await BundleAsync(invocation, cancellationToken),
                "cache" => await CacheAsync(application, invocation, cancellationToken),
                "security" => await SecurityAsync(invocation, cancellationToken),
                "drift" => await DriftAsync(application, invocation.Arguments, invocation.Variables, cancellationToken),
                "profile" => await ProfileAsync(application, invocation, cancellationToken),
                "workspace" => await WorkspaceAsync(application, invocation, cancellationToken),
                "transaction" => await TransactionAsync(application, invocation, cancellationToken),
                "update" => await UpdateAsync(application, invocation, cancellationToken),
                "environment" or "env" => await EnvironmentAsync(application, invocation, cancellationToken),
                "config" => Config(application, invocation.Arguments),
                "storage" => await StorageAsync(application, invocation.Arguments, cancellationToken),
                _ => Unknown(command)
            };
        }
        catch (OperationCanceledException exception)
        {
            Console.Error.WriteLine($"[ОТМЕНЕНО] {exception.Message}");
            return 130;
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or ArgumentException
            or InvalidDataException
            or InvalidOperationException
            or PlatformNotSupportedException
            or JsonException
            or WinState.Domain.Providers.ProcessTerminationException
            or System.ComponentModel.Win32Exception
            or System.Net.Http.HttpRequestException)
        {
            Console.Error.WriteLine($"[ОШИБКА] {exception.Message}");
            return 4;
        }
    }

    private static Task<int> UiAsync(
        WinStateApplication application,
        CliInvocation invocation,
        CancellationToken cancellationToken)
    {
        var arguments = invocation.Arguments;
        var demo = arguments.Skip(1).Any(value => value.Equals("--demo", StringComparison.OrdinalIgnoreCase));
        var legacy = arguments.Skip(1).Any(value => value.Equals("--legacy", StringComparison.OrdinalIgnoreCase));
        if (!demo && (Console.IsInputRedirected || Console.IsOutputRedirected))
        {
            Console.Error.WriteLine("[ОШИБКА] Интерактивная панель требует терминал. Для проверки используйте: winstate ui --demo");
            return Task.FromResult(2);
        }

        return legacy
            ? new WinState.Cli.WinState08Shell(application).RunAsync(demo, cancellationToken)
            : new ForgeShell(application, variables: invocation.Variables).RunAsync(demo, cancellationToken);
    }

    private static async Task<int> WindowsAsync(WinStateApplication application,
        IReadOnlyList<string> arguments, CancellationToken cancellationToken)
    {
        if (arguments.Count != 2 || !arguments[1].Equals("inventory", StringComparison.OrdinalIgnoreCase))
        {
            Console.Error.WriteLine("Использование: winstate windows inventory");
            return 2;
        }
        var report = await application.GetWindowsSettingsInventoryAsync(cancellationToken);
        Console.WriteLine(JsonSerializer.Serialize(report, new JsonSerializerOptions
        {
            WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase
        }));
        return 0;
    }

    private static async Task<int> FleetAsync(WinStateApplication app, CliInvocation invocation, CancellationToken token)
    {
        var args = invocation.Arguments;
        if (args.Count < 2 || invocation.AssumeYes || invocation.AllowMachine || !invocation.AutomaticRollback ||
            invocation.Variables.Count != 0) return 2;
        var store = new FleetStore(Path.Combine(app.Options.HomeDirectory, "fleet"));
        var credential = Environment.GetEnvironmentVariable("WINSTATE_FLEET_TOKEN");
        switch (args[1].ToLowerInvariant())
        {
            case "config-init" when args.Count == 8:
                if (!int.TryParse(args[6], out var configInterval) || !int.TryParse(args[7], out var configRuns)) return 2;
                var deployment = new AgentDeployment(1, args[3], args[4], Path.GetFullPath(args[5]), configInterval, configRuns);
                await FleetDeployment.CreateAsync(args[2], deployment, token);
                return 0;
            case "config-check" when args.Count == 3:
                var checkedConfig = await FleetDeployment.ReadAsync(args[2], token);
                var configCheck = await FleetDeployment.CheckAsync(checkedConfig, app, credential, token);
                Console.WriteLine(JsonSerializer.Serialize(configCheck, FleetStore.Json));
                return configCheck.ExitCode;
            case "probe" when args.Count == 3:
                if (!FleetStore.ValidToken(credential)) throw new ArgumentException("Set WINSTATE_FLEET_TOKEN.");
                var probeConfig = await FleetDeployment.ReadAsync(args[2], token);
                var probe = await FleetDeployment.ProbeAsync(probeConfig, credential!, token);
                Console.WriteLine(JsonSerializer.Serialize(probe, FleetStore.Json));
                return probe.ExitCode;
            case "run-config" when args.Count == 3:
                if (!FleetStore.ValidToken(credential)) throw new ArgumentException("Set WINSTATE_FLEET_TOKEN.");
                var runConfig = await FleetDeployment.ReadAsync(args[2], token);
                return await FleetDeployment.RunAsync(runConfig, credential!, app,
                    result => Console.WriteLine(JsonSerializer.Serialize(result, FleetStore.Json)), token);
            case "register" when args.Count == 4:
                if (!FleetStore.ValidToken(credential)) throw new ArgumentException("Set WINSTATE_FLEET_TOKEN to a random 32-byte hex credential.");
                await store.RegisterFileAsync(args[2], credential!, args[3], token);
                return 0;
            case "approve" when args.Count == 7:
                if (!long.TryParse(args[3], System.Globalization.NumberStyles.None,
                    System.Globalization.CultureInfo.InvariantCulture, out var revision) || revision < 1) return 2;
                await ApprovedProfiles.CreateAsync(args[2], revision, args[4], args[5], args[6], token);
                return 0;
            case "publish" when args.Count == 5:
                var state = await store.StatusAsync(args[2], token);
                if (state.Revoked) throw new InvalidOperationException("Device is revoked.");
                var published = await ApprovedProfiles.StageAsync(store.ApprovalRoot, args[2],
                    await ApprovedProfiles.ReadPackageAsync(args[3], token), args[4], token);
                Console.WriteLine(JsonSerializer.Serialize(published, FleetStore.Json));
                return 0;
            case "stage" when args.Count == 5:
                var staged = await ApprovedProfiles.StageAsync(Path.Combine(app.Options.HomeDirectory, "approved"),
                    args[2], await ApprovedProfiles.ReadPackageAsync(args[3], token), args[4], token);
                Console.WriteLine(JsonSerializer.Serialize(staged, FleetStore.Json));
                return 0;
            case "fetch" when args.Count == 5:
                if (!FleetStore.ValidToken(credential)) throw new ArgumentException("Set WINSTATE_FLEET_TOKEN.");
                var fetched = await FleetTransport.FetchApprovedAsync(new Uri(args[2], UriKind.Absolute), args[3],
                    credential!, args[4], Path.Combine(app.Options.HomeDirectory, "approved"), token);
                Console.WriteLine(JsonSerializer.Serialize(fetched, FleetStore.Json));
                return 0;
            case "dashboard" when args.Count == 4:
                if (!int.TryParse(args[2], out var dashboardPort) || dashboardPort is < 1024 or > 65535 ||
                    !int.TryParse(args[3], out var dashboardFreshness) || dashboardFreshness is < 10 or > 604800) return 2;
                await FleetDashboard.ServeAsync(store, dashboardPort, dashboardFreshness,
                    url => Console.WriteLine(url), token);
                return 0;
            case "overview" when args.Count == 3:
            case "metrics" when args.Count == 3:
                if (!int.TryParse(args[2], out var freshness) || freshness is < 10 or > 604800) return 2;
                var overview = await store.OverviewAsync(freshness, token);
                if (args[1].Equals("metrics", StringComparison.OrdinalIgnoreCase))
                    Console.Write(FleetObservability.Metrics(overview));
                else Console.WriteLine(JsonSerializer.Serialize(overview, FleetStore.Json));
                return 0;
            case "query" when args.Count == 7:
                if (args[3] is not ("active" or "archived") ||
                    !int.TryParse(args[5], out var limit) || limit is < 1 or > 1000 ||
                    !int.TryParse(args[6], out var hours) || hours is < 0 or > 87600) return 2;
                DateTimeOffset? since = hours == 0 ? null : DateTimeOffset.UtcNow.AddHours(-hours);
                var matches = await store.QueryAsync(args[2], args[3] == "archived", args[4], since, limit, token);
                Console.WriteLine(JsonSerializer.Serialize(matches, FleetStore.Json));
                return 0;
            case "devices" when args.Count == 2:
                Console.WriteLine(JsonSerializer.Serialize(await store.DevicesAsync(token), FleetStore.Json));
                return 0;
            case "status" when args.Count == 3:
                Console.WriteLine(JsonSerializer.Serialize(await store.StatusAsync(args[2], token), FleetStore.Json));
                return 0;
            case "rotate" when args.Count == 3:
                if (!FleetStore.ValidToken(credential)) throw new ArgumentException("Set a new WINSTATE_FLEET_TOKEN.");
                await store.RotateAsync(args[2], credential!, token);
                return 0;
            case "revoke" when args.Count == 3:
                await store.RevokeAsync(args[2], token);
                return 0;
            case "assign" when args.Count == 4:
                await store.AssignFileAsync(args[2], args[3], token);
                return 0;
            case "archive" when args.Count == 4:
                if (!int.TryParse(args[3], System.Globalization.NumberStyles.None,
                    System.Globalization.CultureInfo.InvariantCulture, out var days) || days is < 1 or > 3650)
                    return 2;
                var archived = await store.ArchiveAsync(args[2], DateTimeOffset.UtcNow.AddDays(-days), token);
                Console.WriteLine(JsonSerializer.Serialize(new { archived }, FleetStore.Json));
                return 0;
            case "serve" when args.Count == 3 && int.TryParse(args[2], out var port):
                await FleetTransport.ServeAsync(store, port, token);
                return 0;
            case "watch" when args.Count == 7:
                if (!FleetStore.ValidToken(credential)) throw new ArgumentException("Set WINSTATE_FLEET_TOKEN.");
                if (!int.TryParse(args[5], out var seconds) || !int.TryParse(args[6], out var runs)) return 2;
                return await AgentOperations.WatchAsync(new Uri(args[2], UriKind.Absolute), args[3], credential!,
                    app, args[4], seconds, runs, result => Console.WriteLine(JsonSerializer.Serialize(result, FleetStore.Json)), token);
            case "agent-status" when args.Count == 4:
                using (var queue = new AgentOutbox(app.Options.HomeDirectory, new Uri(args[2], UriKind.Absolute), args[3]))
                    Console.WriteLine(JsonSerializer.Serialize(queue.Status(), FleetStore.Json));
                return 0;
            case "report" when args.Count == 5:
                if (!FleetStore.ValidToken(credential)) throw new ArgumentException("Set WINSTATE_FLEET_TOKEN.");
                var result = await FleetTransport.ReportAsync(new Uri(args[2], UriKind.Absolute), args[3], credential!,
                    app, args[4], token);
                Console.WriteLine(JsonSerializer.Serialize(result.Receipt, FleetStore.Json));
                return result.Assessment.ExitCode;
            case "list" when args.Count == 3 || (args.Count == 4 && args[3] == "--archived"):
                Console.WriteLine(JsonSerializer.Serialize(await store.ListAsync(args[2], token, args.Count == 4), FleetStore.Json));
                return 0;
            default:
                Console.Error.WriteLine("fleet register <id> <policy.json> | serve <port> | report <origin> <id> <local-profile> | devices | status <id> | rotate/revoke <id> | assign <id> <policy.json> | archive <id> <days> | list <id> [--archived] | approve <id> <revision> <bundle.zip> <private.pem> <new.wsa> | publish/stage <id> <file.wsa> <public.pem> | fetch <origin> <id> <public.pem> | watch <origin> <id> <profile> <seconds> <runs> | agent-status <origin> <id> | overview/metrics <freshnessSeconds> | query <id> <active|archived> <status|all> <limit> <hours|0> | dashboard <port> <freshnessSeconds> | config-init <new.json> <origin> <id> <profile> <seconds> <runs> | config-check/probe/run-config <config.json>");
                return 2;
        }
    }

    private static int Readiness(WinStateApplication application, CliInvocation invocation)
    {
        if (invocation.Arguments.Count != 1 || invocation.AssumeYes || invocation.AllowMachine ||
            !invocation.AutomaticRollback || invocation.Variables.Count != 0)
        {
            Console.Error.WriteLine("Использование: winstate readiness [--home <path>]");
            return 2;
        }
        var report = ReadinessAudit.Inspect(application.Options, application.RegisteredApplyProviders);
        Console.WriteLine(JsonSerializer.Serialize(report, new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = true }));
        return report.ExitCode;
    }

    private static async Task<int> DoctorAsync(WinStateApplication application, CancellationToken cancellationToken)
    {
        var report = await application.RunDoctorAsync(cancellationToken);
        Console.WriteLine("ДИАГНОСТИКА WINSTATE");
        Console.WriteLine(new string('─', 64));
        foreach (var check in report.Checks)
        {
            var marker = check.Status switch
            {
                DiagnosticStatus.Ok => "ГОТОВО",
                DiagnosticStatus.Warning => "ВНИМАНИЕ",
                _ => "ОШИБКА"
            };
            Console.WriteLine($"[{marker,-9}] {check.Name,-18} {check.Message}");
        }

        Console.WriteLine(new string('─', 64));
        Console.WriteLine(report.IsHealthy ? "Состояние: готово к работе." : "Состояние: обнаружены критические проблемы.");
        return report.IsHealthy ? 0 : 5;
    }

    private static async Task<int> ValidateAsync(
        WinStateApplication application,
        IReadOnlyList<string> arguments,
        IReadOnlyDictionary<string, string> variables,
        CancellationToken cancellationToken)
    {
        if (arguments.Count < 2)
        {
            Console.Error.WriteLine("Использование: winstate validate <профиль> [--var имя=значение]");
            return 2;
        }

        var result = await application.ValidateProfileAsync(arguments[1], variables, cancellationToken);
        var profile = result.Loaded.Profile;
        Console.WriteLine($"Профиль:             {profile.Metadata.Name}");
        Console.WriteLine($"Версия схемы:        {profile.SchemaVersion}");
        Console.WriteLine($"Исходных файлов:     {result.Loaded.SourceFiles.Count}");
        Console.WriteLine($"Переменных шаблона:  {result.Loaded.Variables.Count}");
        Console.WriteLine($"User environment:    {profile.Environment.User.Count}");
        Console.WriteLine($"Machine environment: {profile.Environment.Machine.Count}");
        Console.WriteLine($"Записей PATH:        {profile.Environment.UserPath.Count + profile.Environment.MachinePath.Count}");
        Console.WriteLine($"Пакетов:             {profile.Packages.Count}");
        Console.WriteLine($"Компонентов Windows: {profile.Features.Count}");

        if (result.Validation.IsValid)
        {
            Console.WriteLine("[ГОТОВО] Профиль загружен, объединён и нормализован.");
            return 0;
        }

        foreach (var issue in result.Validation.Issues)
        {
            Console.Error.WriteLine($"[ОШИБКА] {issue.Path}: {issue.Message} ({issue.Code})");
        }

        return 3;
    }

    private static async Task<int> CaptureAsync(
        WinStateApplication application,
        IReadOnlyList<string> arguments,
        CancellationToken cancellationToken)
    {
        if (arguments.Count < 2)
        {
            Console.Error.WriteLine("Использование: winstate capture <снимок.yaml> [название профиля] [--windows-settings]");
            return 2;
        }

        var settings = arguments.Skip(2).Contains("--windows-settings", StringComparer.OrdinalIgnoreCase);
        var name = string.Join(' ', arguments.Skip(2).Where(arg => !arg.Equals("--windows-settings", StringComparison.OrdinalIgnoreCase)));
        Console.WriteLine("СОЗДАНИЕ СНИМКА WINSTATE");
        Console.WriteLine(new string('─', 72));
        var report = await application.CaptureAsync(arguments[1], name, cancellationToken, settings);
        Console.WriteLine($"Профиль:             {report.ProfileName}");
        Console.WriteLine($"YAML:                {report.ProfilePath}");
        Console.WriteLine($"Манифест:            {report.ManifestPath}");
        Console.WriteLine($"SHA-256:             {report.Sha256}");
        Console.WriteLine($"User variables:      {report.Counts.UserVariables}");
        Console.WriteLine($"Machine variables:   {report.Counts.MachineVariables}");
        Console.WriteLine($"Записей PATH:        {report.Counts.UserPathEntries + report.Counts.MachinePathEntries}");
        Console.WriteLine($"Пакетов WinGet:      {report.Counts.Packages}");
        Console.WriteLine($"Компонентов Windows: {report.Counts.EnabledFeatures}");
        Console.WriteLine($"Пропущено значений:  {report.Counts.SkippedSensitiveValues}");
        Console.WriteLine($"Windows Settings:    {report.Counts.WindowsSettings}");
        Console.WriteLine($"Полный сбор:         {report.IsComplete}");
        foreach (var diagnostic in report.Diagnostics)
        {
            Console.WriteLine($"[ВНИМАНИЕ] {diagnostic}");
        }

        Console.WriteLine("[ГОТОВО] Снимок и манифест записаны без перезаписи файлов.");
        return report.IsComplete ? 0 : 6;
    }

    private static async Task<int> DriftAsync(
        WinStateApplication application,
        IReadOnlyList<string> arguments,
        IReadOnlyDictionary<string, string> variables,
        CancellationToken cancellationToken)
    {
        if (arguments.Count < 2)
        {
            Console.Error.WriteLine("Использование: winstate drift <профиль.yaml> [отчёт.json]");
            return 2;
        }

        var reportPath = arguments.Count > 2 ? arguments[2] : null;
        var report = await application.CheckDriftAsync(
            arguments[1],
            variables,
            reportPath,
            cancellationToken);
        Console.WriteLine("КОНТРОЛЬ ОТКЛОНЕНИЙ WINSTATE");
        Console.WriteLine(new string('─', 88));
        Console.WriteLine($"Профиль:           {report.ProfileName}");
        Console.WriteLine($"Проверен:          {report.CheckedAt:O}");
        Console.WriteLine($"Валидный:          {report.IsValid}");
        Console.WriteLine($"Поддерживается:    {report.IsSupported}");
        Console.WriteLine($"Изменений:         {report.Changes}");
        Console.WriteLine($"Ресурсы:           совпадают={report.MatchedResources}; drift={report.DriftedResources}; блок={report.BlockedResources}; неизвестно={report.UnknownResources}");
        Console.WriteLine($"Опасных изменений: {report.DestructiveChanges}");
        Console.WriteLine($"Максимальный риск: {report.MaximumRisk}");
        if (report.ReportPath is not null)
        {
            Console.WriteLine($"JSON-отчёт:        {report.ReportPath}");
        }

        foreach (var diagnostic in report.Diagnostics)
        {
            Console.WriteLine($"[ДИАГНОСТИКА] {diagnostic}");
        }

        foreach (var action in report.Actions)
        {
            Console.WriteLine($"[{action.Risk,-8}] {action.ProviderId,-24} {action.Operation,-10} {action.Resource}");
            Console.WriteLine($"           {action.Explanation}");
        }

        if (!report.IsValid)
        {
            Console.Error.WriteLine("[ОШИБКА] Профиль не прошёл проверку.");
            return 3;
        }

        if (!report.IsSupported)
        {
            Console.Error.WriteLine("[ОШИБКА] Один или несколько провайдеров недоступны.");
            return 6;
        }

        if (report.HasDrift)
        {
            Console.WriteLine("[ОТКЛОНЕНИЕ] Текущее состояние отличается от профиля.");
            return 10;
        }

        Console.WriteLine("[ГОТОВО] Отклонения не обнаружены.");
        return 0;
    }

    private static async Task<int> SecurityAsync(CliInvocation invocation, CancellationToken token)
    {
        var args = invocation.Arguments;
        ArtifactSignatureResult result;
        switch (args.Count > 1 ? args[1].ToLowerInvariant() : "")
        {
            case "verify-release" when args.Count == 4:
                await ReleaseProvenance.VerifyAsync(args[2], args[3], token);
                Console.WriteLine("[ГОТОВО] GitHub attestation: подпись, repository, release workflow, main и commit подтверждены.");
                return 0;
            case "sign" when args.Count == 5:
                result = await ArtifactSignature.SignAsync(args[2], args[3], args[4], token);
                break;
            case "verify-signature" when args.Count == 5:
                result = await ArtifactSignature.VerifyAsync(args[2], args[3], args[4], token);
                break;
            default:
                Console.Error.WriteLine("Использование: winstate security <verify-release <file> <commit>|sign <file> <private.pem> <new.sig>|verify-signature <file> <public.pem> <file.sig>>");
                return 2;
        }
        Console.WriteLine($"[ГОТОВО] SHA-256 артефакта: {result.ArtifactSha256}");
        Console.WriteLine($"SHA-256 публичного ключа (SPKI): {result.PublicKeySha256}");
        return 0;
    }

    private static async Task<int> BundleAsync(CliInvocation invocation, CancellationToken token)
    {
        var args = invocation.Arguments;
        if (invocation.Variables.Count != 0)
            throw new ArgumentException("Комплект исходников не использует --var. Задайте переменные при проверке профиля на целевой машине.");
        switch (args.Count > 1 ? args[1].ToLowerInvariant() : "")
        {
            case "pack" when args.Count == 4:
                var manifest = await PortableBundle.PackAsync(args[2], args[3], token);
                PrintBundle(manifest);
                Console.WriteLine("[ГОТОВО] ZIP создан. Проверьте конфиденциальность исходных файлов перед передачей.");
                return 0;
            case "verify" when args.Count == 3:
            case "inspect" when args.Count == 3:
                PrintBundle(await PortableBundle.VerifyAsync(args[2], token));
                Console.WriteLine("[ГОТОВО] Состав и SHA-256 проверены; подлинность отправителя не подтверждается.");
                return 0;
            case "unpack" when args.Count == 4:
                var profile = await PortableBundle.UnpackAsync(args[2], args[3], token);
                Console.WriteLine($"[ГОТОВО] Профиль: {profile}");
                Console.WriteLine("Ничего не применено. Проверьте профиль и план на целевой машине.");
                return 0;
            default:
                Console.Error.WriteLine("Использование: winstate bundle <pack <profile> <zip>|inspect <zip>|verify <zip>|unpack <zip> <новый каталог>>");
                return 2;
        }
    }

    private static void PrintBundle(BundleManifest manifest)
    {
        Console.WriteLine($"Корневой профиль: {manifest.RootProfile}");
        Console.WriteLine($"Схема комплекта: {manifest.SchemaVersion}; файлов: {manifest.Files.Count}");
        foreach (var file in manifest.Files)
            Console.WriteLine($"{file.Sha256}  {file.SizeBytes,10}  {file.Kind,-17} {file.Path}");
    }

    private static async Task<int> CacheAsync(WinStateApplication application, CliInvocation invocation, CancellationToken token)
    {
        var args = invocation.Arguments;
        var cache = application.Cache;
        CachedArtifact result;
        switch (args.Count > 1 ? args[1].ToLowerInvariant() : "")
        {
            case "add" when args.Count == 4:
                result = await cache.AddAsync(args[2], args[3], token);
                break;
            case "verify" when args.Count == 3:
                result = await cache.VerifyAsync(args[2], token);
                break;
            case "get" when args.Count == 4:
                result = await cache.ExportAsync(args[2], args[3], token);
                break;
            case "list" when args.Count == 2:
                Console.WriteLine("Кеш (инвентарь без проверки SHA-256):");
                foreach (var item in cache.List()) Console.WriteLine($"{item.Sha256}  {item.SizeBytes}");
                return 0;
            default:
                Console.Error.WriteLine("Использование: winstate cache <add <file> <sha256>|list|verify <sha256>|get <sha256> <новый файл>>");
                return 2;
        }
        Console.WriteLine($"[ГОТОВО] SHA-256: {result.Sha256}; байт: {result.SizeBytes}. Артефакт не запускался.");
        return 0;
    }

    private static async Task<int> PolicyAsync(WinStateApplication application, CliInvocation invocation, CancellationToken token)
    {
        var args = invocation.Arguments;
        var action = args.Count > 1 ? args[1].ToLowerInvariant() : "";
        var valid = (action == "validate" && args.Count == 3) ||
            ((action is "check" or "record") && args.Count == 4) ||
            (action == "watch" && args.Count == 6);
        if (!valid || invocation.AssumeYes || invocation.AllowMachine || !invocation.AutomaticRollback)
        {
            Console.Error.WriteLine("Использование: winstate policy validate <policy.json> | check/record <policy.json> <profile.yaml> | watch <policy.json> <profile.yaml> <intervalSeconds> <runs>");
            return 2;
        }
        var interval = 0;
        var runs = 1;
        if (action == "watch" && (!int.TryParse(args[4], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out interval)
            || interval is < 10 or > 86400 || !int.TryParse(args[5], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out runs)
            || runs is < 2 or > 100))
        {
            Console.Error.WriteLine("Интервал: 10–86400 секунд; число запусков: 2–100.");
            return 2;
        }
        var policy = await MonitoringPolicy.LoadAsync(args[2], token);
        var json = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        if (action == "validate")
        {
            Console.WriteLine(JsonSerializer.Serialize(policy, json));
            return 0;
        }
        var profile = Path.GetFullPath(args[3]);
        var resultCode = 0;
        for (var index = 0; index < runs; index++)
        {
            token.ThrowIfCancellationRequested();
            if (index > 0) await Task.Delay(TimeSpan.FromSeconds(interval), token);
            var result = await policy.CheckAsync(application, profile, invocation.Variables, action == "record", token);
            Console.WriteLine(JsonSerializer.Serialize(result, json));
            if (result.ExitCode == 3) return 3;
            if (result.ExitCode == 6 || (result.ExitCode == 10 && resultCode == 0)) resultCode = result.ExitCode;
        }
        return resultCode;
    }

    private static async Task<int> SnapshotAsync(WinStateApplication application, CliInvocation invocation, CancellationToken token)
    {
        var args = invocation.Arguments;
        switch (args.Count > 1 ? args[1].ToLowerInvariant() : "list")
        {
            case "record" when args.Count == 3:
                var record = await application.RecordSnapshotAsync(args[2], invocation.Variables, token);
                PrintSnapshot(record, details: false);
                return !record.IsComplete ? 6 : record.Drift > 0 ? 10 : 0;
            case "list" when args.Count <= 2:
                foreach (var item in await application.ListSnapshotsAsync(token)) PrintSnapshot(item, details: false);
                return 0;
            case "inspect" when args.Count == 3:
                PrintSnapshot(await application.ReadSnapshotAsync(args[2], token), details: true);
                return 0;
            case "compare" when args.Count is 4 or 5:
                var comparison = await application.CompareSnapshotsAsync(args[2], args[3], args.Count == 5 ? args[4] : null, token);
                Console.WriteLine($"Сравнение: {comparison.BeforeId} → {comparison.AfterId}");
                Console.WriteLine($"Изменений: {comparison.Differences.Count}; без изменений: {comparison.Unchanged}");
                Console.WriteLine($"Сопоставимо: {comparison.IsConclusive}; изменён профиль: {comparison.ReferenceChanged}; внешние переменные: {comparison.RuntimeVariablesMayDiffer}");
                foreach (var item in comparison.Differences)
                    Console.WriteLine($"[{item.Change}] {item.Provider} / {item.Resource}: {item.BeforeStatus ?? "—"} → {item.AfterStatus ?? "—"}");
                return !comparison.IsConclusive ? 6 : comparison.Differences.Count > 0 ? 10 : 0;
            case "verify" when args.Count == 3:
                var verification = await CaptureIntegrity.VerifyAsync(args[2], token);
                Console.WriteLine($"SHA-256: {verification.ActualSha256}");
                Console.WriteLine(verification.Matches ? "[ГОТОВО] Контрольная сумма совпадает." : "[ОШИБКА] Контрольная сумма не совпадает.");
                return verification.Matches ? 0 : 3;
            default:
                Console.Error.WriteLine("Использование: winstate snapshot <record <profile>|list|inspect <id>|compare <id1> <id2> [report.json]|verify <snapshot.yaml>>");
                return 2;
        }
    }

    private static void PrintSnapshot(SnapshotRecord record, bool details)
    {
        Console.WriteLine($"{record.Id} | {record.CapturedAt:O} | {record.ProfileName} | match={record.Matched} drift={record.Drift} blocked={record.Blocked} unknown={record.Unknown}");
        foreach (var code in record.DiagnosticCodes) Console.WriteLine($"[ДИАГНОСТИКА] {code}");
        if (details)
        {
            Console.WriteLine($"Входы SHA-256: {record.ReferenceSha256}; полный: {record.IsComplete}");
            foreach (var item in record.Resources) Console.WriteLine($"[{item.Status}] {item.Provider} / {item.ResourceType} / {item.Resource}");
        }
    }

    private static async Task<int> ProfileAsync(WinStateApplication application, CliInvocation invocation,
        CancellationToken cancellationToken)
    {
        var args = invocation.Arguments;
        if (args.Count < 3 || args[1] is not ("inspect" or "lock" or "verify-lock" or "secrets" or "plan" or "apply"))
        {
            Console.Error.WriteLine("Использование: winstate profile <inspect|lock|verify-lock|secrets|plan|apply> <profile.yaml>");
            return 2;
        }
        var command = args[1];
        var path = args[2];
        if (command == "plan")
        {
            var report = await application.PlanUnifiedApplyAsync(path, invocation.Variables, cancellationToken);
            foreach (var issue in report.Validation.Issues)
                Console.Error.WriteLine($"[ОШИБКА] {issue.Path}: {issue.Message}");
            foreach (var diagnostic in report.Diagnostics)
                Console.WriteLine($"[{diagnostic.Code}] {diagnostic.Message}");
            Console.WriteLine($"Действий: {report.Plan.OrderedActions.Count}");
            foreach (var action in report.Plan.OrderedActions)
                Console.WriteLine($"{action.ProviderId}: {action.Operation} {action.Resource.Identity} [{action.Risk}]");
            return !report.Validation.IsValid ? 3 : report.IsSupported ? 0 : 6;
        }
        if (command == "apply")
        {
            if (!invocation.AssumeYes)
            {
                Console.Error.WriteLine("[ЗАЩИТА] profile apply требует --yes после просмотра profile plan.");
                return 2;
            }
            var options = new ApplyEngineOptions
            {
                AllowAdministrator = invocation.AllowMachine,
                AllowCritical = HasFlag(args, "--allow-critical"),
                AllowIrreversible = HasFlag(args, "--allow-irreversible"),
                AllowWorkspaceDelete = HasFlag(args, "--allow-delete"),
                AllowWorkspaceModules = HasFlag(args, "--allow-modules")
            };
            var result = await application.ApplyUnifiedAsync(path, invocation.Variables, options,
                ApplyEngine.IsAdministrator(), cancellationToken);
            Console.WriteLine($"Транзакция: {result.TransactionId}; {result.Status}");
            Console.WriteLine($"Manifest: {result.ManifestPath}");
            Console.WriteLine(result.Message);
            return result.Succeeded ? 0 : 7;
        }
        var loaded = await application.LoadProfileForToolsAsync(path, invocation.Variables,
            ignoreLock: command is "lock" or "secrets", requireLock: command == "verify-lock",
            allowMissingSecrets: true, cancellationToken);
        var graph = loaded.SourceGraph!;
        switch (command)
        {
            case "lock":
                Console.WriteLine($"Lock: {await ProfileLockFile.WriteAsync(loaded, cancellationToken)}");
                return 0;
            case "verify-lock":
                Console.WriteLine("[ГОТОВО] Lock соответствует входам профиля.");
                return 0;
            case "secrets":
                foreach (var secret in graph.Secrets)
                    Console.WriteLine($"{secret.Name}: {(secret.Available ? "available" : "missing")}");
                return graph.Secrets.All(secret => secret.Available) ? 0 : 3;
            default:
                Console.WriteLine($"Профиль: {loaded.Profile.Metadata.Name}; schemaVersion: {graph.SchemaVersion}");
                Console.WriteLine($"Цель: {graph.Target.Os} / {graph.Target.Architecture}");
                foreach (var input in graph.Inputs)
                    Console.WriteLine($"{input.Kind}: {input.Path} {input.Sha256}");
                foreach (var layer in graph.Layers)
                    Console.WriteLine($"Layer: {layer.Origin}");
                Console.WriteLine($"Публичных переменных: {graph.Variables.Count}; secret refs: {graph.Secrets.Count}");
                return 0;
        }
    }

    private static async Task<int> WorkspaceAsync(
        WinStateApplication application,
        CliInvocation invocation,
        CancellationToken cancellationToken)
    {
        var arguments = invocation.Arguments;
        var subcommand = arguments.Count > 1 ? arguments[1].ToLowerInvariant() : "status";
        if (subcommand == "status")
        {
            var status = await application.GetWorkspaceStatusAsync(cancellationToken);
            Console.WriteLine("WORKSPACE CONTROL WINSTATE");
            Console.WriteLine(new string('─', 72));
            Console.WriteLine($"Ownership ledger: {status.OwnershipPath}");
            Console.WriteLine($"Git settings:     {status.OwnedGitSettings}");
            Console.WriteLine($"PowerShell modules:{status.OwnedModules}");
            Console.WriteLine($"Managed files:    {status.OwnedFiles}");
            Console.WriteLine($"Managed folders:  {status.OwnedDirectories}");
            Console.WriteLine($"Последняя транзакция: {status.LatestTransactionPath ?? "нет"}");
            return 0;
        }

        if (subcommand == "rollback")
        {
            if (arguments.Count < 3)
            {
                Console.Error.WriteLine("Использование: winstate workspace rollback <transaction.json> --yes");
                return 2;
            }

            if (!invocation.AssumeYes)
            {
                Console.Error.WriteLine("[ЗАЩИТА] Workspace rollback требует явный флаг --yes.");
                return 2;
            }

            var result = await application.RollbackWorkspaceAsync(arguments[2], cancellationToken);
            Console.WriteLine($"Транзакция: {result.TransactionId}");
            Console.WriteLine($"Успешно:    {result.Succeeded}");
            Console.WriteLine($"Восстановлено: {result.RestoredActions}");
            Console.WriteLine($"Пропущено:     {result.SkippedActions}");
            foreach (var message in result.Messages)
            {
                Console.WriteLine(message);
            }

            return result.Succeeded ? 0 : 7;
        }

        if (subcommand is not ("validate" or "plan" or "apply"))
        {
            Console.Error.WriteLine(
                "Использование: winstate workspace [status|validate <manifest>|plan <manifest>|apply <manifest> --yes|rollback <transaction> --yes]");
            return 2;
        }

        if (arguments.Count < 3)
        {
            Console.Error.WriteLine($"Использование: winstate workspace {subcommand} <manifest.json|profile.yaml>");
            return 2;
        }

        var manifestPath = arguments[2];
        if (subcommand == "validate")
        {
            var validation = await application.ValidateWorkspaceAsync(manifestPath, cancellationToken, invocation.Variables);
            Console.WriteLine($"Workspace: {validation.Name}");
            Console.WriteLine($"Manifest:  {validation.ManifestPath}");
            foreach (var issue in validation.Issues)
            {
                Console.WriteLine($"[ОШИБКА] {issue}");
            }

            Console.WriteLine(validation.IsValid
                ? "[ГОТОВО] Workspace manifest валиден."
                : "[ОШИБКА] Workspace manifest содержит ошибки.");
            return validation.IsValid ? 0 : 3;
        }

        var reportDirectory = OptionValue(arguments, "--report");
        if (subcommand == "plan")
        {
            var plan = await application.PlanWorkspaceAsync(
                manifestPath,
                reportDirectory,
                cancellationToken, invocation.Variables);
            PrintWorkspacePlan(plan);
            if (!plan.IsValid)
            {
                return 3;
            }

            if (!plan.IsSupported)
            {
                return 6;
            }

            return plan.Actions.Any(action => action.Blocked) ? 8 : 0;
        }

        if (!invocation.AssumeYes)
        {
            Console.Error.WriteLine("[ЗАЩИТА] Workspace apply требует --yes после просмотра плана.");
            return 2;
        }

        var execution = await application.ApplyWorkspaceAsync(
            manifestPath,
            HasFlag(arguments, "--allow-modules"),
            HasFlag(arguments, "--allow-delete"),
            reportDirectory,
            cancellationToken, invocation.Variables);
        Console.WriteLine("ПРИМЕНЕНИЕ WORKSPACE CONTROL");
        Console.WriteLine(new string('─', 88));
        Console.WriteLine($"Транзакция: {execution.TransactionId}");
        Console.WriteLine($"Успешно:    {execution.Succeeded}");
        Console.WriteLine($"Откат:      {execution.RolledBack}");
        Console.WriteLine($"Применено:  {execution.AppliedActions}");
        Console.WriteLine($"Ошибок:     {execution.FailedActions}");
        Console.WriteLine($"Manifest транзакции: {execution.TransactionPath}");
        Console.WriteLine($"JSON-отчёт: {execution.JsonReportPath}");
        Console.WriteLine($"Markdown:   {execution.MarkdownReportPath}");
        foreach (var message in execution.Messages)
        {
            Console.WriteLine(message);
        }

        return execution.Succeeded ? 0 : 7;
    }

    private static void PrintWorkspacePlan(WorkspacePlanReport plan)
    {
        Console.WriteLine("ПЛАН WORKSPACE CONTROL");
        Console.WriteLine(new string('─', 88));
        Console.WriteLine($"Workspace:          {plan.Name}");
        Console.WriteLine($"Manifest:           {plan.ManifestPath}");
        Console.WriteLine($"Валидный:           {plan.IsValid}");
        Console.WriteLine($"Providers доступны: {plan.IsSupported}");
        Console.WriteLine($"Изменений:          {plan.Changes}");
        Console.WriteLine($"Удалений:           {plan.DestructiveChanges}");
        Console.WriteLine($"Необратимых:        {plan.IrreversibleChanges}");
        Console.WriteLine($"JSON-отчёт:         {plan.JsonReportPath}");
        Console.WriteLine($"Markdown:           {plan.MarkdownReportPath}");
        foreach (var diagnostic in plan.Diagnostics)
        {
            Console.WriteLine($"[ДИАГНОСТИКА] {diagnostic}");
        }

        foreach (var action in plan.Actions)
        {
            var marker = action.Blocked ? "БЛОК" : action.Risk;
            Console.WriteLine($"[{marker,-8}] {action.Provider,-20} {action.Operation,-18} {action.Resource}");
            Console.WriteLine($"           {action.Explanation}");
        }

        if (plan.Actions.Count == 0 && plan.IsValid && plan.IsSupported)
        {
            Console.WriteLine("[ГОТОВО] Workspace уже соответствует manifest.");
        }
    }

    private static async Task<int> TransactionAsync(WinStateApplication application, CliInvocation invocation,
        CancellationToken cancellationToken)
    {
        var args = invocation.Arguments;
        var subcommand = args.Count > 1 ? args[1].ToLowerInvariant() : "list";
        if (subcommand == "list" && args.Count <= 2)
        {
            var transactions = await application.ListTransactionsAsync(cancellationToken);
            if (transactions.Count == 0)
                Console.WriteLine("Транзакции Unified Apply не найдены.");
            foreach (var item in transactions)
                Console.WriteLine($"{item.StartedAt:u}  {item.Status,-24}  {item.TransactionId}  {item.ProfileId}");
            return 0;
        }
        if (args.Count != 3 || subcommand is not ("inspect" or "recover" or "resume" or "rollback" or "acknowledge"))
        {
            Console.Error.WriteLine("Использование: winstate transaction list|inspect <id>|recover <id>|resume <id> --yes|rollback <id> --yes|acknowledge <id> --yes");
            return 2;
        }
        var id = args[2];
        if (subcommand is "inspect" or "recover")
        {
            var manifest = subcommand == "inspect"
                ? await application.InspectTransactionAsync(id, cancellationToken)
                : await application.RecoverTransactionAsync(id, cancellationToken);
            // Do not print full plan payload, which can contain sensitive configuration.
            Console.WriteLine($"Транзакция: {manifest.TransactionId}  Схема: {manifest.SchemaVersion}  Статус: {manifest.Status}");
            Console.WriteLine($"Профиль: {manifest.ProfileId}  Действий: {manifest.Plan.Count}  Checkpoints: {manifest.Checkpoints.Count}");
            var latest = manifest.Results.GroupBy(item => item.ActionId).ToDictionary(group => group.Key, group => group.Last());
            foreach (var action in manifest.Plan)
                Console.WriteLine($"[{(latest.TryGetValue(action.Id, out var result) ? result.Status.ToString() : "Pending")}] {action.ProviderId}: {action.Id}");
            Console.WriteLine(ApplyEngine.CanResume(manifest) ? "Resume доступен." :
                "Resume недоступен; проверьте статус, при необходимости выполните rollback.");
            if (subcommand == "recover" && !ApplyEngine.CanResume(manifest) &&
                manifest.Status is not (WinState.Domain.Transactions.TransactionStatus.Succeeded
                    or WinState.Domain.Transactions.TransactionStatus.SucceededRebootPending
                    or WinState.Domain.Transactions.TransactionStatus.RolledBack
                    or WinState.Domain.Transactions.TransactionStatus.ManuallyAcknowledged))
                return 7;
            return 0;
        }
        if (!invocation.AssumeYes)
        {
            Console.Error.WriteLine("[ЗАЩИТА] Resume, rollback и acknowledge требуют --yes.");
            return 2;
        }
        if (subcommand == "acknowledge")
        {
            var acknowledged = await application.AcknowledgeTransactionAsync(id, cancellationToken);
            Console.WriteLine($"{acknowledged.TransactionId}  {acknowledged.Status}");
            Console.WriteLine("Зафиксирована ручная проверка оператором. Состояние системы не изменено; автоматический откат запрещён.");
            return 0;
        }
        var path = application.TransactionPath(id);
        var report = subcommand == "resume"
            ? await application.ResumeUnifiedApplyAsync(path, cancellationToken)
            : await application.RollbackUnifiedApplyAsync(path, cancellationToken);
        Console.WriteLine($"{report.TransactionId}  {report.Status}");
        foreach (var result in report.Results)
            Console.WriteLine($"[{result.Status}] {result.ActionId}: {result.Message}");
        Console.WriteLine(report.Message);
        return report.Succeeded ? 0 : 7;
    }

    private static async Task<int> UpdateAsync(
        WinStateApplication application,
        CliInvocation invocation,
        CancellationToken cancellationToken)
    {
        var arguments = invocation.Arguments;
        var subcommand = arguments.Count > 1 ? arguments[1].ToLowerInvariant() : string.Empty;
        if (subcommand is not ("restore" or "prepare-restore") || arguments.Count < 3)
        {
            Console.Error.WriteLine(
                "Использование: winstate update restore <backup-directory> --yes [--install <directory>]");
            return 2;
        }

        var launch = subcommand == "restore";
        if (launch && !invocation.AssumeYes)
        {
            Console.Error.WriteLine("[ЗАЩИТА] Восстановление updater backup требует --yes.");
            return 2;
        }

        var result = await application.PrepareUpdateRestoreAsync(
            arguments[2],
            OptionValue(arguments, "--install"),
            launch,
            cancellationToken);
        Console.WriteLine("ВОССТАНОВЛЕНИЕ ОБНОВЛЕНИЯ WINSTATE");
        Console.WriteLine(new string('─', 72));
        Console.WriteLine($"Backup:          {result.BackupDirectory}");
        Console.WriteLine($"Установка:       {result.InstallDirectory}");
        Console.WriteLine($"Safety backup:   {result.SafetyBackupDirectory}");
        Console.WriteLine($"Restore script:  {result.ScriptPath}");
        Console.WriteLine($"Запланировано:   {result.Scheduled}");
        Console.WriteLine(result.Message);
        return 0;
    }

    private static bool HasFlag(IReadOnlyList<string> arguments, string flag)
        => arguments.Any(value => value.Equals(flag, StringComparison.OrdinalIgnoreCase));

    private static string? OptionValue(IReadOnlyList<string> arguments, string option)
    {
        for (var index = 0; index < arguments.Count; index++)
        {
            if (!arguments[index].Equals(option, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (index + 1 >= arguments.Count || arguments[index + 1].StartsWith("--", StringComparison.Ordinal))
            {
                throw new ArgumentException($"После {option} необходимо указать значение.");
            }

            return arguments[index + 1];
        }

        return null;
    }

    private static async Task<int> EnvironmentAsync(
        WinStateApplication application,
        CliInvocation invocation,
        CancellationToken cancellationToken)
    {
        var arguments = invocation.Arguments;
        var subcommand = arguments.Count > 1 ? arguments[1].ToLowerInvariant() : "status";
        if (subcommand == "status")
        {
            var status = await application.GetEnvironmentStatusAsync(cancellationToken);
            Console.WriteLine("ПРОВАЙДЕР ОКРУЖЕНИЯ WINSTATE");
            Console.WriteLine(new string('─', 64));
            Console.WriteLine($"Поддерживается:      {(status.IsSupported ? "ДА" : "НЕТ")}");
            Console.WriteLine($"User variables:      {status.UserVariables}");
            Console.WriteLine($"Machine variables:   {status.MachineVariables}");
            Console.WriteLine($"User PATH entries:   {status.UserPathEntries}");
            Console.WriteLine($"Machine PATH entries:{status.MachinePathEntries}");
            foreach (var diagnostic in status.Diagnostics)
            {
                Console.WriteLine($"[{(diagnostic.IsWarning ? "ВНИМАНИЕ" : "ИНФО")}] {diagnostic.Message}");
            }

            return 0;
        }

        if (subcommand == "checkpoints")
        {
            var checkpoints = await application.ListEnvironmentCheckpointsAsync(cancellationToken);
            if (checkpoints.Count == 0)
            {
                Console.WriteLine("Контрольные точки окружения не найдены.");
                return 0;
            }

            foreach (var checkpoint in checkpoints)
            {
                Console.WriteLine(
                    $"{checkpoint.CreatedAt:yyyy-MM-dd HH:mm:ss}  {checkpoint.Status,-15}  "
                    + $"{checkpoint.TransactionId}  {checkpoint.ProfileName}");
                Console.WriteLine($"  {checkpoint.ManifestPath}");
            }

            return 0;
        }

        if (subcommand == "rollback")
        {
            if (arguments.Count < 3)
            {
                Console.Error.WriteLine("Использование: winstate environment rollback <манифест|каталог> --yes");
                return 2;
            }

            if (!invocation.AssumeYes)
            {
                Console.Error.WriteLine("[ЗАЩИТА] Откат требует явный флаг --yes.");
                return 2;
            }

            var result = await application.RollbackEnvironmentAsync(arguments[2], cancellationToken);
            PrintExecution(result);
            return result.Succeeded ? 0 : 7;
        }

        if (subcommand is not ("plan" or "apply"))
        {
            Console.Error.WriteLine(
                "Использование: winstate environment [status|plan <профиль>|apply <профиль> --yes|checkpoints|rollback <точка> --yes]");
            return 2;
        }

        if (arguments.Count < 3)
        {
            Console.Error.WriteLine($"Использование: winstate environment {subcommand} <профиль>");
            return 2;
        }

        var plan = await application.PlanEnvironmentAsync(
            arguments[2],
            invocation.Variables,
            cancellationToken);
        PrintEnvironmentPlan(plan);
        if (!plan.Validation.IsValid)
        {
            return 3;
        }

        if (!plan.IsSupported)
        {
            return 6;
        }

        if (subcommand == "plan")
        {
            return 0;
        }

        if (!invocation.AssumeYes)
        {
            Console.Error.WriteLine("[ЗАЩИТА] Применение требует --yes после просмотра плана.");
            return 2;
        }

        var hasMachineActions = plan.Actions.Any(action => action.RequiresAdministrator);
        if (hasMachineActions && !invocation.AllowMachine)
        {
            Console.Error.WriteLine(
                "[ЗАЩИТА] План содержит Machine scope. Добавьте --allow-machine и запустите терминал от администратора.");
            return 2;
        }

        var execution = await application.ApplyEnvironmentAsync(
            arguments[2],
            invocation.Variables,
            invocation.AllowMachine,
            invocation.AutomaticRollback,
            cancellationToken);
        PrintExecution(execution);
        return execution.Succeeded ? 0 : 7;
    }

    private static void PrintEnvironmentPlan(EnvironmentPlanReport plan)
    {
        Console.WriteLine("ПЛАН ИЗМЕНЕНИЯ ОКРУЖЕНИЯ");
        Console.WriteLine(new string('─', 80));
        Console.WriteLine($"Профиль:          {plan.Loaded.Profile.Metadata.Name}");
        Console.WriteLine($"Поддерживается:   {plan.IsSupported}");
        Console.WriteLine($"Изменений:        {plan.Summary.Changes}");
        Console.WriteLine($"Machine actions:  {plan.Summary.AdministratorActions}");
        Console.WriteLine($"Максимальный риск:{plan.Summary.MaximumRisk}");
        foreach (var issue in plan.Validation.Issues)
        {
            Console.WriteLine($"[ОШИБКА] {issue.Path}: {issue.Message}");
        }

        foreach (var diagnostic in plan.Diagnostics)
        {
            Console.WriteLine($"[{(diagnostic.IsWarning ? "ВНИМАНИЕ" : "ИНФО")}] {diagnostic.Message}");
        }

        foreach (var action in plan.Actions)
        {
            var scope = Property(action, "scope");
            var resource = action.Resource.ResourceType.EndsWith("variable", StringComparison.Ordinal)
                ? Property(action, "name")
                : Property(action, "path");
            Console.WriteLine($"[{action.Risk,-6}] {scope,-7} {action.Operation,-8} {resource}");
            Console.WriteLine($"         {action.Explanation}");
        }

        if (plan.Actions.Count == 0 && plan.Validation.IsValid && plan.IsSupported)
        {
            Console.WriteLine("[ГОТОВО] Изменения не требуются.");
        }
    }

    private static void PrintExecution(EnvironmentExecutionReport result)
    {
        Console.WriteLine(new string('─', 80));
        Console.WriteLine($"Транзакция:       {result.TransactionId}");
        Console.WriteLine($"Профиль:          {result.ProfileName}");
        Console.WriteLine($"Успешно:          {result.Succeeded}");
        Console.WriteLine($"Проверено:        {result.Verified}");
        Console.WriteLine($"Выполнен откат:   {result.RolledBack}");
        Console.WriteLine($"Контрольная точка:{result.CheckpointManifest ?? "нет"}");
        foreach (var action in result.Actions)
        {
            Console.WriteLine($"[{action.Status}] {action.ActionId}: {action.Message}");
        }

        Console.WriteLine(result.Message);
    }

    private static string Property(WinState.Domain.Planning.PlannedAction action, string name)
        => action.Resource.Properties.TryGetValue(name, out var value)
            ? value.Value ?? string.Empty
            : string.Empty;

    private static int Config(WinStateApplication application, IReadOnlyList<string> arguments)
    {
        var subcommand = arguments.Count > 1 ? arguments[1].ToLowerInvariant() : "show";
        if (subcommand == "path")
        {
            Console.WriteLine(application.Options.ConfigPath);
            return 0;
        }

        if (subcommand != "show")
        {
            Console.Error.WriteLine("Использование: winstate config [show|path]");
            return 2;
        }

        Console.WriteLine($"Домашний каталог: {application.Options.HomeDirectory}");
        Console.WriteLine($"Профили:          {application.Options.ProfilesDirectory}");
        Console.WriteLine($"База данных:      {application.Options.DatabasePath}");
        Console.WriteLine($"Журналы:          {application.Options.LogsDirectory}");
        Console.WriteLine($"Конфигурация:     {application.Options.ConfigPath}");
        Console.WriteLine($"Переносной режим: {application.Options.PortableMode}");
        Console.WriteLine($"Уровень журнала:  {application.Options.MinimumLogLevel}");
        return 0;
    }

    private static async Task<int> StorageAsync(
        WinStateApplication application,
        IReadOnlyList<string> arguments,
        CancellationToken cancellationToken)
    {
        var subcommand = arguments.Count > 1 ? arguments[1].ToLowerInvariant() : "status";
        if (subcommand is not ("migrate" or "status"))
        {
            Console.Error.WriteLine("Использование: winstate storage [migrate|status]");
            return 2;
        }

        await application.InitializeStorageAsync(cancellationToken);
        var status = await application.GetStorageStatusAsync(cancellationToken);
        Console.WriteLine($"База данных: {status.DatabasePath}");
        Console.WriteLine($"Миграций:    {status.AppliedMigrations}");
        Console.WriteLine($"Схема:       {status.LatestMigrationVersion}");
        Console.WriteLine($"Размер:      {status.DatabaseSizeBytes} байт");
        return 0;
    }

    private static int Unknown(string command)
    {
        Console.Error.WriteLine($"[ОШИБКА] Неизвестная команда: {command}");
        Console.Error.WriteLine("Выполните: winstate --help");
        return 2;
    }

    private static void PrintHelp()
    {
        Console.WriteLine("""
        WINSTATE
        Управление конфигурацией Windows и рабочего окружения как кодом.

        Основные команды:
          winstate                                  Открыть интерактивную панель
          winstate ui [--demo] [--legacy]           Forge 2.0, CI-превью или прежняя панель
          winstate --help                           Показать справку
          winstate --version                        Показать версию
          winstate architecture                     Показать границы модулей
          winstate doctor [--home <путь>]           Проверить конфигурацию и SQLite
          winstate validate <профиль>               Проверить полный YAML-профиль
          winstate capture <снимок.yaml> [название] [--windows-settings] Создать YAML-снимок
          winstate fleet register|serve|report|list  Контур управления устройствами
          winstate fleet devices|status|rotate|revoke|assign|archive  Жизненный цикл устройств
          winstate fleet approve|publish|fetch|stage  Подписанные профили; без apply
          winstate fleet watch|agent-status           Цикл наблюдения и очередь
          winstate fleet overview|metrics|query       Сводка, метрики, поиск отчётов
          winstate fleet dashboard <port> <seconds>    Локальная веб-панель
          winstate fleet config-init|config-check|probe|run-config  Развёртывание агента
          winstate readiness                        Структурная проверка готовности (JSON)
          winstate policy validate <policy.json>     Проверить политику
          winstate policy check|record <policy.json> <профиль>  Проверить соответствие
          winstate policy watch <policy.json> <профиль> <секунды> <запуски>  Мониторинг
          winstate snapshot record <профиль>       Сохранить историю соответствия ресурсов
          winstate snapshot list|inspect <id>      История и состав снимков
          winstate snapshot compare <id1> <id2> [отчёт.json] Сравнить статусы ресурсов
          winstate snapshot verify <снимок.yaml>   Проверить SHA-256 YAML
          winstate drift <профиль> [отчёт.json]     Найти отклонения без изменений системы

        Supply Chain Security:
          winstate security verify-release <file> <commit>   Проверить GitHub attestation (gh)
          winstate security sign <file> <private.pem> <sig>  Подписать артефакт ECDSA P-256
          winstate security verify-signature <file> <public.pem> <sig> Проверить detached signature

        Portable Environment:
          winstate bundle pack <profile> <zip>       Собрать исходники, все модули и Workspace source
          winstate bundle inspect|verify <zip>       Проверить манифест и SHA-256
          winstate bundle unpack <zip> <каталог>     Импорт в новый каталог без применения
          winstate cache add <file> <sha256>         Сохранить проверенный локальный артефакт
          winstate cache list                       Инвентарь кеша
          winstate cache verify <sha256>             Проверить сохранённые байты
          winstate cache get <sha256> <file>         Извлечь проверенный артефакт без перезаписи

        Profile Engine 2.0:
          winstate profile inspect <profile>        Выбранные inputs и layers
          winstate profile lock <profile>           Создать / явно обновить lock
          winstate profile verify-lock <profile>    Проверить lock
          winstate profile secrets <profile>        Проверить наличие внешних secret refs
          winstate profile plan <profile>           План всех providers
          winstate profile apply <profile> --yes    Единая транзакция
                    [--allow-delete] [--allow-modules] [--allow-machine]
                    [--allow-critical] [--allow-irreversible]

        Workspace Control:
          winstate workspace status                 Показать ownership и последнюю транзакцию
          winstate workspace validate <manifest>    Проверить JSON manifest или YAML v2
          winstate workspace plan <manifest>        Построить план и JSON/Markdown-отчёт
                    [--report <каталог>]
          winstate workspace apply <manifest>       Применить после просмотра плана
                    --yes [--allow-modules] [--allow-delete]
          winstate workspace rollback <transaction> Восстановить обратимые действия с --yes

        Transaction Engine 2.0:
          winstate transaction list                 Список общих транзакций
          winstate transaction inspect <id>         Состояние и контрольные точки
          winstate transaction recover <id>         Сверить незавершённое действие с системой
          winstate transaction resume <id> --yes    Продолжить подтверждённую транзакцию
          winstate transaction rollback <id> --yes  Восстановить контрольные точки
          winstate transaction acknowledge <id> --yes  Закрыть после ручной проверки (без мутаций)

        Система и восстановление:
          winstate windows inventory                Схемы питания, GUID адаптеров, шрифты, Terminal (JSON)
          winstate environment status               Показать состояние Environment Provider
          winstate environment plan <профиль>       Построить безопасный план
          winstate environment apply <профиль>      Применить план с --yes
          winstate environment checkpoints          Показать контрольные точки
          winstate environment rollback <путь>      Выполнить откат с --yes
          winstate update restore <backup>           Восстановить updater backup с --yes
                    [--install <каталог>]
          winstate config [show|path]               Показать вычисленные настройки
          winstate storage [migrate|status]         Управлять локальной схемой SQLite

        Безопасность Workspace Control:
          Удаляются только ресурсы, записанные в ownership ledger WinState.
          Непустые каталоги и PowerShell modules автоматически не удаляются.
          --allow-modules отдельно разрешает Install-Module для CurrentUser.
          --allow-delete отдельно разрешает управляемые удаления.
          Перед каждой заменой файла и настройкой Git создаётся backup.
        """);
    }

    private static void PrintArchitecture()
    {
        Console.WriteLine("""
        Terminal UI → App workflows → Core engines → Provider contracts
                          │                │                 │
                          ├─ Capture/Drift ├─ Profile Engine ├─ Environment
                          ├─ Workspace     ├─ Apply Engine   ├─ WinGet / DISM
                          ├─ Recovery      └─ Ownership      ├─ Windows System
                          └─ SQLite Storage                  └─ Git / PS / Files

        Workspace:      plan → ownership gate → checkpoint → apply → report → rollback
        Ownership:      versioned JSON ledger с migration compatibility
        Reports:        атомарные JSON и Markdown для plan/apply
        Recovery:       safety backup и отложенное восстановление updater backup
        """);
    }

    private sealed record CliInvocation(
        IReadOnlyList<string> Arguments,
        string? HomeOverride,
        IReadOnlyDictionary<string, string> Variables,
        bool AssumeYes,
        bool AllowMachine,
        bool AutomaticRollback)
    {
        public static CliInvocation Parse(IReadOnlyList<string> args)
        {
            var filtered = new List<string>();
            var variables = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            string? home = null;
            var assumeYes = false;
            var allowMachine = false;
            var automaticRollback = true;
            for (var index = 0; index < args.Count; index++)
            {
                if (args[index].Equals("--home", StringComparison.OrdinalIgnoreCase))
                {
                    if (index + 1 >= args.Count || string.IsNullOrWhiteSpace(args[index + 1]))
                    {
                        throw new ArgumentException("После --home необходимо указать путь.");
                    }

                    home = args[++index];
                    continue;
                }

                if (args[index].Equals("--var", StringComparison.OrdinalIgnoreCase))
                {
                    if (index + 1 >= args.Count)
                    {
                        throw new ArgumentException("После --var необходимо указать имя=значение.");
                    }

                    var assignment = args[++index];
                    var separator = assignment.IndexOf('=');
                    if (separator <= 0)
                    {
                        throw new ArgumentException("Некорректная переменная. Используйте имя=значение; значение не выводится.");
                    }

                    variables[assignment[..separator].Trim()] = assignment[(separator + 1)..];
                    continue;
                }

                if (args[index].Equals("--yes", StringComparison.OrdinalIgnoreCase))
                {
                    assumeYes = true;
                    continue;
                }

                if (args[index].Equals("--allow-machine", StringComparison.OrdinalIgnoreCase))
                {
                    allowMachine = true;
                    continue;
                }

                if (args[index].Equals("--no-auto-rollback", StringComparison.OrdinalIgnoreCase))
                {
                    automaticRollback = false;
                    continue;
                }

                filtered.Add(args[index]);
            }

            return new CliInvocation(
                filtered,
                home,
                variables,
                assumeYes,
                allowMachine,
                automaticRollback);
        }
    }
}
