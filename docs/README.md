# Документация WinState

![WinState](../assets/winstate-logo.webp)

**v2.6.0 — Fleet Deployment** · справочник пользователя и разработчика.

[Главная страница проекта](../README.md) · [Релизы](https://github.com/Onmaynec/WinState/releases) · [Дорожная карта](../ROADMAP.md)

Начните с диагностики и проверки YAML-профиля. Изучите план до применения, а для восстановления используйте журнал транзакций.

## Начало работы

| Руководство | Содержание |
|---|---|
| [Быстрый запуск](../README.md#быстрый-запуск-на-windows) | Готовые пакеты, сборка из кода, диагностика |
| [Формат профиля](PROFILE_FORMAT.md) | YAML, metadata, настройки, переменные и ресурсы |
| [Profile Engine](PROFILE_ENGINE.md) | Наследование, разрешение переменных и нормализация |
| [Profile Engine 2.0](releases/v1.2.0.md) | Модули, overlays, Workspace, lock и secret refs |
| [Forge 2.0](TERMINAL_UI.md) | Единая панель, поиск и подтверждение плана |
| [Конфигурация](CONFIGURATION.md) | Пути, режим работы и параметры WinState |

## Управление ресурсами

| Руководство | Содержание |
|---|---|
| [Environment Provider](ENVIRONMENT_PROVIDER.md) | Переменные User/Machine и PATH |
| [Пакеты и компоненты Windows](PACKAGES_FEATURES.md) | WinGet, DISM, ограничения отката |
| [Windows Settings](WINDOWS_SETTINGS.md) | Питание, метрика адаптера, Terminal и шрифты |
| [Windows System Control](SYSTEM_CONTROL.md) | Реестр, службы, автозагрузка и задачи |
| [Workspace Control](WORKSPACE_CONTROL.md) | Git, модули PowerShell, файлы, каталоги и ownership |
| [Переносимое окружение](PORTABLE_ENVIRONMENT.md) | Проверяемые комплекты и офлайн-кеш |
| [Capture и Drift](CAPTURE_DRIFT.md) | Снимки, проверка отклонений и отчётность |
| [Policies & Automation](POLICIES_AUTOMATION.md) | Политики, мониторинг и коды соответствия |

## Применение, восстановление и безопасность

- [Unified Apply Engine](APPLY_ENGINE.md) — граф, политики риска, проверка и откат.
- [Transaction Engine 2.0](releases/v1.1.0.md) — журнал, блокировки, recover, resume и rollback.
- [SQLite-хранилище](STORAGE.md) — миграции и история операций.
- [Автоматическое обновление](AUTO_UPDATE.md) — проверка пакетов и восстановление установки.
- [Совместимость и миграции](MIGRATION_POLICY.md) — версии сохраняемых данных.
- [Supply Chain Security](SUPPLY_CHAIN_SECURITY.md) — подписанная provenance, SBOM, подписи и безопасный updater.
- [Модель безопасности](SECURITY.md) — границы гарантий, секреты и разрешения.

## Интерфейс и разработка

- [Terminal UI](TERMINAL_UI.md) — управление, demo mode и границы интерфейса.
- [Cyber Nexus и Control Center](CYBER_CONTROL_CENTER.md) — прежний интерфейс и обновления.
- [Архитектура](ARCHITECTURE.md) — модули, зависимости и инварианты.
- [Fleet Deployment](FLEET_DEPLOYMENT.md) — конфигурация, probe, запуск и планировщик.
- [Fleet Dashboard](FLEET_DASHBOARD.md) — локальная панель оператора.
- [Fleet Observability](FLEET_OBSERVABILITY.md) — сводки, запросы и метрики.
- [Agent Operations](AGENT_OPERATIONS.md) — heartbeat, наблюдение и надёжная доставка.
- [Approved Profiles](APPROVED_PROFILES.md) — подписанные комплекты и безопасная доставка.
- [Fleet Lifecycle](FLEET_LIFECYCLE.md) — ревизии, credentials, архив и эксплуатация.
- [Distributed Infrastructure](DISTRIBUTED_INFRASTRUCTURE.md) — регистрация, мониторинг и журнал устройств.
- [Эксплуатационная готовность](PRODUCTION_READINESS.md) — аудит, коды возврата и матрица приёмки.
- [Контракты провайдеров](PROVIDERS.md) — реализация новых ресурсов.
- [План реализации](IMPLEMENTATION_PLAN.md) — история этапов и дальнейшее развитие.
- [Участие в разработке](../CONTRIBUTING.md) — требования к изменениям и тестам.

## История релизов

| Версия | Руководство |
|---|---|
| 2.6.0 | [Fleet Deployment](releases/v2.6.0.md) |
| 2.5.0 | [Fleet Dashboard](releases/v2.5.0.md) |
| 2.4.0 | [Fleet Observability](releases/v2.4.0.md) |
| 2.3.0 | [Agent Operations](releases/v2.3.0.md) |
| 2.2.0 | [Approved Profiles](releases/v2.2.0.md) |
| 2.1.0 | [Fleet Lifecycle](releases/v2.1.0.md) |
| 2.0.0 | [Distributed Infrastructure](releases/v2.0.0.md) |
| 1.9.0 | [Production Readiness](releases/v1.9.0.md) |
| 1.8.0 | [Policies & Automation](releases/v1.8.0.md) |
| 1.7.0 | [Supply Chain Security](releases/v1.7.0.md) |
| 1.6.0 | [Portable Environment](releases/v1.6.0.md) |
| 1.5.0 | [Capture & Drift](releases/v1.5.0.md) |
| 1.4.0 | [Windows Settings](releases/v1.4.0.md) |
| 1.3.0 | [Forge 2.0](releases/v1.3.0.md) |
| 1.2.0 | [Profile Engine 2.0](releases/v1.2.0.md) |
| 1.1.0 | [Transaction Engine 2.0](releases/v1.1.0.md) |
| 1.0.1 | [Стабильность и восстановление](releases/v1.0.1.md) |
| 1.0.0 | [Workspace Control и Recovery](releases/v1.0.0.md) |
| 0.9.0 | [Переносимое окружение](PORTABLE_ENVIRONMENT.md) | Проверяемые комплекты и офлайн-кеш |
| [Capture и Drift](releases/v0.9.0.md) |

Полный список изменений находится в [CHANGELOG.md](../CHANGELOG.md).
