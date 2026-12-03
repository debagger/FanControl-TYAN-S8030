# src — состав решения

## Purpose

Исходный код .NET-решения `FanControl`. Разделение на слои задано так, чтобы добавление
новых датчиков, каналов или способов управления не затрагивало существующий код.

## Ownership

Документ владеет составом проектов, их зависимостями и общими соглашениями сборки.
Локальные правила каждого проекта — в его собственном `AGENTS.md`.

## Local Contracts

| Проект | Назначение | Зависит от |
|---|---|---|
| `FanControl.Core` | модели датчиков, регулятор вентилятора; без привязки к Windows | — |
| `FanControl.Ipmi` | транспорт KCS, OEM-привод ШИМ, CIM-датчики | Core, `System.Management` |
| `FanControl.Service` | служба Windows + Kestrel + веб-интерфейс | Core, Ipmi |
| `FanControl.Tray` | иконка в области уведомлений, запуск/остановка службы | SCM, loopback HTTP |
| `FanControl.Cli` | диагностика каналов и датчиков | Core, Ipmi |

Правила:

- `Core` не ссылается ни на `System.Management`, ни на `Microsoft.Win32` — он должен
  оставаться тестируемым и переносимым.
- Всё, что знает про `0x2E/0x44`, `0xCA2` и устройства Windows, живёт в `Ipmi` или выше.
- Целевая платформа: `net10.0` для `Core`, `net10.0-windows` для остальных.
- Централизованные свойства сборки (TFM, версии пакетов, publish-профиль) задаются
  в `Directory.Build.props`, если появятся повторы.

## Work Guidance

- Новый проект добавляется в `FanControl.slnx` и в таблицу выше.
- Тесты доменной логики живут в `tests/FanControl.Core.Tests`, тесты хранения настроек —
  в `tests/FanControl.Service.Tests` (вне `src`: это не поставляемый код).
- Публикация self-contained проверяется только после того, как собрана вся солюшн.
- Не дублировать логику между `Service` и `Cli`: обе точки входа используют слои `Core`/`Ipmi`.

## Verification

```powershell
dotnet build -c Release
dotnet publish src/FanControl.Service -c Release -r win-x64 --self-contained true
```

## Child DOX Index

- [`FanControl.Core/AGENTS.md`](FanControl.Core/AGENTS.md) — модели датчиков и регулятор вентилятора.
- [`FanControl.Ipmi/AGENTS.md`](FanControl.Ipmi/AGENTS.md) — транспорт и все сведения о протоколе.
- [`FanControl.Service/AGENTS.md`](FanControl.Service/AGENTS.md) — служба, HTTP API, публикация.
- [`FanControl.Tray/AGENTS.md`](FanControl.Tray/AGENTS.md) — иконка в трее и управление службой.
- [`FanControl.Cli/AGENTS.md`](FanControl.Cli/AGENTS.md) — диагностические команды.
