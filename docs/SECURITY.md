# Модель безопасности

[Документация](README.md) · [Главная страница](../README.md)

> Profile Engine 2.0 проверяет наличие внешних secret refs, не подставляя их значения в ресурсы. Lock проверяет целостность выбранных входов, но не является цифровой подписью. См. [границы безопасности](releases/v1.2.0.md).


Forge 2.0 отменяет интерактивное применение при изменении подтверждённого плана. Хеш не является подписью и не заменяет доверие к исходному профилю, повторные проверки ресурсов или policy gates. Интерфейс не выводит содержимое payload и значения secret refs в таблице транзакций; имена ресурсов и диагностические сообщения, JSON/Markdown-отчёты и журналы по-прежнему могут содержать локальную конфигурацию и не предназначены для публикации.



Windows Settings (1.4.0) ограничивает питание выбором существующей схемы; сеть — метрикой конкретного интерфейса ActiveStore с Critical gate; Windows Terminal — созданием отдельного фрагмента без перезаписи; шрифты — проверкой регистрации. Checkpoint привязан к машине, для Terminal также к пользователю и пути. Откат прекращается при стороннем изменении ресурса. [Границы и предупреждения](WINDOWS_SETTINGS.md).


## Запреты по умолчанию

- нет скрытых системных изменений;
- нет apply без execution graph;
- нет elevated/Critical/irreversible actions без отдельного разрешения;
- нет обратимой мутации без подготовленной контрольной точки и сохранённого намерения;
- нет success без verification;
- нет массового удаления unmanaged resources;
- нет автоматической перезагрузки;
- нет выполнения profile values как shell-команд;
- значения внешних secret refs не сохраняются и не материализуются; обычные ресурсы могут содержать конфиденциальные данные, поэтому не передавайте через них секреты;
- нет self-update source checkout;
- нет установки release ZIP без SHA-256, подписанной provenance и marker validation.

## Доверительная граница профиля

Профиль считается входными данными, а не доверенным кодом. Profile Engine:

- ограничивает includes;
- обнаруживает inheritance cycles;
- нормализует пути;
- валидирует package/feature states и scopes;
- не выполняет environment/package/feature values как команды.

## Unified Apply Engine safeguards

### Plan before mutation

Provider plans объединяются в общий graph. Engine повторно проверяет:

- уникальность action IDs;
- существование dependencies;
- отсутствие cycles;
- наличие executor для каждого provider;
- platform support каждого executor.

### Central risk policy

| Группа | Требование |
|---|---|
| User/Low | обычное явное подтверждение graph |
| Administrator | отдельное `AllowAdministrator` |
| Critical | отдельное `AllowCritical` |
| No rollback | отдельное `AllowIrreversible` |
| Reboot | status pending; автоматический reboot не выполняется |

Provider описывает свойства action, но не принимает решение о пользовательском подтверждении.

### Контрольные точки и блокировка

Перед каждым обратимым действием вызывается `PrepareRollbackAsync`, сохраняется SHA-256 контрольной точки и записывается Running. Неудача подготовки блокирует дальнейшее выполнение и приводит к попытке отката начатых обратимых действий. Один writer на home сериализует изменение ресурсов процессами WinState.

### Persisted progress

`transaction.json` записывается через temporary file и replacement. После каждого verified action progress сохраняется, чтобы resume не повторял уже подтверждённое действие.

### Verify after apply

`ActionExecutionResult.Succeeded` недостаточно. После него обязателен `VerifyAsync`. Несовпадение переводит action в `VerificationFailed`.

### Automatic cross-provider rollback

Automatic rollback включён по умолчанию. Engine проходит начатые и подлежащие восстановлению действия в обратном порядке и вызывает executor соответствующего provider.

### Cancellation

При `Ctrl+C` engine сохраняет manifest. Аварийный rollback выполняется с `CancellationToken.None`, чтобы повторная отмена не оставила восстановление незавершённым.

## Environment Provider safeguards

- User scope — `Low`;
- Machine scope — `Medium` и `RequiresAdministrator`;
- неописанные variables не удаляются;
- неизвестные PATH entries сохраняются;
- identity не содержит само значение variable;
- provider повторно читает Windows после изменения;
- checkpoints восстанавливают исходное existence/value или полный PATH scope.

## WinGet Provider safeguards

### Без shell-интерпретации

`ProcessWingetClient` использует:

```csharp
ProcessStartInfo.ArgumentList
```

Package ID, source, version и scope передаются отдельными arguments. Строка profile не превращается в PowerShell/cmd command line.

### Exact package identity

Install/upgrade/uninstall используют:

```text
--id <id> --exact --disable-interactivity --silent
```

Это снижает риск выбора package по частичному имени. Source передаётся явно, когда указан в profile.

### Agreements и non-interactive execution

Для install/upgrade передаются package/source agreements. Переменная `WINGET_DISABLE_INTERACTIVITY=1` и CLI flag запрещают неожиданный interactive prompt внутри transaction engine.

### Rollback truthfulness

| Operation | `SupportsRollback` | Причина |
|---|---:|---|
| новая установка | true | package отсутствовал и может быть удалён |
| upgrade | false | старая версия/installer могут быть недоступны |
| uninstall | false | точная версия и source могут исчезнуть |

WinState не создаёт фиктивный checkpoint для upgrade/uninstall. Такие actions попадают в irreversible group и требуют `AllowIrreversible`.

### Remove-unmanaged protection

Поле `removeUnmanagedPackages` не запускает массовое удаление. Неизвестные пакеты остаются нетронутыми.

### Verification

После изменения provider повторно выполняет inventory lookup по exact ID/source. Exact-version profile дополнительно проверяет установленную версию.

## Windows Optional Features safeguards

### Administrator boundary

Все feature actions получают `RequiresAdministrator = true`. WinState не выполняет скрытый UAC restart: пользователь заранее видит admin group и должен запустить elevated process самостоятельно.

### DISM invocation

Production client вызывает только фиксированный набор операций:

```text
/Online /Get-Features /Format:Table /English
/Online /Enable-Feature  /FeatureName:<name> /NoRestart /Quiet /English [/All]
/Online /Disable-Feature /FeatureName:<name> /NoRestart /Quiet /English
```

Произвольные DISM flags из profile не поддерживаются.

### No silent reboot

`/NoRestart` обязателен. Exit code `3010` считается успешной операцией с reboot requirement и переводит transaction в `SucceededRebootPending`, если reboot policy не разрешена.

### Checkpoint и rollback

До apply сохраняется точное исходное состояние Enabled/Disabled. Rollback возвращает его обратной DISM-операцией. После apply и rollback provider повторно читает inventory.

### Unknown features

Feature, отсутствующая в DISM inventory, создаёт `Unsupported` action. Она не передаётся в DISM как предполагаемое корректное имя без отображения в плане и irreversible authorization.

## Повышение прав

WinState не должен постоянно работать от администратора. Environment User и package User actions можно выполнять обычным процессом. Machine packages и все Optional Features требуют отдельной admin policy.

## Update Uplink threat model

### Источник и version selection

- по умолчанию используется GitHub Releases `Onmaynec/WinState`;
- draft releases игнорируются;
- stable channel игнорирует prerelease;
- version сравнивается локальным Semantic Version parser;
- downgrade автоматически не выполняется.

### Asset integrity и происхождение

Updater 1.7.0 принимает только точный официальный ZIP и checksum, проверяет размер, SHA-256, GitHub OIDC/Sigstore attestation через доверенный gh, repository/workflow/main/commit/hosted runner и marker v2. ZIP проверяется до записи, staging повторно проверяется до копирования. Проверка отсутствующей provenance не отключается автоматически. Встроенный Authenticode не заявляется без сертификата.

См. [Supply Chain Security](SUPPLY_CHAIN_SECURITY.md) и [Auto Update](AUTO_UPDATE.md).

## Секреты

Обычные profiles, checkpoints, transaction manifests, logs и SQLite history не предназначены для секретов. Запрещено помещать туда access tokens, пароли, private keys, credential-bearing connection strings и recovery codes.

## Backup boundary

Provider checkpoint и updater backup не являются Windows System Image. Они покрывают только конкретные управляемые resources или install directory WinState.

## Reporting

Для security issue используйте root [`SECURITY.md`](../SECURITY.md). Не публикуйте exploit details и secrets в открытом issue.

## Комплекты и офлайн-кеш (1.6.0)

Комплект проверяет замкнутый граф, размеры, SHA-256, относительные переносимые пути, регистр, дубликаты и ZIP-ссылки до записи. Импорт и кеш публикуют только новые файлы/каталоги, не запускают команды и не дают ownership. Манифест без подписи не доказывает происхождение; сверяйте внешний хеш по доверенному каналу. Исходные YAML и Workspace source передаются дословно, поэтому проверяйте отсутствие конфиденциальных данных; значения secret refs из среды автоматически не копируются. [Границы](PORTABLE_ENVIRONMENT.md).


## Supply Chain Security (1.7.0)

Detached ECDSA P-256 позволяет проверить локальный файл доверенным публичным ключом. Профили, source, lock, Workspace и recovery запрещают reparse points, а эвристики публичных параметров блокируют подозрительные имена, известные форматы ключей/токенов и подстановку secret refs. Хранящиеся обычные значения могут оставаться конфиденциальными; использовать как универсальный DLP нельзя. Подробнее: [границы и проверки](SUPPLY_CHAIN_SECURITY.md).
