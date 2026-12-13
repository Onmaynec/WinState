# Контракты провайдеров

[Документация](README.md) · [Главная страница](../README.md)

Провайдер — изолированный модуль, отвечающий за один класс ресурсов. UI, CLI и storage не должны содержать его системную реализацию.

## Provider SDK — исходный контракт v1

Подключите проект `src/WinState.Domain/WinState.Domain.csproj` из проверенного исходного дерева WinState 1.9.0. Реализуйте `IStateProvider` и, при наличии rollback, `IRollbackProvider`. Версия исходного контракта: `ProviderContract.Version`. Это SDK на уровне исходников; стабильный бинарный ABI, NuGet-пакет и загрузка сторонних DLL пока не предоставляются. Подключение к CLI требует явной интеграции в composition root и собственный mapper/executor.

```csharp
ProviderContract.ValidateProvider(provider);
var discovery = await provider.DiscoverAsync(context, cancellationToken);
ProviderContract.ValidateDiscovery(provider, discovery);
// При ошибке discovery не планируйте изменения.
if (discovery.Diagnostics.Any(d => !d.IsWarning ||
    d.Code.Contains("failed", StringComparison.OrdinalIgnoreCase)))
    throw new InvalidDataException("Discovery failed.");
var actions = await provider.PlanAsync(desired, new CurrentProviderState(discovery.Resources),
    planningContext, cancellationToken);
ProviderContract.ValidatePlan(provider, actions);
```

Валидатор проверяет структуру и согласованность заявленных возможностей, но не доказывает отсутствие побочных эффектов, честность risk или качество rollback. Пример минимального провайдера и тесты находятся в `tests/WinState.Apply.Tests/ProductionReadinessTests.cs`. Ядро отдельно валидирует принадлежность ресурса и enum для всех действий при построении execution graph. Cross-provider dependencies проверяет движок.

## Обязательный жизненный цикл

```text
DiscoverAsync → PlanAsync → ApplyAsync → VerifyAsync
```

Rollback-поддержка объявляется отдельным `IRollbackProvider`:

```text
PrepareRollbackAsync → ApplyAsync → VerifyAsync
                                  ↘ RollbackAsync on failure/request
```

## Возможности

`ProviderCapabilities` сообщает, поддерживает ли модуль:

- capture/discovery;
- apply;
- rollback;
- removal;
- offline mode;
- elevation;
- reboot.

Каждое действие обязано содержать identity, operation, risk, explanation, dependencies, elevation/reboot flags и признак rollback support.

## Environment Provider

Версия `0.4.0-alpha.1` содержит первый production-shaped provider:

| Возможность | Статус |
|---|---|
| User/Machine variable discovery | Да |
| PATH discovery | Да |
| Deterministic plan | Да |
| Variable create/modify | Да |
| PATH add/remove/reorder | Да |
| User/Machine risk policy | Да |
| Checkpoint | Да |
| Apply | Да |
| Verification | Да |
| Rollback | Да |
| SQLite history | Да |
| Windows CI vertical slice | Да |

Реализация находится в `src/WinState.Providers.Environment`. Системный доступ изолирован интерфейсом `IEnvironmentStore`; unit-тесты используют `InMemoryEnvironmentStore`.

Подробности: [Environment Provider](ENVIRONMENT_PROVIDER.md).

## Правила нового provider

Новый provider должен:

1. нормализовать resource identity;
2. возвращать только фактическое текущее состояние;
3. строить детерминированный план без побочных эффектов;
4. объяснять каждое изменение;
5. честно указывать risk, elevation и reboot;
6. создавать checkpoint до изменения, если заявлен rollback;
7. проверять результат повторным чтением системы;
8. не удалять unmanaged resources;
9. не записывать секреты в plan/history/logs;
10. иметь in-memory/fake adapter для unit-тестов;
11. иметь platform smoke test там, где это безопасно.

Новый provider не должен требовать изменения доменного ядра для обычных ресурсов и действий.

## Текущие провайдеры

| Провайдер | Руководство |
|---|---|
| Environment | [Переменные и PATH](ENVIRONMENT_PROVIDER.md) |
| WinGet, Windows Features | [Пакеты и компоненты](PACKAGES_FEATURES.md) |
| Registry, Services, Startup, Scheduled Tasks | [Windows System Control](SYSTEM_CONTROL.md) |
| Git, PowerShell, файлы и каталоги | [Workspace Control](WORKSPACE_CONTROL.md) |

Дальнейшие провайдеры перечислены в [дорожной карте](../ROADMAP.md).
