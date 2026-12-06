# Windows Settings — v1.4.0

[Документация](README.md) · [Главная страница](../README.md)

Провайдер `windows.settings` расширяет единый граф YAML v2. Применение работает только на Windows; профиль проверяется и на других платформах. Существующие System Control, Workspace и команды CLI сохранены.

## Инвентаризация

```powershell
winstate windows inventory
```

Команда выводит JSON: активную схему и GUID доступных схем питания, GUID и названия адаптеров, зарегистрированные имена шрифтов, каталог фрагментов Terminal. Она не изменяет конфигурацию. Раздел доступен и в Forge 2.0 → Диагностика → Инвентаризация Windows Settings.

## Формат YAML

```yaml
schemaVersion: 2
metadata:
  name: Рабочий компьютер
windowsSettings:
  power:
    activeScheme: 381b4222-f694-41f0-9685-ff5bb260df2e
  network:
    - adapterId: d71f6494-02eb-49d5-8258-3120f252ef8b
      family: IPv4
      metric: automatic
  terminal:
    - id: workstation
      shell: powershell
      fontFace: Cascadia Mono
      fontSize: 13
  fonts:
    - name: Consolas (TrueType)
```

GUID адаптера в примере условный; возьмите реальный из inventory. Для схемы питания тоже проверьте наличие. Все секции необязательны. Модули и overlays разрешают переопределение по ключу: одна активная схема, пара GUID/семейство адресов, ID фрагмента, имя шрифта. Поддерживаются публичные переменные.

| Ресурс | Диапазон | Риск и границы |
|---|---|---|
| `power.activeScheme` | GUID существующей схемы | Medium, администратор; не создаёт и не удаляет схемы |
| `network` | GUID адаптера, IPv4/IPv6, `automatic` или 1–9999 | Critical, администратор; меняет только метрику ActiveStore |
| `terminal` | ID 1–48 символов (латиница в нижнем регистре, цифры и дефис); shell `cmd` или `powershell`; размер 6–72 | Low, новый пользовательский фрагмент |
| `fonts` | Точное зарегистрированное имя из inventory | Read-only предпроверка; отсутствующий шрифт блокирует весь план |

Метрика может изменить предпочтительный маршрут и нарушить соединение. Не меняйте её через удалённую сессию без локального доступа. Настройка ActiveStore не сохраняет изменение на перезагрузку: PersistentStore, DNS, IPv4/IPv6-адреса, маршруты и firewall не изменяются. В автоматическом режиме проверяется режим, а не вычисленное системой число.

## Terminal и шрифты

Создаётся отдельный файл **WinState** в каталоге фрагментов текущего пользователя:

```text
%LOCALAPPDATA%\Microsoft\Windows Terminal\Fragments\WinState\winstate-<id>.json
```

Фрагмент добавляет отдельный профиль с детерминированным GUID, фиксированным системным shell и шрифтом. Основной `settings.json` и существующие профили не переписываются. Произвольные команды, пути назначения и ссылки/junctions не разрешены. Совпадающий файл даёт no-op; конфликтующий файл блокирует план. В 1.4.0 разрешено только создание; для новой конфигурации используйте новый ID или откатите исходную транзакцию после проверки.

Проверка шрифтов выполняется по именам значений HKCU/HKLM Fonts. Это факт регистрации, а не проверка бинарного файла, фактического рендеринга или семейства. WinState не устанавливает загруженные TTF/OTF и не удаляет шрифты. `terminal.fontFace` задаёт семейство, а `fonts.name` — точное имя регистрации; они не обязаны совпадать.

После создания фрагмента откройте Windows Terminal заново. Проверка WinState подтверждает файл, а не загрузку профиля в установленной версии Terminal. Если Terminal не установлен, файл может быть подготовлен заранее.

## План, применение и восстановление

Начните с [безопасного примера](../samples/windows-settings/workstation.yaml), который создаёт только фрагмент Terminal:

```powershell
winstate validate samples/windows-settings/workstation.yaml
winstate profile plan samples/windows-settings/workstation.yaml
winstate profile apply samples/windows-settings/workstation.yaml --yes
```

Для машинных изменений в проверенном плане нужны повышенные права и `--allow-machine`, для сети дополнительно `--allow-critical`. Forge запрашивает эти подтверждения отдельно.

Контрольная точка содержит исходное/желаемое значение и хеш назначения (машина, для Terminal также пользователь и путь). До изменения проверяется исходное состояние; после — целевое. Откат не перезаписывает ресурс, если его фактическое состояние отличается и от исходного, и от применённого; требуется ручная проверка. В случае переноса на другую машину/пользователя автоматическое восстановление блокируется. Гонки с независимыми системными процессами не исключаются, поэтому перед изменениями используйте локальный доступ и доверенные профили.

```powershell
winstate transaction list
winstate transaction rollback <id> --yes
```

Drift повторно строит план и учитывает эти ресурсы. Полный экспорт Windows Settings через Capture запланирован в 1.5.0. Существующие профили и журналы не требуют миграции.

## Контракты Windows

- [Powercfg — Microsoft Learn](https://learn.microsoft.com/windows-hardware/design/device-experiences/powercfg-command-line-options)
- [Set-NetIPInterface — Microsoft Learn](https://learn.microsoft.com/powershell/module/nettcpip/set-netipinterface)
- [JSON fragment extensions — Microsoft Learn](https://learn.microsoft.com/windows/terminal/json-fragment-extensions)
