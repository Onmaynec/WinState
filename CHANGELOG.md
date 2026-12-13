# Changelog

Все заметные изменения WinState документируются в этом файле.

## [2.6.0] — 2026-12-13

- Versioned strict agent deployment JSON, bounded file size and canonical HTTPS/loopback origin.
- Config init/check, authenticated read-only policy probe, configured foreground watch.
- No credentials in configuration; explicit runtime environment injection.
- Windows Task Scheduler runbook, regression tests and loopback CLI coverage.

## [2.5.0] — 2026-12-13

- Local read-only browser dashboard: fleet statistics, search, contact/assessment filters, active and archived report history.
- Dedicated loopback listener, per-process random capability, fixed-time bearer checks, strict Host/Origin checks and CSP.
- Embedded HTML/CSS/JS without external dependencies or remote administrative actions.
- Security unit tests and authenticated HTTP smoke coverage.

## [2.4.0] — 2026-12-13

- Local fleet overview with independent heartbeat freshness and current-revision active assessment.
- Filtered bounded journal queries by status, time window and archive scope.
- Prometheus text exposition with aggregate gauges, no device labels or credential data.
- Regression tests for stale/future evidence, revocation, archiving, empty fleet and CLI smoke.

## [2.3.0] — 2026-12-13

- Agent watch with bounded intervals/cycles, authenticated heartbeat and current revision freshness.
- Single durable pending report per device/origin; receipt validation, retry after transport failure, retained stale observations.
- Idempotent exact duplicate receipt lookup, including archived reports; conflicting duplicate payload rejected.
- Local queue status, migration-compatible protocol v2 extension, regression tests and loopback smoke.

## [2.2.0] — 2026-12-13

- Signed approved source bundles: ECDSA P-256, device binding, monotonic revisions, explicit trusted public key.
- Fleet approve/publish/fetch/stage; authenticated delivery over existing HTTPS deployment, bounded packages.
- Atomic staging and source graph validation; replay/rollback rejection against retained local ledger. No unattended apply.
- Regression tests for wrong key, tampering, device mismatch and old revisions; operational guide.

## [2.1.0] — 2026-12-13

- Локальное управление Fleet: devices/status, rotate/revoke, assign, archive/list --archived.
- Protocol v2: номер ревизии назначения; устаревшие отчёты блокируются даже при одинаковом SHA-256 политики.
- Блокировка операций устройства, атомарная замена регистрации, чтение данных 2.0, архив с сохранением запрета replay.
- Тесты миграции, жизненного цикла и регрессии авторизации, инструкция по развёртыванию.

## [2.0.0] — 2026-12-13

- Fleet protocol v1: локальная регистрация, per-device credential, выдача политики с SHA-256, агрегированный отчёт и durable журнал.
- CLI fleet register/serve/report/list; loopback listener, HTTPS для удалённого клиента, запрет redirect, лимиты запросов и повторной записи.
- Read-only агент: использует локальный доверенный профиль, не принимает удалённые команды или apply.
- Тесты авторизации, целостности и журнала; документация границ доверия и CI smoke.

## [1.9.0] — 2026-12-13

- Provider Contract v1: структурные проверки discovery, identity, capability, ownership и plan; без динамической загрузки.
- Apply Engine отклоняет несовпадающего владельца ресурса и неизвестные enum до построения графа и мутаций.
- `readiness`: немутационный JSON-аудит runtime, регистрации и путей; не заявляет работоспособность провайдеров или доступность записи.
- Регрессии на 10000 действий, циклы, ошибки контракта и отсутствие мутаций аудита.
- Расширение CI на Ubuntu, Windows Server 2022 и 2025; отдельная документация эксплуатационных ограничений.

## [1.8.0] — 2026-12-13

- Строгие JSON-политики v1: минимальное число наблюдаемых ресурсов, порог drift, allowlist observe/snapshot.
- CLI policy validate/check/record/watch: JSON-результат, fail-closed для неполных наблюдений, ограниченный периодический мониторинг и явное разрешение записи истории.
- Проверки не вызывают apply; неизвестные поля и действия, повторные ключи и неподдерживаемые схемы отклоняются.
- Примеры, схема JSON, тесты и руководство для внешнего планировщика.

## [1.7.0] — 2026-12-07

- Подписанная GitHub OIDC/Sigstore provenance официальных ZIP, SBOM и SHA256SUMS; строгая проверка repository/workflow/ref/commit и hosted runner перед публикацией.
- CycloneDX 1.5 SBOM для x64 и ARM64 по разрешённому runtime dependency graph и SHA-256 всех файлов payload, кроме SBOM.
- `security sign/verify-signature/verify-release`: detached ECDSA P-256 и проверка GitHub attestations.
- Updater: только точные имена, размеры и официальные URL, подписанная provenance, marker v2, лимиты ZIP, запрет ссылок, конфликтов и пользовательских путей; повторная проверка staged payload.
- Профили, lock, Workspace и recovery: запрет reparse points, защитные проверки публичных параметров и распознаваемых секретов.
- Закреплены SHA внешних GitHub Actions; релиз только после успешного build на текущем main.

## [1.6.0] — 2026-12-06

- `bundle pack/inspect/verify/unpack`: переносимый ZIP с манифестом SHA-256, YAML v1/v2, зависимостями всех условных модулей и Workspace source.
- Проверка полноты графа, единственности имён, лимитов, путей и отсутствия ссылок; импорт в новый каталог без применения.
- `cache add/list/verify/get`: офлайн-кеш локальных файлов с обязательным ожидаемым SHA-256, потоковой проверкой и дедупликацией.
- Forge: управление комплектами и кешем, подтверждение копирования, безопасный вывод инвентаря.
- Пример переноса, регрессии повреждений и непереносимых путей, сквозной CLI CI Windows/Linux.
- Lock, значения среды исполнения, транзакции и ownership автоматически не переносятся; устанавливать пакеты через кеш эта версия не пытается.

## [1.5.0] — 2026-12-06

- Расширенный YAML Capture Windows Settings; проверка SHA-256 манифестов 1/2.
- `snapshot record/list/inspect/compare`: история соответствия всех объявленных ресурсов, проверка целостности и сравнение статусов с JSON-отчётом.
- Drift: совпадения, отклонения, блокировки и неизвестное состояние; ошибки discovery не маскируют отсутствие данных.
- Forge: история, сравнение, проверка снимков и расширенный экспорт.
- Запись без перезаписи, уникальные временные файлы, фильтрация непредставимых значений и неоднозначных пакетов.
- Регрессии истории, защиты данных, заблокированных ресурсов и совместимости старых манифестов.
- System Control: подтверждённое отсутствие служб/задач отличается от ошибки чтения; неизвестные состояния не маскируются.

## [1.4.0] — 2026-12-06

- Провайдер Windows Settings: схемы питания, метрики IPv4/IPv6 ActiveStore, отдельные фрагменты Windows Terminal, проверка зарегистрированных шрифтов.
- Инвентаризация через `windows inventory` и Forge; YAML v2, overlays, переменные и JSON Schema.
- Проверяемые контрольные точки с привязкой к машине/пользователю и отказ от отката при сторонних изменениях.
- WinGet: фиксация конкретной версии обновления, блокировка запрещённой замены версии, проверка фактического удаления при rollback.
- Discovery failure блокирует планирование, а не трактуется как отсутствие ресурсов.
- Регрессии и Windows CI с изолированным Terminal-фрагментом; системные изменения питания и сети тестируются через fake client.

## [1.3.0] — 2026-12-06

- Forge 2.0: единый русскоязычный терминальный центр, прямой доступ к профилям, Workspace, Capture/Drift, транзакциям и диагностике.
- Поиск YAML по имени и пути, транзакций по ID, профилю и статусу; просмотр состава графа, lock и наличия secret refs.
- Интерактивное применение привязано к SHA-256 входов и плана; изменившийся после просмотра план отклоняется до выполнения действий.
- Отдельные подтверждения прав администратора, опасных действий, удаления Workspace и установки модулей; по умолчанию отказ, автоматическая перезагрузка выключена.
- Demo не выполняет discovery и не инициализирует хранилище; прежний интерфейс и управление обновлениями доступны через `ui --legacy`.
- Схемы данных и CLI сохранены. Добавлены тесты навигации, экранирования, отсутствия изменений в demo и отклонения устаревшего плана.

## [1.2.0] — 2026-11-29

- Схема 2: единый граф YAML для Environment, WinGet, Features, System Control и Workspace.
- Условные модули и overlays по OS, архитектуре и публичным переменным; рекурсивные шаблоны и обнаружение циклов.
- YAML Workspace: inline content, source и UTF-8 шаблоны; snapshot входных файлов до планирования.
- Команды `profile inspect/lock/verify-lock/secrets/plan/apply`, автоматическая проверка соседнего lock-файла.
- Ссылки на секреты через env: только проверка наличия, без материализации значений в ресурсы или журнал.
- Старые YAML v1 и JSON Workspace сохраняются; отдельные policy gates для удаления и установки модулей.

## [1.1.0] — 2026-11-29

- Движок транзакций 2.0: общая схема 2 для Workspace, Environment и Unified Apply.
- Durable write-ahead manifest, SHA-256 checkpoints, межпроцессная блокировка на home и обратный порядок восстановления.
- CLI `transaction list/inspect/recover/resume/rollback`; подтверждённые действия не запускаются повторно.
- Проверка актуальности плана, целостности резервных копий и ownership; отмена и тайм-аут внешних процессов.
- Тесты прерывания на границе мутации и отката, блокировки, повреждения checkpoint и внешнего изменения файла.
- Совместимость со схемой 1; неопределённые legacy операции требуют ручной проверки.

## [1.0.1] — 2026-11-29

### Исправлено

- откат Unified Apply учитывает начатые действия, в том числе не прошедшие verification;
- отмена Workspace apply выполняет восстановление с независимым токеном; неполный откат не выдаётся за успешный;
- исходное состояние и путь к backup Workspace сохраняются до изменения ресурса;
- проверки результата Workspace, источника файла и контрольной суммы backup;
- проверка схемы и структуры ownership ledger; повторный откат не затрагивает уже восстановленные действия;
- экранирование специальных символов меню и путей Forge/Nexus/Cyber, поддержка коротких списков;
- версия CLI и сборок определяется в Directory.Build.props.

### Проверки и инфраструктура

- регрессионные тесты отмены, verification, повторного/частичного отката, ownership и интерактивных меню;
- проверка тега, версии сборок, release marker, SHA-256 и запуска x64 пакета;
- аудит зависимостей NuGet в CI с блокировкой High/Critical;
- обновление SQLitePCLRaw.bundle_e_sqlite3 до 3.0.5 и System.Text.Json до 8.0.6 для устранения выявленных уязвимых транзитивных зависимостей;
- документация архитектуры и дорожная карта.

## [1.0.0] — 2026-08-02

### Добавлено

- Workspace Control для управления пользовательским рабочим окружением как кодом;
- JSON manifest schema version 1;
- global Git configuration provider;
- PowerShell modules provider со scope `CurrentUser`;
- managed UTF-8 files из встроенного `content` или локального `source`;
- managed directories;
- versioned persistent ownership ledger;
- deterministic Workspace plan с risks, destructive/irreversible flags и explanations;
- независимые policy gates `--allow-modules` и `--allow-delete`;
- persisted transaction manifest после каждого действия;
- automatic rollback обратимых действий при ошибке;
- manual Workspace rollback;
- JSON и Markdown reports для plan/apply;
- updater backup restore с safety backup текущей установки;
- команда `update prepare-restore` для безопасной проверки recovery;
- сохранение `.winstate`, `profiles` и `logs` при restore;
- migration compatibility policy;
- настоящий Ubuntu/Windows Workspace vertical slice;
- unit-тесты apply/rollback, ownership guard и updater restore;
- условный Authenticode signing stage в stable release pipeline;
- поле `authenticodeSigned` в release marker;
- русские руководства `WORKSPACE_CONTROL.md` и `MIGRATION_POLICY.md`;
- русские release notes `docs/releases/v1.0.0.md`.

### Изменено

- версия приложения и CLI обновлена до `1.0.0`;
- CLI help и architecture map обновлены под Workspace Control и Recovery;
- README переработан для первого major stable release;
- package smoke test использует версию `1.0.0`;
- release workflow проверяет marker обоих runtimes;
- stable tag без prerelease-суффикса назначается `Latest`;
- implementation roadmap после 1.0 перенесён в отдельные направления развития.

### Безопасность

- удаляются только ресурсы из ownership ledger WinState;
- чужие Git settings, files и directories блокируются на стадии plan;
- непустые directories автоматически не удаляются;
- PowerShell modules автоматически не удаляются;
- существующие files копируются в backup до replacement/deletion;
- Git config rollback восстанавливает исходное значение;
- ownership записывается только после успешного действия;
- state files и reports записываются атомарно;
- неизвестная более новая persisted schema блокирует mutation;
- updater restore создаёт safety backup до замены установки;
- Authenticode status не имитируется и честно фиксируется в marker;
- SHA-256 остаётся обязательным для каждого release archive.

### Ограничения

- Workspace files поддерживают UTF-8;
- PowerShell module installation зависит от настроенного repository;
- module uninstall не выполняется;
- Authenticode применяется только при наличии защищённого официального сертификата в release secrets;
- ownership не присваивается существующим ресурсам автоматически.

## [0.9.0] — 2026-08-02

### Добавлено

- стабильная команда `capture` для экспорта текущего состояния Windows в YAML;
- JSON-манифест снимка с SHA-256, временем создания, версией приложения и количеством ресурсов;
- экспорт User/Machine environment variables и PATH;
- экспорт установленных пакетов WinGet с точными версиями;
- экспорт включённых Windows Optional Features;
- команда `drift` для read-only сравнения системы с профилем;
- JSON-отчёт drift с actions, risks, admin requirements, rollback capability и diagnostics;
- стабильные exit codes `0`, `3`, `6` и `10` для CI/автоматизации;
- unit-тест безопасного снимка через fake WinGet/DISM clients;
- Windows CI vertical slice `capture → validate → drift`;
- русское руководство `docs/CAPTURE_DRIFT.md`;
- русские release notes `docs/releases/v0.9.0.md`.

### Изменено

- версия приложения и CLI обновлена до `0.9.0` без prerelease-суффикса;
- README и CLI help переработаны на русском языке;
- release workflow использует русское описание из репозитория;
- обычные теги без `-` публикуются как стабильные и помечаются `Latest`;
- release pipeline создаёт общий файл `SHA256SUMS`;
- package smoke test использует версию `0.9.0`.

### Безопасность

- Capture пропускает переменные с признаками паролей, токенов, ключей, credentials и строк подключения;
- снимки и отчёты записываются атомарно через временный файл;
- Drift выполняет только discovery и plan, не применяя изменения;
- captured package scope требует ручной проверки перед apply;
- массовое удаление неизвестных ресурсов по-прежнему запрещено.

### Ограничения

- WinGet inventory не всегда сообщает scope установки;
- Capture экспортирует только включённые Optional Features;
- Registry, Services, Startup и Scheduled Tasks не сканируются глобально и остаются exact-resource providers;
- Authenticode signing и stable `1.0` pipeline остаются следующим этапом.

## [0.8.0-alpha.1] — 2026-08-01

### Добавлено

- production provider `windows.system`;
- allowlisted Registry values в `HKCU\Software` и `HKLM\SOFTWARE`;
- Registry types `string`, `expandString`, `dword`, `qword`, `multiString` и `binary`;
- управление состоянием и start mode существующих Windows Services;
- Startup entries через стандартный Registry Run key;
- Scheduled Tasks со schedules `logon`, `startup` и `daily`;
- XML backup/restore существующих Scheduled Tasks;
- отдельный совместимый system-control YAML loader с includes, extends и variables;
- targeted discovery и deterministic action identities;
- per-resource checkpoint payloads для Registry, Services, Startup и Tasks;
- post-operation verification и rollback через Unified Apply Engine;
- dependency links через общий action graph;
- cross-platform client factory с безопасным unsupported adapter;
- unit-тесты через `IWindowsSystemClient`;
- безопасный sample `samples/system-control/safe-workstation.yaml`;
- руководство `docs/SYSTEM_CONTROL.md`;
- SCM и Task Scheduler prerequisite scan в Windows CI.

### Изменено

- версия приложения и CLI обновлена до `0.8.0-alpha.1`;
- Unified Apply Engine регистрирует четвёртый production adapter `windows.system`;
- Profile validation проверяет system-control секции;
- Forge demo публикует сигнатуру нового provider;
- README и roadmap обновлены под Windows System Control Plane;
- release package smoke test использует версию `0.8.0-alpha.1`.

### Безопасность

- Registry paths вне Software allowlist блокируются до построения плана;
- HKLM, Services, machine Startup и elevated/startup Tasks требуют administrator policy;
- удаление Registry/Startup/Task и остановка/отключение Service имеют повышенный risk;
- системные утилиты запускаются через `ProcessStartInfo.ArgumentList`;
- checkpoints создаются до первой мутации;
- success фиксируется только после повторного чтения состояния;
- скрытое elevation и автоматическая перезагрузка отсутствуют;
- CI использует fake client и не изменяет реальные системные ресурсы.

### Ограничения

- WinState не создаёт и не удаляет service definitions;
- Registry намеренно ограничен Software allowlist;
- dependency references для System Control пока задаются точными action IDs;
- persistent ownership store перенесён в этап Capture/Drift;
- Authenticode signing запланирован для stable pipeline.

## [0.7.0-alpha.1] — 2026-08-01

### Добавлено

- новый production provider `packages.winget`;
- discovery установленных WinGet packages и доступных updates;
- exact-ID install, upgrade и uninstall без shell-конкатенации аргументов;
- package verification повторным чтением WinGet inventory;
- checkpoint и rollback новых установок через удаление package, установленного транзакцией;
- честные irreversible boundaries для package upgrade и uninstall;
- новый production provider `windows.features`;
- DISM inventory Optional Features через `/Online /Get-Features /English`;
- enable/disable через `/NoRestart`;
- feature checkpoint, verification и rollback исходного состояния;
- обработка DISM exit code `3010` как reboot-pending;
- YAML-секции `packages` и `features`;
- inheritance, variables, overlay и дедупликация новых секций;
- JSON Schema для package и feature resources;
- три production adapters в одном Unified Apply Engine;
- `CyberForgeShell` и Package & Feature Forge;
- provider telemetry, inventory counters, risk plan и execution trace;
- unit-тесты через `IWingetClient` и `IWindowsFeatureClient`;
- sample developer workstation;
- Windows CI prerequisite scan для winget и DISM;
- русское руководство `docs/PACKAGES_FEATURES.md`;
- SVG-превью Package & Feature Forge.

### Изменено

- версия приложения и CLI обновлена до `0.7.0-alpha.1`;
- запуск без аргументов открывает Forge Control Fabric;
- Nexus Control Fabric сохранён как отдельный канал;
- Unified Apply Workflow собирает Environment, WinGet и Optional Features actions;
- README, архитектура, безопасность и roadmap обновлены под три production providers;
- release package smoke test использует версию `0.7.0-alpha.1`.

### Безопасность

- WinGet запускается через `ProcessStartInfo.ArgumentList`;
- package IDs передаются с `--exact` и disabled interactivity;
- upgrade/uninstall не получают ложный rollback capability;
- irreversible package actions требуют отдельного policy gate;
- Optional Features всегда требуют administrator policy;
- DISM всегда получает `/NoRestart`;
- все обратимые checkpoints создаются до первого apply;
- success фиксируется только после provider verification;
- массовое удаление unmanaged packages не выполняется;
- Windows CI не устанавливает packages и не включает features.

### Ограничения

- WinGet inventory parser зависит от табличного формата современного App Installer;
- downgrade после package upgrade не гарантируется;
- package ownership и `removeUnmanagedPackages` будут расширены позже;
- reboot-resume после входа в Windows пока не создаёт startup task.

## [0.6.0-alpha.1] — 2026-08-01

### Добавлено

- новый проект `WinState.Apply` с общим multi-provider transaction engine;
- единый dependency-aware execution graph;
- deterministic topological sort, missing-dependency и cycle validation;
- risk groups для Low/Medium/High/Critical actions;
- отдельные policy gates для admin, Critical и irreversible actions;
- checkpoint barrier: backup всех providers до первой мутации;
- atomic persisted `transaction.json`;
- progress persistence после каждого verified action;
- resume незавершённых транзакций;
- `SucceededRebootPending` без скрытой перезагрузки;
- automatic и manual cross-provider rollback;
- `EnvironmentApplyExecutor` как первый production adapter;
- новый проект `WinState.Update`;
- GitHub Releases discovery и stable/prerelease channels;
- Semantic Version comparison;
- автоматическая проверка обновлений при запуске;
- режимы `off`, `check`, `prompt`, `install`;
- загрузка release ZIP и `.sha256`;
- SHA-256 verification;
- защита ZIP extraction от path traversal;
- обязательный `winstate.release.json` marker;
- отдельный updater process после завершения WinState;
- self-contained release packages `win-x64` и `win-arm64`;
- Nexus Control Fabric, Transaction Matrix и Update Uplink;
- unit-тесты execution graph, cross-provider rollback, reboot pending и updater semver;
- package smoke test на Windows CI;
- русские руководства Apply Engine и автообновления;
- SVG-превью Nexus Control Fabric.

### Изменено

- версия App и CLI обновлена до `0.6.0-alpha.1`;
- запуск без аргументов открывает `CyberNexusShell`;
- прежний Cyber Control Center доступен как первый Nexus channel;
- release pipeline сначала выполняет тесты, затем публикует два Windows runtime package;
- package script создаёт self-contained ZIP, marker и SHA-256;
- roadmap сдвинут на Packages и Windows Features в `0.7`.

### Безопасность

- все reversible checkpoints создаются до первого apply;
- success фиксируется только после provider verification;
- manifest обновляется после каждого verified action;
- source checkout никогда не перезаписывается updater-ом;
- self-install требует `winstate.exe` и release marker;
- скачанный ZIP сверяется с опубликованным SHA-256;
- unsafe ZIP paths блокируются;
- updater не заменяет пользовательские `.winstate`, `profiles` и `logs`;
- automatic rollback остаётся включённым по умолчанию.

### Ограничения

- общий engine поддерживает несколько providers, но production adapter пока один — Environment;
- automatic resume после входа в Windows ещё не создаёт startup task;
- Authenticode signing запланирован для позднего release-этапа;
- updater работает только в Windows release package.

## [0.5.0-alpha.1] — 2026-08-01

### Добавлено

- `CyberTerminalShell` и NexRoute-inspired visual language;
- номерные operation channels, boot/shutdown trace;
- animated pipeline `handshake → operation → seal result`;
- live event feed и transaction action stream;
- Profile Vault, Environment Ops, Checkpoint Vault, Deep Scan, Data Core, Node Config и System Map;
- автоматическая индексация repository sample-профилей;
- cyber demo mode для CI.

### Безопасность

- UI остаётся presentation-only;
- apply/rollback проходят через application workflow;
- Machine scope требует отдельного elevated-подтверждения;
- demo mode не выполняет системные изменения.

## [0.4.0-alpha.1] — 2026-08-01

- первый реальный Environment Provider;
- User/Machine variables и PATH;
- discovery, diff и risk-aware plan;
- checkpoint, apply, verification и rollback;
- SQLite transaction history;
- Environment CLI/UI и настоящий Windows CI vertical slice.

## [0.3.0-alpha.1] — 2026-08-01

- интерактивный Control Center;
- стрелочный управление, панели, логотип и анимации;
- полный YAML Profile Engine;
- includes, extends, variables и normalization;
- Profile Center и UI smoke tests.

## [0.2.0-alpha.1] — 2026-08-01

- application skeleton с DI и logging;
- конфигурация, portable paths, SQLite и миграции;
- команды `doctor`, `config` и `storage`;
- Linux/Windows CI.

## [0.1.0-alpha.1] — 2026-08-01

- архитектурное ядро и доменные контракты;
- bootstrap YAML reader и dependency graph;
- тесты, документация и release scripts.
