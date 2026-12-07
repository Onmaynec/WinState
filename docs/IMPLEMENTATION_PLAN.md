# План реализации WinState

[Документация](README.md) · [Главная страница](../README.md)

## Этапы 1–5 — фундамент (`0.1`–`0.5`)

- доменная модель, provider contracts и dependency graph;
- DI, конфигурация, SQLite и диагностика;
- YAML Profile Engine с includes, extends и variables;
- Environment Provider с checkpoint, verification и rollback;
- интерактивный Control Center и CI demo mode.

## Этап 6 — Apply Engine и Update Uplink (`0.6.0-alpha.1`)

- единый multi-provider execution graph;
- admin/Critical/irreversible policy gates;
- checkpoint barrier, persisted progress, resume и cross-provider rollback;
- GitHub Releases, Semantic Version, SHA-256 и безопасный updater;
- self-contained `win-x64` / `win-arm64` packages.

## Этап 7 — Packages и Windows Features (`0.7.0-alpha.1`)

- production providers `packages.winget` и `windows.features`;
- exact-ID package operations;
- DISM `/NoRestart`;
- package/feature verification и rollback;
- samples, schema, Forge UI и Windows CI.

## Этап 8 — Registry, Services, Startup и Tasks (`0.8.0-alpha.1`)

- production provider `windows.system`;
- Registry allowlist `HKCU\\Software` и `HKLM\\SOFTWARE`;
- Windows Services state/start mode;
- Startup entries и Scheduled Tasks;
- per-resource backup payloads, verification и rollback;
- SCM/Task Scheduler prerequisite CI.

## Этап 9 — Capture и Drift (`0.9.0`)

- первый стабильный релиз без prerelease-суффикса;
- безопасный экспорт текущего состояния в YAML;
- JSON-манифест снимка и SHA-256;
- environment, PATH, WinGet packages и enabled Optional Features;
- фильтрация потенциальных секретов;
- read-only drift scan через Unified Apply Plan;
- стабильные exit codes и Windows vertical slice;
- русская CLI, документация и GitHub Release notes;
- stable releases автоматически становятся `Latest`.

## Этап 10 — Workspace Control и Recovery (`1.0.0`)

- Git global configuration provider;
- PowerShell modules provider для `CurrentUser`;
- managed UTF-8 files и directories;
- JSON Workspace manifest schema version 1;
- persistent versioned ownership ledger;
- блокировка удаления неизвестных ресурсов;
- отдельные gates для module install и deletion;
- persisted plan/apply transactions;
- automatic и manual rollback;
- JSON и Markdown reports;
- updater backup restore с safety backup;
- сохранение `.winstate`, `profiles` и `logs` при recovery;
- migration compatibility policy;
- Ubuntu/Windows Workspace vertical slice;
- условный Authenticode signing stage;
- stable `1.0.0` release pipeline.

## Этап 11 — исправление стабильности (1.0.1)

- единый источник версии;
- начатые действия и частичный rollback;
- проверка ownership, Workspace verification и checkpoint до мутации;
- регрессионные тесты меню Forge;
- актуализация release pipeline.

## Этап 12 — Transaction Engine 2.0 (1.1.0)

- единый журнал схемы 2 для Workspace, Environment и Apply;
- контрольные точки с SHA-256, межпроцессная блокировка;
- recover, resume, rollback и ручное закрытие после проверки.

## Этап 13 — Profile Engine 2.0 (1.2.0)

- YAML Workspace, условные модули и overlays;
- шаблоны, ссылки на секреты без материализации, lock-файл;
- единый план и совместимость со схемой 1.

## Этап 14 — Forge 2.0 (1.3.0)

- единая панель с прямым доступом к профилям, Workspace, Drift, транзакциям и диагностике;
- поиск, просмотр графа и lock, реальные отчёты;
- повторная проверка отпечатка плана до исполнения и отдельные подтверждения рисков;
- безопасный demo и совместимый прежний интерфейс.

## Этап 15 — Windows Settings (1.4.0)

- целевой provider выбора схемы питания, метрики сети, фрагментов Terminal и требований к шрифтам;
- отдельная инвентаризация, контролируемые действия, проверенный rollback;
- обновления WinGet с фиксированной версией и fail-closed discovery;
- новые тесты, без миграции сохраняемых данных.

## Следующие направления после 1.4

Подробный порядок следующих релизов: [ROADMAP.md](../ROADMAP.md).

- расширенная работа с PowerShell repositories и offline module cache;
- managed file templates с безопасным secret injection;
- signed provenance/SBOM для release assets;
- remote fleet inventory и централизованные drift reports;
- дополнительные Windows providers без ослабления ownership/risk gates.

## Этап 16 — Capture & Drift (1.5.0)

- Расширенный экспорт Windows Settings и проверка манифеста.
- История соответствия всех объявленных ресурсов, сравнение, JSON-отчёты и Forge.
- Без изменения форматов профиля/транзакций; история не хранит значения ресурсов.

## Этап 17 — Portable Environment (1.6.0)

- ZIP-комплекты исходных YAML, всех условных зависимостей и Workspace source; проверка замкнутости графа, размеров и SHA-256.
- Импорт исходников в новый каталог без применения; повторная проверка/lock на целевой машине.
- Локальный потоковый офлайн-кеш по ожидаемому SHA-256, Forge и CLI; интеграция с автоматической установкой остаётся будущим направлением.

## Этап 18 — Supply Chain Security (1.7.0)

- GitHub OIDC/Sigstore attestations, строгая верификация происхождения перед публикацией/автоустановкой.
- CycloneDX SBOM из фактической сборки, закреплённые версии actions.
- Detached ECDSA P-256, проверка безопасного ZIP и staged payload, защита путей и публичных параметров от известных секретов.
