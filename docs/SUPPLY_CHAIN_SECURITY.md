# Supply Chain Security

![WinState](../assets/winstate-logo.webp)

[Документация](README.md) · [Главная страница](../README.md) · [Изменения 1.7.0](releases/v1.7.0.md)

В этой версии целостность отделена от происхождения: SHA-256 обнаруживает изменение байтов, но не удостоверяет автора. Происхождение официальных релизов проверяется криптографическими GitHub artifact attestations (OIDC/Sigstore, SLSA provenance v1); локальные комплекты можно подписывать отдельным ключом ECDSA.

## Проверка официального релиза

**До запуска скачанного EXE** используйте отдельно установленный доверенный актуальный GitHub CLI. Получите полный SHA коммита официального тега `v1.7.0` из GitHub по доверенному каналу, подставьте его вместо `<commit>`:

```powershell
gh attestation verify WinState-1.7.0-win-x64.zip --repo Onmaynec/WinState --signer-workflow Onmaynec/WinState/.github/workflows/release.yml --source-ref refs/heads/main --source-digest <commit> --deny-self-hosted-runners --predicate-type https://slsa.dev/provenance/v1
```

То же для ARM64, отдельных `*.sbom.json` и `SHA256SUMS`. GitHub CLI проверяет криптографическую подпись, сертификат и identity, а не только наличие манифеста. Из уже доверенной установки WinState:

```powershell
winstate security verify-release WinState-1.7.0-win-x64.zip <commit>
```

Команда требует полный commit SHA, фиксирует repository, `release.yml`, `main`, hosted runner и тип SLSA; сторонние репозитории и подмена workflow не принимаются. Требуются доступ к GitHub и при необходимости аутентификация `gh`. Официальный GitHub CLI устанавливается отдельно; WinState не скачивает и не запускает неизвестные verifier binaries. Укажите абсолютный путь к доверенному `gh` в `WINSTATE_GH_PATH`, если он не найден в стандартном каталоге или доверенном PATH. Не используйте недоверенные каталоги PATH или подменённый verifier. Отсутствие gh, сбой сети/policy или отсутствие attestation блокируют проверку.

Документация: [GitHub artifact attestations](https://docs.github.com/en/actions/how-tos/secure-your-work/use-artifact-attestations/use-artifact-attestations), [gh attestation verify](https://cli.github.com/manual/gh_attestation_verify).

## SBOM

Для каждой платформы публикуется отдельный CycloneDX 1.5 JSON:

- `WinState-<version>-win-x64.sbom.json`
- `WinState-<version>-win-arm64.sbom.json`

Тот же документ включён в ZIP как `winstate.sbom.json`. [CycloneDX 1.5](https://github.com/CycloneDX/specification/blob/master/schema/bom-1.5.schema.json). Генератор использует фактический RID-specific `winstate.deps.json`: версии проекта, NuGet, runtime pack, зависимости, PURL для NuGet и предоставленные NuGet SHA-512. Отдельно в SBOM перечисляются SHA-256 всех файлов payload, кроме SBOM (самоссылка невозможна). Не заявляется полный список системных DLL, OS packages, build-time инструментов и лицензий транзитивных зависимостей. SBOM дополняет, а не заменяет аудит уязвимостей.

## Локальные подписи

Для своего ZIP-комплекта или другого артефакта до 1 ГиБ используйте самостоятельно созданный доверенный ключ **ECDSA NIST P-256**. WinState не генерирует и не хранит ключи в home, не передаёт их в сети. Форматы: локальный PKCS#8 private PEM, публичный SubjectPublicKeyInfo PEM, отдельная 64-байтная подпись IEEE P1363 (ECDSA SHA-256).

```powershell
winstate security sign workstation.zip private.pem workstation.sig
winstate security verify-signature workstation.zip public.pem workstation.sig
winstate bundle verify workstation.zip
winstate bundle unpack workstation.zip imported
```

Приватный PEM должен находиться в защищённом локальном каталоге; незашифрованный файл нельзя отправлять, включать в Git, профили или комплекты. В этой версии import зашифрованного PEM и автоматическое создание/ротация ключей не поддерживаются. Передавайте public PEM по доверенному каналу или сверяйте SHA-256 SPKI, который выводят обе команды. Подпись не содержит имени автора и не удостоверяет произвольный ключ; доверие к ключу устанавливается отдельно. Подписываются точные байты, любое изменение файла требует новой подписи. Sign не перезаписывает существующий файл. Verify не применяет профиль и не запускает артефакт. При работе с комплектом отдельно выполняйте структурную проверку и держите файлы в контролируемом каталоге между проверкой и импортом.

## Updater

Начиная с 1.7.0 автоматическая установка принимает только официальный ZIP с точным tag/version/runtime, полным commit SHA из Release, соответствующим именем и размером assets, HTTPS и разрешёнными GitHub redirect hosts. Проверяет checksum, затем подписанную provenance, затем marker schema 2 (product, version, runtime, repository, sourceCommit). Legacy releases без attestation остаются доступными для ручного восстановления, но updater 1.7.0 их автоматически не устанавливает. Настройка альтернативного репозитория разрешена для checks, не для self-install.

ZIP ограничен 256 МиБ, до 2048 entries, до 128 МиБ на файл и 512 МиБ распакованных данных. Запрещены дубликаты с любым регистром, конфликт файл/каталог, traversal, reserved Windows names, ADS, symlinks/junctions и пользовательские top-level каталоги. Проверка выполняется до распаковки в уникальное staging. До запуска updater повторно проверяются файлы и хеши; отдельный процесс проверяет integrity manifest после выхода родителя перед копированием. Не заменяются `.winstate`, `profiles`, `logs`, `updates`, `backups`, `cache`. Recovery старых копий остаётся явным локальным действием пользователя, не доказательством provenance.

## Защита профилей и секретов

- Чтение YAML, Workspace source, lock и файловых ресурсов блокирует ссылки/reparse points, в том числе в родительских каталогах; Workspace повторяет проверку перед apply, verify, rollback. Проверки не являются гарантией от враждебной одновременной модификации файловой системы процессом с теми же правами.
- Публичные YAML variables, `WINSTATE_VAR_*` и `--var` с потенциально секретными именами/форматами значения отклоняются. Конфликт имени публичной переменной с alias или env-name из secrets также запрещён.
- Нельзя материализовать `%SECRET_ENV%` в PATH/source/Workspace и других сохраняемых ресурсах, если имя похоже на секрет либо объявлено в secret refs данного графа. Схема 1 остаётся совместимой с обычными путями и обычными публичными параметрами.
- Известные форматы приватных PEM-ключей, GitHub токенов и URL со встроенными credentials отклоняются в публичных шаблонах, Workspace content/source и portable bundle; Capture дополнительно пропускает подобные значения. Диагностика не выводит найденное значение.
- Это защитные эвристики, **не DLP, не сканер всех токенов и не механизм безопасной подстановки секретов**. Любой явный source или обычный ресурс может содержать неизвестный секрет; проверяйте конфиденциальность данных, соблюдайте права доступа, не кладите секреты в YAML, checkpoints или отчёты.

## Релизный pipeline и границы

Публикация допускается только после успешного build актуального `main` в официальном репозитории, совпадения checkout, SHA и ref GitHub Actions. Версии действий закреплены полными commit SHA. Публикация не перезаписывает существующий Release; криптографическая проверка всех пяти subjects является обязательным gate. Ручные tag-trigger releases убраны: они не могли доказать успешный CI для этого же commit. ZIP и SBOM проверяются отдельно. Authenticode остаётся опциональным и зависит от настроенного сертификата; GitHub attestation **не** подписывает Windows PE-файлы Authenticode и не заменяет SmartScreen. Не заявляется уровень SLSA, который не проходил независимую оценку.
