# Политика совместимости и миграций WinState 1.0

[Документация](README.md) · [Главная страница](../README.md)

> Переход на schemaVersion 2 добровольный. YAML v1 и Workspace JSON v1 остаются поддерживаемыми. См. [особенности Profile Engine 2.0](releases/v1.2.0.md).

## Цель

WinState хранит состояние, необходимое для безопасного resume, rollback, ownership и обновления. Версия 1.0 фиксирует правила изменения этих форматов, чтобы новая версия не интерпретировала старые данные опасным образом.

## Версионируемые данные

Политика распространяется на:

- SQLite migrations;
- Environment checkpoint manifests;
- Unified Apply transaction manifests;
- Workspace transaction manifests;
- Workspace ownership ledger;
- Capture snapshot manifests;
- updater check ledger;
- `winstate.release.json`.

## Основные правила

1. Каждый persisted формат содержит `schemaVersion`.
2. Отсутствующая или повреждённая обязательная версия блокирует mutation.
3. Более новая неизвестная schema никогда не понижается автоматически.
4. Миграции выполняются только вперёд и до первого изменения системы.
5. Миграция должна быть идемпотентной.
6. Исходный файл сохраняется до необратимого преобразования.
7. После миграции данные повторно валидируются.
8. Failure миграции не должен оставлять частично записанный manifest.

## Workspace ownership ledger

Текущий формат:

```text
schemaVersion: 1
```

Ledger хранит точные нормализованные resource identifiers. При чтении WinState:

- отклоняет неизвестную, отсутствующую или несовместимую schemaVersion;
- отклоняет пустые и некорректные идентификаторы (с 1.0.1);
- дедуплицирует идентификаторы без учёта регистра;
- сортирует записи детерминированно;
- записывает результат атомарно;
- фиксирует `migratedAt` и `updatedAt`.

Ownership не восстанавливается предположением по существующим файлам или настройкам. Ресурс считается принадлежащим WinState только после успешного apply или подтверждённой миграции ledger.

## Transaction manifests

Transaction manifest является журналом фактически выполненных действий, а не повторно вычисляемым планом. Новая версия обязана использовать persisted action order и backup references.

Если transaction schema новее текущей версии приложения:

```text
rollback/resume → blocked
system mutation → blocked
```

Пользователь получает диагностическое сообщение с требованием использовать совместимую или более новую WinState.

## Атомарная запись

JSON/YAML/Markdown state files создаются так:

```text
serialize → temporary file → flush/write → atomic move/replace
```

Временный файл находится в том же каталоге, чтобы операция перемещения оставалась в пределах одного filesystem volume.

## SQLite

SQLite использует последовательные numbered migrations. Версия приложения:

- применяет отсутствующие известные migrations по порядку;
- не удаляет пользовательские данные при обычном upgrade;
- не открывает базу на запись, если обнаружена неизвестная более новая schema;
- не выполняет downgrade schema автоматически.

## Release marker

`winstate.release.json` является частью доверенной структуры официального ZIP. В 1.0 marker содержит:

- `schemaVersion`;
- `product`;
- `version`;
- `runtime`;
- `repository`;
- `packagedAtUtc`;
- `authenticodeSigned`.

Updater обязан отклонить package с несовместимым product/runtime/version или повреждённым marker.

## Backward compatibility

В пределах major version `1.x`:

- существующие manifest поля не меняют смысл;
- новые необязательные поля получают безопасные defaults;
- удаление поля требует отдельной migration;
- CLI exit codes сохраняют значение;
- stable release не должен требовать ручного удаления `.winstate`.

## Breaking changes

Breaking change допускается только при повышении major version или через заранее документированную staged migration. Release notes должны содержать:

- затронутые форматы;
- минимальную совместимую версию;
- способ создания backup;
- способ rollback;
- необратимые последствия, если они есть.

## Recovery

Перед восстановлением updater backup WinState создаёт safety backup текущей установки. Пользовательские каталоги `.winstate`, `profiles` и `logs` не копируются из старого package поверх актуальных данных и не включаются в замену release payload.

### Transaction Engine 2.0

Профили и ownership ledger остаются схемы 1. Новые Unified, Workspace и Environment журналы имеют схему 2 в backups/transactions. Старые журналы остаются на месте; прежние команды rollback работают с подтверждёнными записями. Legacy Environment журналы без точного WAL требуют ручной проверки, если apply не завершился успешно. Неизвестные схемы запрещают мутации.

## Capture & Drift (1.5.0)

Существующие YAML и журналы не требуют миграции. Capture пишет манифест схемы 2; `snapshot verify` читает схемы 1 и 2. История наблюдения использует отдельный контейнер SHA-256 со схемой 1 полезной нагрузки. Не перезаписывает существующие профили и отчёты. Формат SQLite и транзакций не изменён.

## Portable Environment (1.6.0)

Новые независимые форматы: ZIP `manifest.json` схема 1 и кеш `<home>/cache/sha256/<digest>`. Миграция существующих home, YAML, lock и истории не требуется. Импорт в новый каталог не переносит lock, SQLite, ownership или транзакции; проверяйте профиль и создавайте новый lock на целевой машине. Старые YAML с динамическими путями зависимостей остаются работоспособными вне комплектов.

## Supply Chain Security (1.7.0)

Схемы YAML, lock, bundle, history и транзакций неизменны. Release marker schema 2 добавляет sourceCommit; старые markers не принимаются новым автоматическим updater, но явное recovery старых backup остаётся поддержанным. Потенциально секретные публичные параметры и пути с reparse points отклоняются. Используйте обычный путь без ссылки, храните секреты во внешнем источнике и проверяйте план.
