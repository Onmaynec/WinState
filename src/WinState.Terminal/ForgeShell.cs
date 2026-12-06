using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json;
using Spectre.Console;
using WinState.App;
using WinState.App.Diagnostics;
using WinState.Apply;
using WinState.Core.Profiles;
using WinState.Domain.Configuration;
using WinState.Domain.Errors;
using WinState.Domain.Planning;
using WinState.Domain.Providers;
using WinState.Domain.Transactions;

namespace WinState.Terminal;

internal sealed record ForgeMenuItem(string Id, string Title);

/// <summary>Единая терминальная панель. Не обращается к системным API и не изменяет ресурсы напрямую.</summary>
public sealed class ForgeShell
{
    internal static readonly IReadOnlyList<ForgeMenuItem> MainMenu =
    [
        new("overview", "Обзор"),
        new("profiles", "Профили и план"),
        new("workspace", "Workspace"),
        new("drift", "Снимки и отклонения"),
        new("transactions", "Транзакции"),
        new("doctor", "Диагностика"),
        new("legacy", "Обновления и прежний интерфейс"),
        new("portable", "Переносимое окружение"),
        new("exit", "Выход")
    ];

    private static readonly ForgeMenuItem Back = new("back", "Назад");
    private readonly WinStateApplication _app;
    private readonly IAnsiConsole _console;
    private readonly IReadOnlyDictionary<string, string>? _variables;

    public ForgeShell(WinStateApplication application, IAnsiConsole? console = null,
        IReadOnlyDictionary<string, string>? variables = null)
    {
        _app = application ?? throw new ArgumentNullException(nameof(application));
        _console = console ?? AnsiConsole.Console;
        _variables = variables;
    }

    public async Task<int> RunAsync(bool demoMode, CancellationToken token)
    {
        if (demoMode)
        {
            RenderDemo();
            return 0;
        }

        try
        {
            while (!token.IsCancellationRequested)
            {
                Header("Центр управления");
                var choice = _console.Prompt(CreateMenu("Раздел", MainMenu));
                if (choice.Id == "exit")
                    return 0;
                try
                {
                    switch (choice.Id)
                    {
                        case "overview": await OverviewAsync(token); break;
                        case "profiles": await ProfilesAsync(token); break;
                        case "workspace": await WorkspaceAsync(token); break;
                        case "drift": await DriftAsync(token); break;
                        case "transactions": await TransactionsAsync(token); break;
                        case "doctor": await DoctorAsync(token); break;
                        case "portable": await PortableAsync(token); break;
                        case "legacy": return await new CyberForgeShell(_app).RunAsync(false, token);
                    }
                }
                catch (Exception ex) when (IsOperationError(ex))
                {
                    _console.MarkupLine("[red]Операция остановлена.[/]");
                    Line(ex.Message);
                    Pause();
                }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            return 130;
        }
        return 130;
    }

    internal static bool IsOperationError(Exception ex) =>
        ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidDataException
            or InvalidOperationException or PlatformNotSupportedException or JsonException
            or WinStateDomainException or ProcessTerminationException
            or System.ComponentModel.Win32Exception;

    internal static SelectionPrompt<ForgeMenuItem> CreateMenu(string title, IEnumerable<ForgeMenuItem> entries)
        => new SelectionPrompt<ForgeMenuItem>()
            .Title(Safe(title))
            .PageSize(12)
            .HighlightStyle(new Style(Color.Black, Color.Cyan1))
            .UseConverter(item => Safe(item.Title))
            .AddChoices(entries);

    // Текст из YAML, имён файлов и журналов никогда не становится ANSI/Spectre markup.
    internal static string Safe(string? value) => Markup.Escape(new string((value ?? "—")
        .Select(c => char.IsControl(c) || char.GetUnicodeCategory(c) == UnicodeCategory.Format ? ' ' : c)
        .ToArray()));

    internal static bool Matches(string? query, params string[] fields)
    {
        var terms = (query ?? string.Empty).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        return terms.All(term => fields.Any(field => field.Contains(term, StringComparison.OrdinalIgnoreCase)));
    }

    private string Choose(string title, params ForgeMenuItem[] items)
        => _console.Prompt(CreateMenu(title, items)).Id;

    private string Read(string label)
        => _console.Prompt(new TextPrompt<string>(Safe(label)).AllowEmpty()).Trim();

    internal static SelectionPrompt<ForgeMenuItem> CreateConfirmationPrompt(string question)
        => CreateMenu(question, [new("no", "Нет — отменить"), new("yes", "Да — подтвердить")]);

    private bool Confirm(string question)
        => _console.Prompt(CreateConfirmationPrompt(question)).Id == "yes";

    private void Pause() => _ = Choose("Продолжить", Back);

    private void Header(string title)
    {
        _console.MarkupLine("[bold cyan1]WINSTATE / FORGE 2.0[/] [grey]FORGE CONTROL FABRIC[/]");
        Line($"Версия {WinStateApplication.Version} · {title}");
        _console.Write(new Rule().RuleStyle("grey"));
    }

    private void Line(string? value) => _console.MarkupLine(Safe(value));

    private void RenderTable(string[] columns, IEnumerable<string?[]> rows)
    {
        var table = new Table().Border(TableBorder.Rounded);
        foreach (var column in columns)
            table.AddColumn(Safe(column));
        foreach (var row in rows)
            table.AddRow(row.Select(Safe).ToArray());
        _console.Write(table);
    }

    private void Pairs(params (string Name, string? Value)[] items)
        => RenderTable(["Параметр", "Значение"], items.Select(item => new[] { item.Name, item.Value }));

    private void RenderDemo()
    {
        Header("Демонстрация — только отображение");
        // Только регистрация провайдеров, никакого discovery, базы, отчётов или применения.
        RenderTable(["Раздел", "Назначение"], MainMenu.Select(item => new[] { item.Id, item.Title }));
        RenderTable(["Провайдер", "Статус"], _app.RegisteredApplyProviders.OrderBy(id => id, StringComparer.Ordinal)
            .Select(id => new[] { id, "Зарегистрирован" }));
        Line("DEMO: профили / Workspace / Drift / транзакции / диагностика");
        Line("Демонстрация не выполняет системные операции.");
    }

    private async Task OverviewAsync(CancellationToken token)
    {
        Header("Обзор");
        var profiles = await _app.ListProfilesAsync(token);
        var status = await _app.GetUnifiedApplyStatusAsync(token);
        var workspace = await _app.GetWorkspaceStatusAsync(token);
        Pairs(("Платформа", RuntimeInformation.OSDescription),
            ("Архитектура", RuntimeInformation.OSArchitecture.ToString()),
            ("Режим", _app.Options.PortableMode ? "Portable" : "Пользовательские данные"),
            ("Повышенные права", ApplyEngine.IsAdministrator() ? "Да" : "Нет"),
            ("Каталог", _app.Options.HomeDirectory),
            ("Профили YAML", profiles.Count.ToString(CultureInfo.InvariantCulture)),
            ("Транзакции", status.Transactions.ToString(CultureInfo.InvariantCulture)),
            ("Доступно resume", status.ResumableTransactions.ToString(CultureInfo.InvariantCulture)),
            ("Ожидают перезагрузки", status.RebootPendingTransactions.ToString(CultureInfo.InvariantCulture)),
            ("Workspace: файлы / каталоги", $"{workspace.OwnedFiles} / {workspace.OwnedDirectories}"),
            ("Workspace: Git / модули", $"{workspace.OwnedGitSettings} / {workspace.OwnedModules}"));
        Line("Зарегистрированные провайдеры: " + string.Join(", ", status.RegisteredProviders));
        Pause();
    }

    private async Task<string?> PickProfileAsync(bool workspace, CancellationToken token)
    {
        var source = Choose("Выбор профиля", new("catalog", "Найти YAML в каталоге"),
            new("path", workspace ? "Указать путь к YAML или JSON" : "Указать путь к YAML"), Back);
        if (source == "back") return null;
        if (source == "path")
        {
            var path = Read("Путь (пусто — назад):").Trim('"');
            if (string.IsNullOrWhiteSpace(path)) return null;
            var ext = Path.GetExtension(path);
            if (!ext.Equals(".yaml", StringComparison.OrdinalIgnoreCase)
                && !ext.Equals(".yml", StringComparison.OrdinalIgnoreCase)
                && !(workspace && ext.Equals(".json", StringComparison.OrdinalIgnoreCase)))
                throw new ArgumentException("Ожидается YAML" + (workspace ? " или JSON." : "."));
            path = Path.GetFullPath(path);
            if (!File.Exists(path)) throw new FileNotFoundException("Профиль не найден.", path);
            return path;
        }

        var query = Read("Поиск по имени или пути (пусто — все):");
        var entries = (await _app.ListProfilesAsync(token))
            .Where(item => Matches(query, item.Name, item.Path)).ToArray();
        if (entries.Length == 0)
        {
            Line("Подходящие профили не найдены. Можно указать путь вручную.");
            Pause();
            return null;
        }
        var selected = _console.Prompt(CreateMenu($"Профили: {entries.Length}",
            new[] { Back }.Concat(entries.Select(item =>
                new ForgeMenuItem(item.Path, $"{item.Name} · {item.Path}")))));
        return selected.Id == Back.Id ? null : selected.Id;
    }

    private async Task PortableAsync(CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            Header("Переносимое окружение");
            var choice = Choose("Действие", new("pack", "Собрать ZIP профиля"),
                new("verify", "Проверить и показать комплект"), new("unpack", "Импортировать комплект"),
                new("cache-list", "Инвентарь офлайн-кеша"), new("cache-add", "Добавить локальный артефакт"),
                new("cache-verify", "Проверить SHA-256 артефакта"), new("cache-get", "Извлечь артефакт"), Back);
            if (choice == "back") return;
            if (choice == "pack")
            {
                var profile = await PickProfileAsync(false, token);
                if (profile is null) continue;
                var zip = Read("Новый ZIP:");
                if (zip.Length == 0 || !Confirm("Комплект включает исходные файлы. Убедитесь, что в них нет секретов. Создать ZIP?"))
                    continue;
                ShowBundle(await PortableBundle.PackAsync(profile, zip, token));
            }
            else if (choice is "verify" or "unpack")
            {
                var zip = Read("Путь к ZIP:");
                if (zip.Length == 0) continue;
                ShowBundle(await PortableBundle.VerifyAsync(zip, token));
                if (choice == "unpack")
                {
                    var destination = Read("Новый каталог (не должен существовать):");
                    if (destination.Length != 0 && Confirm("Импортировать исходники без применения?"))
                        Line("Профиль: " + await PortableBundle.UnpackAsync(zip, destination, token));
                }
                Line("SHA-256 не подтверждает происхождение. Проверьте профиль и план перед применением.");
            }
            else if (choice == "cache-list")
            {
                Line("Инвентарь без проверки целостности:");
                RenderTable(["SHA-256", "Байт"], _app.Cache.List()
                    .Select(item => new[] { item.Sha256, item.SizeBytes.ToString(CultureInfo.InvariantCulture) }));
            }
            else
            {
                var hash = Read("Ожидаемый SHA-256:");
                if (hash.Length == 0) continue;
                CachedArtifact artifact;
                if (choice == "cache-verify") artifact = await _app.Cache.VerifyAsync(hash, token);
                else
                {
                    var path = Read(choice == "cache-add" ? "Локальный исходный файл:" : "Новый файл назначения:");
                    if (path.Length == 0 || !Confirm("Скопировать проверенные байты без запуска артефакта?")) continue;
                    artifact = choice == "cache-add" ? await _app.Cache.AddAsync(path, hash, token) :
                        await _app.Cache.ExportAsync(hash, path, token);
                }
                Pairs(("SHA-256", artifact.Sha256), ("Байт", artifact.SizeBytes.ToString(CultureInfo.InvariantCulture)));
            }
            Pause();
        }
    }

    private void ShowBundle(BundleManifest manifest)
    {
        Pairs(("Корневой профиль", manifest.RootProfile), ("Схема комплекта", manifest.SchemaVersion.ToString()));
        RenderTable(["Путь", "Тип", "Байт", "SHA-256"], manifest.Files.Select(file =>
            new[] { file.Path, file.Kind, file.SizeBytes.ToString(CultureInfo.InvariantCulture), file.Sha256 }));
    }

    private async Task ProfilesAsync(CancellationToken token)
    {
        var path = await PickProfileAsync(false, token);
        if (path is null) return;
        while (!token.IsCancellationRequested)
        {
            Header("Профиль");
            Line(path);
            var choice = Choose("Действие", new("inspect", "Проверить и показать состав"),
                new("lock", "Создать / обновить lock"), new("verify", "Проверить lock"),
                new("plan", "Построить план"), new("apply", "Просмотреть и применить"), Back);
            if (choice == "back") return;
            if (choice is "plan" or "apply")
            {
                await ProfilePlanAsync(path, choice == "apply", token);
            }
            else if (choice == "lock")
            {
                var loaded = await _app.LoadProfileForToolsAsync(path, _variables, true, false, true, token);
                ShowProfile(loaded);
                if (Confirm("Записать lock-файл для показанных входов?"))
                    Line("Lock: " + await ProfileLockFile.WriteAsync(loaded, token));
            }
            else
            {
                var loaded = await _app.LoadProfileForToolsAsync(path, _variables, false, choice == "verify", true, token);
                ShowProfile(loaded);
                if (choice == "verify") Line("Lock соответствует выбранным входам.");
            }
            Pause();
        }
    }

    private void ShowProfile(LoadedProfile loaded)
    {
        var graph = loaded.SourceGraph!;
        Pairs(("Название", loaded.Profile.Metadata.Name), ("Схема", graph.SchemaVersion.ToString()),
            ("Цель", $"{graph.Target.Os}/{graph.Target.Architecture}"),
            ("Lock", File.Exists(ProfileLockFile.GetPath(graph.RootPath)) ? "Присутствует" : "Не создан"),
            ("Пакеты / компоненты", $"{loaded.Profile.Packages.Count} / {loaded.Profile.Features.Count}"),
            ("Workspace", loaded.Workspace is { HasResources: true } ? "Есть ресурсы" : "Нет ресурсов"),
            ("Переменные", graph.Variables.Count.ToString()));
        RenderTable(["Вход", "Тип", "SHA-256"], graph.Inputs
            .Select(item => new[] { item.Path, item.Kind, item.Sha256 }));
        Line("Слои: " + string.Join(" → ", graph.Layers.Select(item => item.Origin)));
        if (graph.Secrets.Count > 0)
            RenderTable(["Ссылка на секрет", "Доступность"], graph.Secrets.Select(item =>
                new[] { item.Name, item.Available ? "Есть" : "Отсутствует" }));
        Line("Значения переменных, секретов и файлов не выводятся.");
    }

    private async Task ProfilePlanAsync(string path, bool execute, CancellationToken token)
    {
        var report = await _app.PlanUnifiedApplyAsync(path, _variables, token);
        Header("Единый план");
        Pairs(("Профиль", report.Loaded.Profile.Metadata.Name),
            ("Действий", report.Plan.OrderedActions.Count.ToString()),
            ("Максимальный риск", report.Plan.MaximumRisk.ToString()),
            ("Повышенные права", report.Plan.RequiresAdministrator ? "Требуются" : "Не требуются"),
            ("Перезагрузка", report.Plan.RequiresReboot ? "Возможна; автоматически не выполняется" : "Не требуется"),
            ("Без отката", report.Plan.ContainsIrreversible ? "Есть" : "Нет"));
        foreach (var issue in report.Validation.Issues) Line($"{issue.Code}: {issue.Message}");
        foreach (var diagnostic in report.Diagnostics) Line($"{diagnostic.Code}: {diagnostic.Message}");
        RenderTable(["Провайдер", "Ресурс", "Действие", "Риск", "Откат", "Описание"],
            report.Plan.OrderedActions.Select(action => new[] { action.ProviderId, action.Resource.Identity,
                action.Operation.ToString(), action.Risk.ToString(), action.SupportsRollback ? "Да" : "Нет", action.Explanation }));
        if (!report.Validation.IsValid || !report.IsSupported)
        {
            Line("Применение заблокировано: профиль невалиден или провайдер недоступен.");
            return;
        }
        if (report.Plan.OrderedActions.Count == 0)
        {
            Line("Изменения не требуются.");
            return;
        }
        var fingerprint = PlanReviewFingerprint.ForProfile(report);
        Line($"Отпечаток плана: {fingerprint}");
        if (!execute) return;
        if (report.Plan.RequiresAdministrator && !ApplyEngine.IsAdministrator())
        {
            Line("Запустите WinState с повышенными правами для этих действий.");
            return;
        }

        if (!Confirm("Применить только этот проверенный план?")) return;
        var admin = report.Plan.RequiresAdministrator;
        var critical = report.Plan.MaximumRisk >= RiskLevel.Critical;
        var irreversible = report.Plan.ContainsIrreversible;
        var delete = report.Plan.OrderedActions.Any(a => a.ProviderId == "workspace" && a.Operation == ActionType.Remove);
        var modules = report.Plan.OrderedActions.Any(a => a.ProviderId == "workspace" && a.Resource.ResourceType == "powershell.modules");
        if ((admin && !Confirm("Разрешить операции администратора?"))
            || (critical && !Confirm("Разрешить критические операции?"))
            || (irreversible && !Confirm("Разрешить операции без гарантированного отката?"))
            || (delete && !Confirm("Разрешить удаление управляемых Workspace-ресурсов?"))
            || (modules && !Confirm("Разрешить установку PowerShell-модулей?")))
            return;

        ShowExecution(await _app.ApplyReviewedUnifiedAsync(path, _variables, fingerprint,
            new ApplyEngineOptions
            {
                AllowAdministrator = admin, AllowCritical = critical, AllowIrreversible = irreversible,
                AllowWorkspaceDelete = delete, AllowWorkspaceModules = modules,
                AllowReboot = false, AutomaticRollback = true
            }, token));
    }

    private async Task WorkspaceAsync(CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            Header("Workspace");
            var choice = Choose("Действие", new("status", "Состояние ownership"),
                new("validate", "Проверка манифеста"), new("plan", "План и отчёт"),
                new("apply", "Просмотреть и применить"), Back);
            if (choice == "back") return;
            if (choice == "status")
            {
                var status = await _app.GetWorkspaceStatusAsync(token);
                Pairs(("Ownership", status.OwnershipPath), ("Git", status.OwnedGitSettings.ToString()),
                    ("PowerShell", status.OwnedModules.ToString()), ("Файлы", status.OwnedFiles.ToString()),
                    ("Каталоги", status.OwnedDirectories.ToString()), ("Последняя транзакция", status.LatestTransactionPath));
            }
            else
            {
                var path = await PickProfileAsync(true, token);
                if (path is null) continue;
                if (choice == "validate")
                {
                    var validation = await _app.ValidateWorkspaceAsync(path, token, _variables);
                    Line(validation.IsValid ? "Манифест корректен." : "Манифест содержит ошибки.");
                    foreach (var issue in validation.Issues) Line(issue);
                }
                else
                {
                    await WorkspacePlanAsync(path, choice == "apply", token);
                }
            }
            Pause();
        }
    }

    private async Task WorkspacePlanAsync(string path, bool execute, CancellationToken token)
    {
        var reviewed = await _app.ReviewWorkspaceAsync(path, null, token, _variables);
        var report = reviewed.Plan;
        Header("План Workspace");
        Pairs(("Название", report.Name), ("Действий", report.Changes.ToString()),
            ("Удалений", report.DestructiveChanges.ToString()), ("Без отката", report.IrreversibleChanges.ToString()),
            ("JSON", report.JsonReportPath), ("Markdown", report.MarkdownReportPath));
        Line("Отчёты и журналы могут содержать конфигурацию. Не публикуйте их.");
        RenderTable(["Провайдер", "Ресурс", "Действие", "Риск", "Откат", "Описание"],
            report.Actions.Select(action => new[] { action.Provider, action.Resource, action.Operation,
                action.Risk, action.SupportsRollback ? "Да" : "Нет",
                (action.Blocked ? "Заблокировано: " : "") + action.Explanation }));
        foreach (var diagnostic in report.Diagnostics) Line(diagnostic);
        var fingerprint = reviewed.Fingerprint;
        if (fingerprint is null)
        {
            Line("Применение заблокировано.");
            return;
        }
        if (report.Changes == 0) { Line("Изменения не требуются."); return; }
        Line("Отпечаток плана: " + fingerprint);
        if (!execute || !Confirm("Применить только этот план Workspace?")) return;
        var modules = report.Actions.Any(action => action.Provider == "powershell.modules");
        var delete = report.DestructiveChanges > 0;
        if ((modules && !Confirm("Разрешить установку PowerShell-модулей?"))
            || (report.IrreversibleChanges > 0 && !Confirm("Разрешить операции без автоматического отката?"))
            || (delete && !Confirm("Разрешить удаление управляемых ресурсов?")))
            return;
        var result = await _app.ApplyReviewedWorkspaceAsync(path, fingerprint, modules, delete, null, token, _variables);
        Pairs(("Транзакция", result.TransactionId), ("Результат", result.Succeeded ? "Успешно" : "Ошибка"),
            ("Изменено", result.AppliedActions.ToString()), ("Ошибок", result.FailedActions.ToString()),
            ("Откат", result.RolledBack ? "Выполнен" : "Не подтверждён"),
            ("Журнал", result.TransactionPath), ("Отчёт", result.MarkdownReportPath));
        Line("Подробности результата доступны в разделе «Транзакции».");
    }

    private async Task DriftAsync(CancellationToken token)
    {
        Header("Снимки и отклонения");
        var choice = Choose("Действие", new("drift", "Найти отклонения"), new("capture", "Создать YAML-снимок"),
            new("record", "Записать состояние профиля в историю"), new("history", "История и сравнение"), new("verify", "Проверить YAML-снимок"), Back);
        if (choice == "back") return;
        if (choice == "record")
        {
            var path = await PickProfileAsync(false, token);
            if (path is null || !Confirm("Сохранить локальные статусы ресурсов в историю без изменения системы?")) return;
            var record = await _app.RecordSnapshotAsync(path, _variables, token);
            Pairs(("ID", record.Id), ("Совпадают", record.Matched.ToString()), ("Отклонения", record.Drift.ToString()),
                ("Блокировано", record.Blocked.ToString()), ("Неизвестно", record.Unknown.ToString()));
        }
        else if (choice == "history")
        {
            var history = await _app.ListSnapshotsAsync(token);
            if (history.Count == 0) { Line("История пуста."); Pause(); return; }
            RenderTable(["ID", "Время", "Профиль", "Совпадают", "Drift", "Блок/неизв."], history.Select(item => new[]
                { item.Id, item.CapturedAt.ToLocalTime().ToString("g"), item.ProfileName, item.Matched.ToString(), item.Drift.ToString(), $"{item.Blocked}/{item.Unknown}" }));
            var id = Read("ID для просмотра (пусто — назад):");
            if (string.IsNullOrWhiteSpace(id)) return;
            var record = await _app.ReadSnapshotAsync(id.Trim(), token);
            RenderTable(["Провайдер", "Ресурс", "Статус"], record.Resources.Select(item => new[] { item.Provider, item.Resource, item.Status }));
            var after = Read("ID второго снимка для сравнения (пусто — назад):");
            if (!string.IsNullOrWhiteSpace(after))
            {
                var comparison = await _app.CompareSnapshotsAsync(record.Id, after.Trim(), null, token);
                Pairs(("Сопоставимо", comparison.IsConclusive.ToString()), ("Не изменились", comparison.Unchanged.ToString()));
                RenderTable(["Ресурс", "Изменение", "Было", "Стало"], comparison.Differences.Select(item =>
                    new[] { item.Resource, item.Change, item.BeforeStatus ?? "—", item.AfterStatus ?? "—" }));
            }
        }
        else if (choice == "verify")
        {
            var path = Read("Путь YAML-снимка (пусто — назад):").Trim('"');
            if (string.IsNullOrWhiteSpace(path)) return;
            var result = await CaptureIntegrity.VerifyAsync(path, token);
            Pairs(("SHA-256", result.ActualSha256), ("Целостность", result.Matches ? "Подтверждена" : "Нарушена"));
        }
        else if (choice == "capture")
        {
            var path = Read("Путь нового YAML-снимка (пусто — назад):").Trim('"');
            if (string.IsNullOrWhiteSpace(path)) return;
            if (!path.EndsWith(".yaml", StringComparison.OrdinalIgnoreCase) && !path.EndsWith(".yml", StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("Укажите расширение YAML.");
            path = Path.GetFullPath(path);
            // Capture не перезаписывает существующие файлы.
            if (File.Exists(path) || File.Exists(path + ".snapshot.json") || File.Exists(path + ".tmp"))
                throw new InvalidOperationException("Снимок уже существует. Выберите новый путь.");
            var name = Read("Название снимка (пусто — автоматически):");
            if (!Confirm("Экспортировать состояние в указанный локальный файл?")) return;
            var settings = Confirm("Добавить Windows Settings (машинно-зависимые GUID, шрифты, фрагменты Terminal)?");
            var capture = await _app.CaptureAsync(path, name, token, settings);
            Pairs(("Профиль", capture.ProfilePath), ("Манифест", capture.ManifestPath),
                ("SHA-256", capture.Sha256), ("Пропущено возможных секретов", capture.Counts.SkippedSensitiveValues.ToString()));
            foreach (var diagnostic in capture.Diagnostics) Line(diagnostic);
        }
        else
        {
            var path = await PickProfileAsync(false, token);
            if (path is null) return;
            var reportPath = Read("Путь JSON-отчёта (пусто — без отчёта):").Trim('"');
            if (reportPath.Length != 0)
            {
                reportPath = Path.GetFullPath(reportPath);
                if (!reportPath.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
                    throw new ArgumentException("Для отчёта требуется расширение JSON.");
                if (File.Exists(reportPath) || File.Exists(reportPath + ".tmp"))
                    throw new InvalidOperationException("Отчёт уже существует. Выберите новый путь.");
            }
            var drift = await _app.CheckDriftAsync(path, _variables, reportPath.Length == 0 ? null : reportPath, token);
            var result = !drift.IsValid ? "Невалидный профиль" : !drift.IsSupported ? "Провайдер недоступен"
                : drift.HasDrift ? "Обнаружены отклонения" : "Отклонений нет";
            Pairs(("Результат", result), ("Изменений", drift.Changes.ToString()), ("Риск", drift.MaximumRisk),
                ("Отчёт", drift.ReportPath), ("Совпадают", drift.MatchedResources.ToString()),
                ("Блокировано", drift.BlockedResources.ToString()), ("Неизвестно", drift.UnknownResources.ToString()));
            RenderTable(["Ресурс", "Провайдер", "Действие", "Риск"], drift.Actions.Select(action =>
                new[] { action.Resource, action.ProviderId, action.Operation, action.Risk }));
            foreach (var diagnostic in drift.Diagnostics) Line(diagnostic);
        }
        Pause();
    }

    private async Task TransactionsAsync(CancellationToken token)
    {
        Header("Транзакции");
        var query = Read("Поиск по ID, профилю или статусу (пусто — все):");
        var transactions = (await _app.ListTransactionsAsync(token)).Where(tx =>
            Matches(query, tx.TransactionId, tx.ProfileId, tx.Status.ToString())).ToArray();
        if (transactions.Length == 0) { Line("Транзакции не найдены."); Pause(); return; }
        var item = _console.Prompt(CreateMenu($"Транзакции: {transactions.Length}",
            new[] { Back }.Concat(transactions.Select(tx => new ForgeMenuItem(tx.TransactionId,
                $"{tx.Status} · {tx.ProfileId} · {tx.TransactionId}")))));
        if (item.Id == Back.Id) return;
        var id = item.Id;
        while (!token.IsCancellationRequested)
        {
            var manifest = await _app.InspectTransactionAsync(id, token);
            Header("Журнал транзакции");
            ShowTransaction(manifest);
            var action = Choose("Действие", new("recover", "Сверить результат с системой (recover)"),
                new("resume", "Продолжить (resume)"), new("rollback", "Откатить (rollback)"),
                new("acknowledge", "Закрыть после ручной проверки"), Back);
            if (action == "back") return;
            if (action == "recover")
            {
                if (Confirm("Сверить незавершённые действия и обновить журнал?"))
                    ShowTransaction(await _app.RecoverTransactionAsync(id, token));
            }
            else if (action == "resume")
            {
                if (!ApplyEngine.CanResume(manifest)) Line("Resume недоступен. Проверьте журнал и выполните recover.");
                else if (Confirm("Продолжить по сохранённому плану и разрешениям?"))
                    ShowExecution(await _app.ResumeUnifiedApplyAsync(_app.TransactionPath(id), token));
            }
            else if (action == "rollback")
            {
                if (manifest.Status == TransactionStatus.ManuallyAcknowledged)
                    Line("Откат вручную закрытой транзакции запрещён.");
                else if (Confirm("Запустить восстановление обратимых действий?"))
                    ShowExecution(await _app.RollbackUnifiedApplyAsync(_app.TransactionPath(id), token));
            }
            else if (Confirm("Вы вручную проверили и при необходимости восстановили систему, остановили внешние процессы?"))
            {
                if (Confirm("Закрыть журнал без мутаций? Автоматический откат этого и более ранних журналов будет запрещён."))
                    ShowTransaction(await _app.AcknowledgeTransactionAsync(id, token));
            }
            Pause();
        }
    }

    private void ShowTransaction(ApplyTransactionManifest manifest)
    {
        Pairs(("ID", manifest.TransactionId), ("Профиль", manifest.ProfileId), ("Статус", manifest.Status.ToString()),
            ("Схема", manifest.SchemaVersion.ToString()), ("Начало", manifest.StartedAt.ToString("u")),
            ("Контрольные точки", manifest.Checkpoints.Count.ToString()),
            ("Resume", ApplyEngine.CanResume(manifest) ? "Доступен" : "Недоступен"));
        var latest = manifest.Results.GroupBy(r => r.ActionId, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.Last(), StringComparer.OrdinalIgnoreCase);
        RenderTable(["Провайдер", "Действие", "Статус"], manifest.Plan.Select(action =>
            new[] { action.ProviderId, action.Id, latest.TryGetValue(action.Id, out var state) ? state.Status.ToString() : "Pending" }));
        Line("Payload, исходные значения и содержимое файлов скрыты.");
    }

    private void ShowExecution(ApplyEngineReport report)
    {
        Pairs(("Транзакция", report.TransactionId), ("Статус", report.Status.ToString()),
            ("Успешно", report.Succeeded ? "Да" : "Нет"), ("Проверено", report.Verified ? "Да" : "Нет"),
            ("Откат", report.RolledBack ? "Выполнен" : "Не подтверждён"),
            ("Перезагрузка", report.RebootRequired ? "Требуется" : "Нет"),
            ("Журнал", report.ManifestPath));
        RenderTable(["Провайдер", "Действие", "Статус"], report.Results.Select(r =>
            new[] { r.ProviderId, r.ActionId, r.Status.ToString() }));
        Line(report.Message);
    }

    private async Task DoctorAsync(CancellationToken token)
    {
        Header("Диагностика");
        var choice = Choose("Действие", new("doctor", "Проверить конфигурацию и SQLite"),
            new("providers", "Проверить системные провайдеры"), new("windows", "Инвентаризация Windows Settings"),
            new("paths", "Пути и настройки"), Back);
        if (choice == "back") return;
        if (choice == "doctor")
        {
            var report = await _app.RunDoctorAsync(token);
            RenderTable(["Проверка", "Состояние", "Описание"], report.Checks.Select(check =>
                new[] { check.Name, check.Status switch { DiagnosticStatus.Ok => "Готово",
                    DiagnosticStatus.Warning => "Внимание", _ => "Ошибка" }, check.Message }));
            Line(report.IsHealthy ? "Критических ошибок не обнаружено." : "Обнаружены проблемы.");
        }
        else if (choice == "providers")
        {
            var report = await _app.GetSystemProvidersStatusAsync(token);
            Pairs(("Environment", report.EnvironmentSupported ? "Доступен" : "Недоступен"),
                ("WinGet", report.WingetSupported ? "Доступен" : "Недоступен"),
                ("DISM", report.FeaturesSupported ? "Доступен" : "Недоступен"),
                ("Пакеты / обновления", $"{report.InstalledPackages} / {report.PackagesWithUpdates}"),
                ("Компоненты включены / отключены", $"{report.EnabledFeatures} / {report.DisabledFeatures}"));
            foreach (var diagnostic in report.Diagnostics) Line($"{diagnostic.Code}: {diagnostic.Message}");
        }
        else if (choice == "windows")
        {
            var inventory = await _app.GetWindowsSettingsInventoryAsync(token);
            Pairs(("Активная схема питания", inventory.ActivePowerScheme),
                ("Зарегистрированные шрифты", inventory.RegisteredFonts.Count.ToString()),
                ("Фрагменты Terminal", inventory.TerminalFragmentsDirectory));
            RenderTable(["Схема питания", "Активна"], inventory.PowerSchemes.Select(id =>
                new[] { id, id == inventory.ActivePowerScheme ? "Да" : "Нет" }));
            RenderTable(["Адаптер", "GUID"], inventory.NetworkAdapters.Select(adapter => new[] { adapter.Name, adapter.Id }));
            Line("Полный список зарегистрированных шрифтов: winstate windows inventory.");
        }
        else
        {
            Pairs(("Home", _app.Options.HomeDirectory), ("Профили", _app.Options.ProfilesDirectory),
                ("SQLite", _app.Options.DatabasePath), ("Журналы", _app.Options.LogsDirectory),
                ("Конфигурация", _app.Options.ConfigPath));
        }
        Pause();
    }
}
