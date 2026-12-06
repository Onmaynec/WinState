# Unified Apply Engine

[Документация](README.md) · [Главная страница](../README.md)

## Назначение

`WinState.Apply` — общий transaction engine для всех системных providers WinState. Он не знает о YAML, Spectre.Console, SQLite SQL или конкретных Windows API. На вход engine получает готовые `PlannedAction` и зарегистрированные `IApplyProviderExecutor`.

В текущем execution graph зарегистрированы Environment, WinGet, Optional Features, Windows System и Workspace. Единая модель журнала используется начиная с 1.1.0; YAML-профиль всех провайдеров — с 1.2.0.


### Подтверждение плана в Forge 2.0

Интерактивный frontend передаёт fingerprint просмотренного плана в прикладной workflow. План пересчитывается, и при несовпадении (исходный профиль, действия и их свойства, включая исходное/желаемое состояние) мутации не начинаются. При совпадении выполняется именно пересчитанный план, далее действуют обычные проверки состояния и разрешения движка. SHA-256 здесь не является подписью или разрешением. CLI с `--yes` сохраняет прежний контракт.


## Основные модели

- `IApplyProviderExecutor` — adapter apply/verify/rollback конкретного provider;
- `ApplyEngineOptions` — подтверждённые policy-флаги;
- `ApplyEngineRequest` — профиль, working directory, backup root и actions;
- `UnifiedApplyPlan` — отсортированный graph, providers и risk groups;
- `ApplyTransactionManifest` — persisted transaction state;
- `ApplyEngineReport` — итог выполнения, resume или rollback.

## Построение graph

`BuildPlan` выполняет:

1. проверку уникальности `ActionId`;
2. проверку существования всех `DependsOn`;
3. deterministic topological sort;
4. обнаружение dependency cycles;
5. список участвующих providers;
6. risk groups;
7. flags admin/reboot/irreversible;
8. вычисление максимального риска.

При одинаковом входном плане порядок выполнения остаётся стабильным.

## Risk policy

До checkpoints engine проверяет:

- elevated actions требуют `AllowAdministrator`;
- `Critical` actions требуют `AllowCritical`;
- actions без rollback требуют `AllowIrreversible`;
- reboot не выполняется автоматически только потому, что action его допускает.

UI собирает эти разрешения отдельными подтверждениями. Provider не может самостоятельно обойти policy.

## Контрольные точки

Для каждого обратимого действия engine вызывает `PrepareRollbackAsync` непосредственно перед мутацией, записывает SHA-256 контрольной точки и сохраняет состояние Running в журнале.

```text
validate action A → prepare checkpoint A → flush → persist Running A
→ apply A → verify A → persist result A
→ validate action B → prepare checkpoint B → ...
```

Если обязательная контрольная точка не создана или не прошла проверку, действие не выполняется и движок инициирует восстановление уже начатых обратимых действий.

## Выполнение и verification

Для каждого action:

```text
ApplyAsync
→ проверить ActionStatus.Succeeded
→ VerifyAsync
→ сохранить verified result в transaction.json
→ перейти к dependents
```

Успешный API call без verification не считается успехом.

## Persisted manifest

```text
<WINSTATE_HOME>/backups/transactions/<transaction-id>/
├── transaction.json
└── providers/
    ├── environment/
    └── <provider>/
```

Manifest содержит:

- transaction/profile ID;
- working directory;
- start/completion time;
- transaction status;
- policy options;
- полный ordered plan;
- backup references;
- результаты выполненных actions;
- reboot-required flag.

Запись выполняется во временный файл с последующей заменой итогового manifest.

## Resume

`ResumeAsync` загружает manifest и пропускает actions со статусом `Succeeded`. Остальная часть graph выполняется в исходном dependency order.

Resume разрешён только при подтверждённых предыдущих действиях и допустимом статусе транзакции. При неопределённом результате выполните `transaction recover`, а при несовпадении — rollback. Завершённые и восстановленные журналы повторно не запускаются.

## Cross-provider rollback

Automatic и manual rollback:

1. определяют начатые действия, которые подлежат восстановлению;
2. обходят общий plan в обратном порядке;
3. находят executor по `ProviderId`;
4. передают provider backup reference;
5. сохраняют `RolledBack` или `RollbackFailed` result.

Таким образом, provider B может откатиться раньше provider A даже при одной общей транзакции.

## Reboot pending

Action может поставить `MayRequireReboot`. После успешной verification transaction получает:

```text
SucceededRebootPending
```

если reboot ещё не разрешён и не оркестрирован. Автоматическая перезагрузка не выполняется.

## Transaction Matrix

Cyber Nexus предоставляет каналы:

- `[11] BUILD EXECUTION GRAPH`;
- `[12] EXECUTE VERIFIED GRAPH`;
- `[13] RESUME INTERRUPTED`;
- `[14] CROSS-PROVIDER ROLLBACK`.

Экран показывает providers, actions, risk groups, dependencies и persisted history.

## Тестирование

`WinState.Apply.Tests` использует два fake provider executors и проверяет:

- dependency ordering;
- risk grouping;
- cycle detection;
- cross-provider rollback после ошибки второго provider;
- reboot-pending status;
- сохранение transaction manifest.

## Текущие ограничения

- нет параллельного выполнения независимых actions;
- нет Windows startup task для автоматического resume после reboot;
- необратимые операции требуют разрешения и могут нуждаться в ручном восстановлении;
- distributed/remote execution не входит в scope проекта.


## Стабилизация 1.0.1

Начало каждого действия фиксируется в transaction.json со статусом Running до вызова провайдера.
Откат включает начатые и непроверенные действия, использует последние статусы записей и фиксирует результат каждого rollback.
При неопределённом действии Resume блокируется: выполните rollback, проверьте систему и создайте новый план.
В 1.0.1 использовалась схема 1; неизвестные версии журналов отклоняются. Межпроцессная блокировка и схема 2 реализованы в 1.1.0.


## Transaction Engine 2.0 (1.1.0)

Новые транзакции используют схему 2; старые unified manifests читаются без миграции. Checkpoints создаются по одному непосредственно перед действием и имеют SHA-256. Manifest и backup записываются до мутации через flush и атомарную замену. Незавершённый rollback фиксируется отдельным статусом.

`transaction recover` только сверяет Running с фактическим состоянием, не повторяет мутацию; `resume --yes` доступен после подтверждения всех начатых действий. При несовпадении требуется rollback. Схема 1 не имеет checksum, поэтому автоматически подтверждать прерванное действие нельзя.

Консервативный LIFO блокирует старый rollback при наличии более нового невосстановленного журнала в том же home. Это намеренно строже анализа отдельных ресурсов: PATH, каталоги и системные провайдеры могут иметь общие зависимости. См. [оговорки](releases/v1.1.0.md).

Для необратимого или неоднозначного результата после ручной проверки и остановки внешних процессов доступно `transaction acknowledge <id> --yes`: закрытие журнала без мутаций. Более старый rollback остаётся заблокирован.
