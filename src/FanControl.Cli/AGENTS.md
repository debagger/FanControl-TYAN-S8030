# FanControl.Cli — диагностика

## Purpose

Консольный инструмент для работы с BMC без службы: сведения о плате, чтение датчиков
и прямая установка скважности. Нужен для ввода в эксплуатацию и разбора инцидентов.

## Ownership

Владеет набором команд и их выводом. Не содержит собственной логики протокола —
использует `FanControl.Ipmi` и `FanControl.Core`.

## Local Contracts

- Команды чтения (`devid`, `sensors`) не меняют состояние оборудования.
- Команды записи (`set`, `all`) обязаны печатать completion code и его расшифровку:
  отказ BMC — ожидаемый результат для неуправляемого канала, а не ошибка программы.
- Коды возврата: `0` успех, `1` ошибка команды/отказ BMC, `2` прочее исключение,
  `3` IPMI недоступен.
- Требуется запуск от администратора.

## Work Guidance

- Новые команды держать однострочными в `switch` и выносить тело в отдельный метод.
- Не добавлять в CLI сценарии с циклами и таймерами — это область службы.

## Verification

```powershell
dotnet build src/FanControl.Cli -c Release
# elevated:
src\FanControl.Cli\bin\Release\net10.0-windows\FanControl.Cli.exe devid
src\FanControl.Cli\bin\Release\net10.0-windows\FanControl.Cli.exe sensors
tools\verify-cli.ps1
```

## Child DOX Index

Нет дочерних документов.
