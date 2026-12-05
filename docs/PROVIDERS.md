# Контракты провайдеров

[Документация](README.md) · [Главная страница](../README.md)

Провайдер — изолированный модуль, отвечающий за один класс ресурсов. UI, CLI и storage не должны содержать его системную реализацию.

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
