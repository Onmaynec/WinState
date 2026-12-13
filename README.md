# WinState

![WinState](assets/winstate-logo.webp)

**v2.6.0 — Fleet Deployment** · безопасное декларативное управление конфигурацией Windows и рабочим окружением как кодом.

WinState сохраняет настройки компьютера в YAML-профиле, сравнивает желаемое состояние с фактическим, строит план изменений и применяет его после явного подтверждения. Результат каждого действия проверяется; для обратимых операций предусмотрены контрольные точки и восстановление.

> WinState не является полной резервной копией Windows. Перед применением всегда изучайте план, используйте доверенные профили и не передавайте секреты через обычные переменные, файлы и журналы.

## Что работает

- Единый YAML-профиль v2: наследование, подключаемые модули, условные секции, overlays, шаблоны, внешние ссылки на секреты и проверяемый lock-файл.
- Пользовательские и системные переменные окружения, отдельные элементы PATH.
- Управление пакетами WinGet и компонентами Windows через DISM.
- Разрешённые разделы реестра, службы, автозагрузка и задачи планировщика.
- Windows Settings: действующие схемы питания, метрика адаптера, отдельные профили Terminal, проверка регистрации шрифтов.
- Workspace Control: настройки Git, модули PowerShell, управляемые файлы и каталоги.
- Подписанная provenance официальных релизов, SBOM CycloneDX для каждой архитектуры и detached ECDSA-подписи.
- Проверяемые ZIP-комплекты исходников YAML и офлайн-кеш артефактов по SHA-256.
- Снимки состояния (Capture) и поиск расхождений (Drift) без изменения системы.
- Единый граф действий, независимые разрешения на опасные операции, проверка результата и транзакционный откат.
- Восстановление прерванных транзакций, журнал с SHA-256 и межпроцессная блокировка.
- Forge 2.0: единый центр управления профилями, Workspace, Drift, транзакциями и диагностикой; поиск и подтверждение конкретного плана.
- Локальная диагностика, SQLite, JSON/Markdown-отчёты и безопасный механизм обновления.

## Быстрый запуск на Windows

Готовые ZIP-архивы для Windows 10/11 доступны в [GitHub Releases](https://github.com/Onmaynec/WinState/releases/latest). Для запуска релизной сборки .NET SDK не требуется.

1. Скачайте архив для своей архитектуры: `win-x64` или `win-arm64`.
2. Сравните SHA-256 архива и проверьте подписанную provenance через доверенный GitHub CLI до запуска. [Инструкция](docs/SUPPLY_CHAIN_SECURITY.md).
3. Распакуйте архив в отдельный каталог. Откройте PowerShell в этом каталоге.

```powershell
.\winstate.exe --version
.\winstate.exe doctor
.\winstate.exe
```

Запускайте приложение с обычными правами. Повышение прав необходимо только для конкретных машинных операций, которые отмечены в плане.

### Запуск из исходного кода

Требуются Git и .NET 8 SDK. На Ubuntu можно собирать проект, запускать тесты и работать с поддерживаемыми кроссплатформенными сценариями; системные провайдеры Windows требуют Windows.

```powershell
git clone https://github.com/Onmaynec/WinState.git
cd WinState
dotnet restore
dotnet build -c Release
dotnet test -c Release
dotnet run --project src/WinState.Cli -- --help
```

Далее команды показаны как `winstate` — это исполняемый файл из релиза, доступный через PATH. Если он не добавлен в PATH, используйте `.\winstate.exe` или `dotnet run --project src/WinState.Cli --`.

## Fleet Deployment — v2.6.0

`fleet config-init/config-check/probe/run-config` — проверяемая локальная конфигурация агента, диагностика без мутаций, запуск bounded watch и руководство планировщика. [Руководство](docs/FLEET_DEPLOYMENT.md).

## Fleet Dashboard — v2.5.0

`fleet dashboard 18872 300` — локальная read-only веб-панель, обзор, фильтры устройств, журнал отчётов и временный ключ сессии. [Руководство](docs/FLEET_DASHBOARD.md).

## Fleet Observability — v2.4.0

`fleet overview/metrics/query` — локальная сводка, freshness heartbeat и отчётов текущей ревизии, фильтрация журналов и Prometheus textfile metrics. [Руководство](docs/FLEET_OBSERVABILITY.md).

## Agent Operations — v2.3.0

`fleet watch` — ограниченный read-only цикл, heartbeat, durable outbox, повторная доставка с тем же report ID и проверкой receipt. [Руководство](docs/AGENT_OPERATIONS.md).

## Approved Profiles — v2.2.0

`fleet approve/publish/fetch/stage` — подписанный комплект YAML и его зависимостей, привязанный к устройству и монотонной ревизии. Локальный доверенный ключ обязателен. Распаковка в отдельный staging, без автоматического apply. [Руководство](docs/APPROVED_PROFILES.md).

## Fleet Lifecycle — v2.1.0

`fleet devices/status/assign/rotate/revoke/archive` — локальные команды оператора, ревизии назначения, отзыв и ротация credentials, архив без удаления отчётов. Fleet protocol v2 требует совместного обновления сервера и агентов; данные 2.0 читаются без ручной миграции. [Руководство](docs/FLEET_LIFECYCLE.md).

## Distributed Infrastructure — v2.0.0

`fleet register/serve/report/list` — первоначальный контур централизованного read-only мониторинга: регистрация устройства, получение назначенной политики, локальная проверка и журнал агрегированных отчётов. Сервер слушает только loopback; для удалённого доступа нужен доверенный HTTPS reverse proxy. [Руководство](docs/DISTRIBUTED_INFRASTRUCTURE.md).

## Production Readiness — v1.9.0

```powershell
winstate readiness
```

Структурный JSON-аудит проверяет runtime, платформу, регистрацию провайдеров и типы/ссылки путей без создания хранилища. Контракт провайдеров v1 и защитная валидация графа не заменяют проверку системных операций. [Руководство](docs/PRODUCTION_READINESS.md) · [SDK](docs/PROVIDERS.md).

## Policies & Automation — v1.8.0

```powershell
winstate policy validate samples/policies/strict.json
winstate policy check samples/policies/strict.json samples/policies/workspace.yaml
winstate policy watch samples/policies/strict.json samples/policies/workspace.yaml 60 5
```

Проверки возвращают JSON и коды соответствия, не применяют профиль; периодический мониторинг выполняется в текущем процессе. Снимок истории требует отдельной команды и разрешения политики. [Руководство](docs/POLICIES_AUTOMATION.md) · [Изменения 1.8.0](docs/releases/v1.8.0.md).

## Supply Chain Security — v1.7.0

Официальные ZIP, SBOM и SHA256SUMS проходят криптографическую проверку GitHub OIDC/Sigstore до публикации. Релиз привязан к успешной сборке конкретного commit в `main`.

```powershell
# <commit> — полный SHA коммита официального релиза.
winstate security verify-release WinState-1.7.0-win-x64.zip <commit>
# Подпись собственных артефактов доверенным локальным ключом:
winstate security sign workstation.zip private.pem workstation.sig
winstate security verify-signature workstation.zip public.pem workstation.sig
```

Проверка релизной provenance и автоматический updater требуют доверенный актуальный GitHub CLI (`gh`) и доступ к GitHub. Authenticode — отдельная подпись Windows; без сертификата он не заявляется. [Руководство](docs/SUPPLY_CHAIN_SECURITY.md) · [Изменения 1.7.0](docs/releases/v1.7.0.md).

## Portable Environment — v1.6.0

Перенос исходников YAML, всех условных модулей и связанных Workspace source без изменения системы:

```powershell
winstate bundle pack samples/portable-environment/profile.yaml workstation.zip
winstate bundle inspect workstation.zip
winstate bundle unpack workstation.zip imported
winstate validate imported/profile.yaml --var edition=advanced
winstate profile plan imported/profile.yaml --var edition=advanced
```

Офлайн-кеш сохраняет локальные файлы по заранее известному SHA-256, проверяет их при извлечении и не запускает установщики. Комплект не является резервной копией машины; lock создаётся заново на целевой машине. SHA-256 проверяет целостность, а не доверие к отправителю.

[Руководство](docs/PORTABLE_ENVIRONMENT.md) · [Изменения 1.6.0](docs/releases/v1.6.0.md).

## Capture & Drift — v1.5.0

Снимки конфигурации, проверка SHA-256 и read-only история соответствия всех ресурсов профиля:

```powershell
winstate capture current.yaml --windows-settings
winstate snapshot verify current.yaml
winstate snapshot record samples/capture-drift/observe.yaml
winstate snapshot list
winstate snapshot compare <id1> <id2> comparison.json
```

Снимки истории не содержат значения ресурсов; `matched`, `drift`, `blocked` и `unknown` позволяют отличать несовпадение от ошибок чтения. Сравнение доступно в Forge и CLI. [Руководство](docs/CAPTURE_DRIFT.md) · [Изменения 1.5.0](docs/releases/v1.5.0.md).

## Windows Settings — v1.4.0

Новый провайдер входит в единый YAML v2 и поддерживает совместную транзакцию с другими ресурсами.

```powershell
winstate windows inventory
winstate profile plan samples/windows-settings/workstation.yaml
```

Безопасный пример создаёт отдельный профиль Windows Terminal; существующий settings.json не трогается. Настройки питания требуют администратора, изменение метрики сети — дополнительно Critical. `fonts` проверяет наличие зарегистрированных шрифтов; установка и удаление шрифтов не выполняются.

[Руководство Windows Settings](docs/WINDOWS_SETTINGS.md) · [Изменения 1.4.0](docs/releases/v1.4.0.md).

## Profile Engine 2.0 — v1.2.0

Один профиль описывает все поддерживаемые провайдеры. Профили YAML схемы 1 и отдельные JSON-манифесты Workspace v1 остаются совместимыми.

```yaml
schemaVersion: 2
metadata:
  name: Developer workstation
variables:
  edition: developer
workspace:
  directories:
    - path: .sandbox
  files:
    - path: .sandbox/welcome.txt
      content: "{{edition}} workstation"
```

Сохраните пример как `profile.yaml`. Выполните проверку, создайте lock и изучите план:

```powershell
winstate profile inspect profile.yaml
winstate profile lock profile.yaml
winstate profile verify-lock profile.yaml
winstate profile plan profile.yaml
```

Только после проверки плана:

```powershell
winstate profile apply profile.yaml --yes
```

Lock фиксирует SHA-256 выбранных YAML-файлов и ресурсов, порядок слоёв, целевую платформу и публичные входы. Он не является цифровой подписью. Ссылки на секреты проверяют наличие переменных окружения, но не подставляют их значения в ресурсы.

Полный пример: [samples/profile-engine-v2](samples/profile-engine-v2). Для примеров, изменяющих Git, сначала настройте отдельный тестовый Git config.

[Формат, синтаксис, приоритеты, lock и миграция](docs/releases/v1.2.0.md).

## Transaction Engine 2.0 — v1.1.0

Все новые операции Workspace, Environment и Unified Apply используют общий транзакционный движок.

```text
Профиль → проверка → обнаружение состояния → план → разрешения
        → контрольная точка перед действием → применение → проверка
        → журнал → восстановление / продолжение / откат
```

Журнал схемы 2 хранится по пути `<WINSTATE_HOME>/backups/transactions/<id>/transaction.json`. Для каждого обратимого действия создаётся контрольная точка, проверяется SHA-256, а намерение фиксируется до изменения ресурса. Один writer на каталог WinState препятствует конфликтующим транзакциям.

### Восстановление после сбоя

```powershell
winstate transaction list
winstate transaction inspect <id>
winstate transaction recover <id>
winstate transaction resume <id> --yes
winstate transaction rollback <id> --yes
```

`recover` сверяет фактическое состояние, а не повторяет изменение. Если результат не подтверждён, выполните откат вместо слепого повторения. Необратимые операции и частичный откат явно отражаются в журнале.

После ручной проверки, восстановления системы при необходимости и остановки внешних процессов доступно `winstate transaction acknowledge <id> --yes`. Команда закрывает журнал без изменения ресурсов, не объявляет применение успешным и не разрешает откат этой или более ранних транзакций.

[Руководство по движку транзакций](docs/releases/v1.1.0.md).

## Workspace Control — рабочее окружение

Workspace управляет глобальными настройками Git, модулями PowerShell в области `CurrentUser`, файлами UTF-8 и каталогами. Он принимает отдельный JSON-манифест или секцию Workspace в YAML v2.

```powershell
winstate workspace validate .\workspace.json
winstate workspace plan .\workspace.json --report .\reports
winstate workspace apply .\workspace.json --yes --report .\reports
winstate workspace status
```

Установка модулей и удаления требуют независимых разрешений `--allow-modules` и `--allow-delete`. Необратимые операции в общем движке требуют также `--allow-irreversible`. WinState не удаляет чужие ресурсы, непустые каталоги или модули PowerShell автоматически.

JSON и Markdown-отчёты записываются в указанный каталог или, по умолчанию, в `<WINSTATE_HOME>/reports/workspace`.

Для новых транзакций используйте `winstate transaction rollback <id> --yes`, для старых журналов сохраняется `winstate workspace rollback .\transaction.json --yes`.

[Пример манифеста](samples/workspace-control/developer-workspace.json) · [Инструкция и правила владения ресурсами](docs/WORKSPACE_CONTROL.md).

## Провайдеры Windows

| Провайдер | Управляемые ресурсы |
|---|---|
| `environment` | User/Machine environment, PATH |
| `packages.winget` | Установка, обновление и удаление пакетов |
| `windows.features` | Включение и отключение Optional Features (DISM) |
| `windows.system` | Разрешённые Registry, Services, Startup и Scheduled Tasks |
| `windows.settings` | Схемы питания, метрика сети, Terminal, проверка шрифтов |
| `workspace` | Settings Git, PowerShell modules, управляемые файлы и каталоги |

WinGet использует точный ID пакета. Новая установка может быть обратимой; обновление и удаление пакета не обещают восстановление прежней версии. DISM запускается с `/NoRestart`, а повышенные права и необратимость требуют отдельного разрешения.

[Переменные окружения](docs/ENVIRONMENT_PROVIDER.md) · [Пакеты и компоненты](docs/PACKAGES_FEATURES.md) · [Системное управление](docs/SYSTEM_CONTROL.md).

## Capture и Drift — снимки и отклонения

```powershell
winstate capture .\profiles\current.yaml "Текущий компьютер"
winstate drift .\profiles\current.yaml .\reports\drift.json
```

Capture экспортирует environment, PATH, надёжно распознанные WinGet-пакеты и включённые Optional Features. Переменные, похожие на секреты, исключаются. Drift строит план в режиме чтения и не применяет настройки.

| Код возврата Drift | Значение |
|---:|---|
| 0 | Отклонений нет |
| 10 | Найдены отклонения |
| 3 | Невалидный профиль |
| 6 | Провайдер недоступен |

[Формат снимка, отчёты и автоматизация](docs/CAPTURE_DRIFT.md).

## Forge 2.0 — терминальный центр управления

При запуске без аргументов открывается единая русскоязычная панель. Не нужно переходить через вложенные Cyber/Nexus-меню, чтобы проверить профиль или восстановить транзакцию.

| Раздел | Возможности |
|---|---|
| Обзор | Платформа, права, профили, ownership и транзакции |
| Профили и план | Поиск YAML, состав графа, lock, проверка и применение |
| Workspace | YAML/JSON, ownership, валидация, отчёты и применение |
| Снимки и отклонения | Capture и Drift, локальный JSON-отчёт |
| Транзакции | Поиск, просмотр действий, recover, resume, rollback, ручное закрытие |
| Диагностика | Doctor, провайдеры, пути и конфигурация |

```powershell
winstate
winstate ui --demo
winstate ui --legacy
```

Forge 2.0 перепроверяет входы и фактические действия перед применением. При изменении плана операция останавливается; требуется новый просмотр и подтверждение. Опасные разрешения запрашиваются отдельно, по умолчанию выбран отказ. Старый интерфейс и обновления доступны в разделе «Обновления и прежний интерфейс» или командой `winstate ui --legacy`.

Demo mode отображает меню и зарегистрированные провайдеры без discovery, apply/rollback и инициализации хранилища.

[Руководство по интерфейсу](docs/TERMINAL_UI.md) · [Что нового в 1.3.0](docs/releases/v1.3.0.md).

## Обновление и резервные копии

Перед обновлением сохраните каталог `WINSTATE_HOME`, пользовательские профили и журналы. Механизм обновления проверяет SHA-256 и marker релизного пакета, не перезаписывает checkout исходников и сохраняет пользовательские каталоги `.winstate`, `profiles` и `logs`.

Восстановление установки из updater backup:

```powershell
winstate update prepare-restore <backup-directory> --install <directory>
winstate update restore <backup-directory> --yes
```

Перед восстановлением создаётся отдельная резервная копия текущей установки. Миграции данных выполняются вперёд; неизвестная версия схемы блокирует изменение.

[Обновление и recovery](docs/AUTO_UPDATE.md) · [Совместимость и миграции](docs/MIGRATION_POLICY.md).

## Безопасность

- План перед изменением и проверка результата после каждого действия.
- Явное подтверждение apply и rollback; отдельные разрешения для машинных, критических, необратимых операций, модулей и удалений.
- Контрольная точка непосредственно перед обратимой мутацией, журнал намерений и проверка целостности.
- Реестр ограничен `HKCU\Software` и `HKLM\SOFTWARE`.
- Неизвестные пакеты и чужие Workspace-ресурсы не удаляются массово.
- Нет скрытого повышения привилегий или автоматической перезагрузки.
- Lock, checksum и backups не заменяют доверие к исходному профилю, цифровую подпись и полноценное резервное копирование.

Транзакционные журналы могут содержать конфигурацию и содержимое управляемых файлов. Не публикуйте их и не помещайте в обычные ресурсы секреты.

[Модель безопасности](docs/SECURITY.md) · [Сообщение об уязвимости](SECURITY.md).

## Тестирование и релизы

```powershell
dotnet restore
dotnet build -c Release
dotnet test -c Release
```

CI проверяет Windows и Ubuntu: восстановление NuGet-зависимостей, аудит, сборку, unit-тесты, CLI, Profile Engine, Forge demo, Workspace и rollback, диагностику и SQLite. Системные проверки Capture, Drift, Environment и проверка Windows-пакета выполняются на Windows.

Релизные ZIP-файлы:

```text
WinState-1.7.0-win-x64.zip
WinState-1.7.0-win-arm64.zip
Индивидуальные .sha256 и SHA256SUMS
```

Публикация новых версий автоматизирована; уже опубликованная версия не изменяется при повторной сборке. Подпись Authenticode зависит от настроенного сертификата; поле `authenticodeSigned` в marker отражает фактический статус, а не заявляет подпись для всех пакетов.

## Документация

- [Содержание документации](docs/README.md)
- [Архитектура](docs/ARCHITECTURE.md)
- [Дорожная карта](ROADMAP.md)
- [История изменений](CHANGELOG.md)
- [Участие в разработке](CONTRIBUTING.md)
- [Модель безопасности](docs/SECURITY.md)

## Техническая основа

C# 12, .NET 8, YamlDotNet, Spectre.Console, SQLite, Windows API, WinGet, DISM и Git. Доменная модель, провайдеры, оркестрация, хранилище, терминальный интерфейс и обновление разделены на отдельные проекты.

Ограничения текущей версии: файлы Workspace работают с UTF-8; WinGet inventory не всегда сообщает scope; PowerShell-модули автоматически не удаляются; ссылки на секреты не материализуются в ресурсах. Capture не экспортирует чувствительные значения Workspace и Windows System Control в YAML; для них доступна история соответствия объявленных ресурсов. Снимки не заменяют backup. Распределённое управление относится к дальнейшему развитию.

## Лицензия

MIT — [LICENSE](LICENSE).
