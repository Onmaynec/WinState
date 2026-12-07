# Архитектура WinState

[Документация](README.md) · [Главная страница](../README.md)

> Текущая версия: **v1.7.0 — Supply Chain Security**. Forge 2.0 использует расширенный граф YAML v2 и Transaction Engine 2.0 без изменения схем данных.

## Общий pipeline

```text
YAML Profile
    ↓
Profile Engine → Validation
    ↓
Provider Discovery → Provider Plans
    ↓
WinState.Apply
    ├─ merge execution graph
    ├─ dependency validation/sort
    ├─ risk/admin/irreversible policy gates
    ├─ checkpoint + журнал перед каждым обратимым действием
    ├─ apply + verify
    ├─ persisted manifest / resume
    └─ cross-provider rollback
    ↓
SQLite history + provider backup payloads
```

Зарегистрированные production providers:

```text
environment        → Windows environment variables и PATH
packages.winget    → winget.exe package lifecycle
windows.features   → dism.exe Optional Features
windows.system     → Registry, Services, Startup, Scheduled Tasks
windows.settings   → power, network metric, Terminal fragments, font requirements
workspace          → Git, PowerShell modules, управляемые файлы и каталоги
```

Update pipeline отделён от system apply:

```text
Forge/Nexus → WinState.Update → GitHub Releases
                           → ZIP + SHA-256
                           → safe staging
                           → external updater process
```

## Модули

| Модуль | Ответственность | Не должен содержать |
|---|---|---|
| `WinState.Domain` | resources, profile records, actions, risks и provider contracts | YAML, Windows API, UI, HTTP, SQLite |
| `WinState.Core` | Profile Engine, validation и plan primitives | concrete providers и UI |
| `WinState.Apply` | unified graph, policy validation, manifests, resume и rollback | YAML, Spectre.Console, provider-specific API |
| `WinState.Update` | release discovery, SemVer, SHA-256 и staging/updater | system configuration apply |
| `WinState.Infrastructure` | settings и platform paths | Terminal UI |
| `WinState.Storage` | SQLite migrations и transaction history | UI и provider implementation |
| `WinState.Providers.Environment` | variables и PATH | common orchestration |
| `WinState.Providers.Packages` | WinGet discovery/apply/verify/rollback boundary | UI и transaction engine |
| `WinState.Providers.Features` | DISM, Registry, Services, Startup, Scheduled Tasks | UI и transaction engine |
| `WinState.App` | composition root, adapters и workflows | terminal rendering |
| `WinState.Terminal` | Forge/Nexus/Cyber UI, prompts и traces | Windows API и raw SQL |
| `WinState.Cli` | entry point, flags и automation output | provider implementation |

## Dependency direction

```text
WinState.Cli
    ↓
WinState.Terminal ───────────────→ WinState.Update
    ↓
WinState.App
    ├──────────────→ WinState.Apply
    ├──────────────→ WinState.Core
    ├──────────────→ WinState.Storage
    ├──────────────→ Providers.Environment
    ├──────────────→ Providers.Packages
    └──────────────→ Providers.Features
                           ↓
                     WinState.Domain
```

`Domain` остаётся нижним слоем. `Apply` зависит только от Domain contracts. Provider projects не знают о UI, SQLite и application workflow.

## Provider adapter boundary

Common engine работает через:

```csharp
IApplyProviderExecutor
```

Каждый adapter реализует:

```text
PrepareRollbackAsync
ApplyAsync
VerifyAsync
RollbackAsync
```

В Unified Apply Engine зарегистрированы:

```text
EnvironmentApplyExecutor     → EnvironmentStateProvider
WingetApplyExecutor          → WingetPackageProvider
WindowsFeatureApplyExecutor  → WindowsFeatureProvider
WindowsSystemApplyExecutor   → WindowsSystemProvider
WorkspaceExecutor            → WorkspaceControlWorkflow
```

Системный доступ дополнительно скрыт за тестируемыми interfaces:

```text
IEnvironmentStore
IWingetClient
IWindowsFeatureClient
```

Production implementations вызывают Windows API/CLI. Unit-тесты используют in-memory/fake implementations.

## Profile composition

`ProfileEngine` использует общий снимок исходного графа. В схеме 2 слои объединяются в порядке extends → includes → выбранные modules → локальные ресурсы → выбранные overlays.

```text
environment → dictionary/path merge
packages    → overlay by source + package ID
features    → overlay by feature name
workspace   → overlay по идентификатору ресурса
```

После разрешения переменных данные преобразуются в доменную модель и проходят `ProfileValidator`. Lock фиксирует публичные входы и SHA-256 исходных файлов. Подробнее: [Profile Engine 2.0](releases/v1.2.0.md).

## WinGet boundary

```text
WingetPackageProvider
       ↓
ProcessWingetClient
       ↓
winget.exe + ProcessStartInfo.ArgumentList
```

Provider создаёт actions:

```text
Install   → reversible for packages absent before transaction
Update    → irreversible
Uninstall → irreversible
```

Upgrade/uninstall не получают фиктивный checkpoint. Общий engine видит `SupportsRollback = false` и включает irreversible policy gate.

## Optional Features boundary

```text
WindowsFeatureProvider
       ↓
DismWindowsFeatureClient
       ↓
dism.exe /Online /English /NoRestart
```

Checkpoint сохраняет исходное Enabled/Disabled state. Rollback выполняет противоположную DISM-операцию при необходимости. Exit code `3010` фиксирует reboot requirement, но не инициирует reboot.

## Unified execution graph

`ApplyEngine.BuildPlan`:

1. проверяет уникальность `ActionId`;
2. проверяет `DependsOn`;
3. обнаруживает cycles;
4. делает deterministic topological sort;
5. вычисляет provider set;
6. строит risk groups;
7. вычисляет admin/reboot/irreversible flags.

Provider-specific порядок выражается dependencies, а не скрытым поведением UI.

## Контрольные точки и журнал

```text
ValidateBeforeApply → PrepareRollback → SHA-256 + flush
→ записать Running в transaction.json → Apply → Verify
→ сохранить результат → следующее действие
```

Начиная с 1.1.0 контрольная точка создаётся непосредственно перед каждым обратимым действием. Если её не удалось создать, действие не выполняется; уже начатые обратимые операции подлежат откату. Необратимые операции требуют отдельного разрешения.

## Persisted transaction

```text
<WINSTATE_HOME>/backups/transactions/<transaction-id>/
├── transaction.json
└── providers/
    ├── environment/
    ├── packages.winget/
    └── windows.features/
```

Manifest сохраняет Running до вызова провайдера и фиксирует результаты apply, verification и rollback через атомарную замену. Если состояние действия неопределённое, resume блокируется. `transaction recover` сверяет реальное состояние; при неподтверждённом результате требуется rollback и новый plan.

## Forge frontend boundary

`ForgeShell` — основной frontend: обзор, профили, Workspace, Capture/Drift, транзакции, диагностика. Маршруты основаны на стабильных ключах, а внешние строки экранируются перед выводом Spectre.Console.

`WinStateApplication` и прикладные workflow строят планы. Для интерактивного применения `PlanReviewFingerprint` фиксирует граф входов профиля и фактические упорядоченные действия (для Workspace — путь, имя и действия с payload). Повторное планирование и проверка отпечатка выполняются до передачи действий движку; проверка фактического состояния самим движком сохраняется.

Прежний Forge/Nexus остаётся доступен через `ui --legacy`, включая обновления. Frontend не создаёт actions, backup payloads, команды DISM/WinGet или SQL.

## Windows Settings

Отдельный `WindowsSettingsProvider` выполняет целевой discovery каждого ресурса. Клиент использует только фиксированные системные команды и собственный каталог фрагментов. План и checkpoint содержат хеш назначения; текущая конфигурация проверяется до и после мутаций, а rollback не перезаписывает внешние изменения. На Linux выполняются валидация и fake-client тесты, но не системные операции.

[Контракт Windows Settings](WINDOWS_SETTINGS.md).

## Storage

SQLite хранит:

```text
Transactions
TransactionActions
ActionBackups
```

File manifest остаётся источником resume, а SQLite — долговременной history.

## Архитектурные инварианты

1. **Plan before mutation.**
2. **Контрольная точка и журнал до каждого обратимого действия.**
3. **Verification before success.**
4. **Irreversible operations are declared honestly.**
5. **Policy gates live outside providers.**
6. **Provider identity exists on every action.**
7. **Deterministic dependency order.**
8. **Persist intent before mutation and progress after verification.**
9. **Reverse graph rollback.**
10. **No silent elevation or reboot.**
11. **UI is never the source of truth.**
12. **Unknown packages are not removed without ownership data.**
13. **Source checkout is never self-overwritten.**
14. **Update payload must pass SHA-256 and marker checks.**

## Workspace Control и Capture

Workspace Control имеет workflow в WinState.App: JSON v1 или YAML v2 → plan → ownership gates → общий ApplyEngine → verification → report → rollback.
Он управляет Git, PowerShell modules и UTF-8 файлами/каталогами. Транзакции записываются до мутации; ownership сохраняется после проверки результата.
Capture экспортирует поддерживаемые ресурсы, Drift строит план в режиме чтения.

Общий журнал реализован в [Transaction Engine 2.0](releases/v1.1.0.md), а единый YAML-профиль — в [Profile Engine 2.0](releases/v1.2.0.md).

### Transaction Engine 2.0

Workspace и Environment делегируют мутации ApplyEngine. Journal schema 2 фиксирует контрольную точку и Running до apply, RollingBack и RollbackRunning до восстановления; lock handle сериализует writer в пределах одного home. SQLite остаётся индексом истории, а не источником истины для recovery.

## Переносимое окружение (1.6.0)

`ProfileEngine.InspectPortableYaml` проверяет структуру YAML и перечисляет буквальные зависимости всех ветвей, не раскрывая переменные. `PortableBundle` в WinState.App собирает замкнутый граф исходных байтов, проверяет имена, размеры и SHA-256, импортирует в новый каталог. `OfflineCache` — потоковое контент-адресуемое хранилище локальных артефактов; никакой связи с выполнением провайдеров или владением ресурсами. CLI и Forge вызывают те же сценарии. [Границы и команды](PORTABLE_ENVIRONMENT.md).


## Supply Chain Security (1.7.0)

`WinState.Domain.Security` содержит общие проверки путей и публичных параметров. `ReleaseProvenance` использует доверенный GitHub CLI с фиксированными repository/workflow/ref/commit и GitHub-hosted runner; `ReleasePackage` проверяет marker и ZIP, сохраняет хеши staging для повторной проверки перед установкой. `ArtifactSignature` предоставляет локальную detached ECDSA P-256 подпись. [Границы](SUPPLY_CHAIN_SECURITY.md).
