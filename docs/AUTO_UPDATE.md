# Автоматическое обновление и Recovery WinState

[Документация](README.md) · [Главная страница](../README.md)

## Обзор

`WinState.Update` проверяет GitHub Releases, сравнивает semantic versions и безопасно подготавливает официальный Windows package к установке. WinState 1.0 также умеет восстановить установку из updater backup.

## Режимы

Переменная `WINSTATE_AUTO_UPDATE`:

| Значение | Поведение |
|---|---|
| `off` | не проверять Releases |
| `check` | проверить и только сообщить |
| `prompt` | спросить перед скачиванием; значение по умолчанию |
| `install` | скачать, проверить и запланировать установку |

`WINSTATE_UPDATE_CHANNEL` принимает `stable` или `prerelease`. Для ветки 1.x рекомендуется `stable`.

## Проверка package

Для текущего runtime ожидаются ZIP и отдельный `.sha256`:

```text
WinState-<version>-win-x64.zip
WinState-<version>-win-x64.zip.sha256
```

или аналогичные файлы `win-arm64`.

Порядок проверки с 1.7.0:

1. Только точные имена ZIP и checksum, размеры и официальные HTTPS URL.
2. Checksum содержит один SHA-256 и точное имя ZIP; несовпадение блокирует установку.
3. Подписанная GitHub attestation через доверенный `gh`: repository, release workflow, main, полный commit SHA, hosted runner.
4. ZIP проверяется на лимиты, traversal, дубликаты, reserved names, links/reparse points и пользовательские пути.
5. Marker schema 2: product, version, runtime, repository, sourceCommit; обязательные EXE, DLL, deps и SBOM.
6. Перед копированием повторно проверяются хеши staged payload.

Release marker отражает фактический Authenticode status. Без сертификата Windows PE-файлы не считаются подписанными Authenticode. Отсутствие gh, сети или attestation блокирует автоустановку; старые версии требуют ручного переноса, а альтернативный репозиторий поддерживается только для checks. Подробнее: [Supply Chain Security](SUPPLY_CHAIN_SECURITY.md).

## Установка

Работающие `winstate.exe` и DLL могут быть заняты Windows. Поэтому основной процесс:

1. загружает и проверяет package;
2. распаковывает его в staging;
3. создаёт updater script;
4. запускает отдельный PowerShell process;
5. завершает текущую session.

Updater ждёт завершения PID, повторно проверяет integrity manifest и байты, сохраняет backup текущей установки в уникальном staging-каталоге, копирует release payload, пишет `update-success.txt` и перезапускает `winstate.exe`. При ошибке сохраняется `update-error.log` рядом со staging; используйте явный recovery.

## Восстановление updater backup

Подготовка recovery без запуска:

```powershell
.\winstate.exe update prepare-restore <backup-directory> --install <directory>
```

Запуск восстановления:

```powershell
.\winstate.exe update restore <backup-directory> --yes
```

Можно явно указать каталог установки:

```powershell
.\winstate.exe update restore <backup-directory> --yes --install C:\Tools\WinState
```

Перед restore WinState:

1. проверяет наличие `winstate.exe` и `winstate.release.json` в backup;
2. создаёт safety backup текущей установки;
3. исключает пользовательские `.winstate`, `profiles`, `logs`, `updates`, `backups` и `cache`;
4. создаёт `restore-update.ps1`;
5. после подтверждения запускает его отдельным процессом;
6. ждёт завершения текущего PID;
7. восстанавливает release payload;
8. пишет `restore-success.txt` и перезапускает приложение.

Ошибка сохраняется рядом со script в `restore-error.log`.

## Сохраняемые пользовательские данные

Updater и restore не используют пользовательские state directories как release payload:

```text
.winstate
profiles
logs
updates
backups
cache
```

Рекомендуется хранить `WINSTATE_HOME` вне install directory.

## Source mode

Self-install определяется наличием одновременно:

```text
<AppContext.BaseDirectory>/winstate.exe
<AppContext.BaseDirectory>/winstate.release.json
```

При `dotnet run` updater может проверить новую версию, но не перезаписывает source checkout.

## Stable release pipeline

```text
restore → build → tests
→ optional Authenticode sign/verify
→ win-x64 package → win-arm64 package
→ release marker verification
→ ZIP + SHA-256 + SBOM + SHA256SUMS
→ GitHub OIDC/Sigstore attestation → gh verify
→ GitHub Release
```

Authenticode stage выполняется только при наличии официального signing certificate в защищённой CI-конфигурации. После packaging сертификат удаляется из runner store. SHA-256 и marker verification выполняются всегда.

Публикация запускается после успешного build main с тем же HEAD/commit. Стабильная версия проекта публикуется как **Latest**; tag-trigger/manual bypass больше нет.

## Ограничения

- self-install и автоматический restore работают только в Windows;
- proxy/firewall может блокировать GitHub API или downloads;
- SHA-256 не заменяет доверенную identity; attestation не эквивалентна Authenticode;
- GitHub CLI и доступ к GitHub обязательны для provenance;
- явный restore старого backup не проверяет его историческую provenance;
- delta updates не поддерживаются: загружается полный ZIP.
