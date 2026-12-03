# FanControl.Service — служба, API и веб-интерфейс

## Purpose

Точка входа для постоянной работы: служба Windows под `LocalSystem` держит цикл
регулирования и отдаёт HTTP API с веб-интерфейсом на loopback-адресе.

## Ownership

Владеет жизненным циклом службы, HTTP-контрактом, раздачей статики и политикой
поведения при остановке. Не владеет логикой кривых (`Core`) и протоколом BMC (`Ipmi`).

## Local Contracts

- Запускается как служба (`Microsoft.Extensions.Hosting.WindowsServices`), но должна
  работать и из консоли для отладки.
- `ContentRootPath` привязывается к `AppContext.BaseDirectory`, когда процесс запущен
  под SCM: рабочим каталогом службы является `C:\Windows\System32`.
- `wwwroot` обязан физически присутствовать в каталоге сборки и публикации.
  Web SDK в .NET 10 не копирует его в output, поэтому в `.csproj` объявлен явный
  `Content Update` с `CopyToOutputDirectory`/`CopyToPublishDirectory`.
- HTTP слушает только `http://127.0.0.1:5080`. Это локальная административная
  поверхность, а не сетевой сервис.
- **Запуск службы не пишет в ШИМ.** Никаких записей при старте: исходное состояние
  вентиляторов сохраняется, пока оператор не включит регулирование.
- Отсутствие IPMI не мешает старту: `IpmiAccessor` запоминает причину отказа,
  API сообщает её через `ipmiAvailable=false` и поле `error`.
- Остановка службы и любой аварийный выход обязаны оставлять вентиляторы на безопасной
  скважности (100 %), а не «как было»: прошивка BMC не вернёт управление сама.

## Local Contracts — HTTP API

| Метод | Путь | Назначение |
|---|---|---|
| GET | `/api/info` | плата, прошивка BMC, версия IPMI, доступность канала |
| GET | `/api/sensors` | все датчики в инженерных единицах |
| GET | `/api/profile` | каналы платы и их управляемость |
| POST | `/api/fans/{channel}?duty=N` | задать скважность на одном канале |
| POST | `/api/fans/all?duty=N` | задать скважность на всех управляемых каналах |

DTO объявлены в конце `Program.cs`, перечисления сериализуются строками
(`JsonStringEnumConverter`). Контракт зеркалится в `web/src/types.ts` — менять обе стороны сразу.

## Work Guidance

- Новые эндпоинты добавлять минимальными API и парой DTO, без контроллеров.
- Ошибки оборудования отдавать как `503` с `detail`, а не `500`: интерфейс должен
  отличать «датчики сломаны» от «нечего показывать».
- Цикл регулирования (пока не реализован) обязан переиспользовать `Core.Regulator`
  и переживать потерю датчиков через failsafe.

## Verification

```powershell
dotnet build src/FanControl.Service -c Release
# запуск elevated, затем:
Invoke-RestMethod http://127.0.0.1:5080/api/info
Invoke-RestMethod http://127.0.0.1:5080/api/sensors | Measure-Object   # ожидается 51 датчик
# публикация без зависимостей в системе:
dotnet publish src/FanControl.Service -c Release -r win-x64 --self-contained true
```

## Child DOX Index

Нет дочерних документов.
