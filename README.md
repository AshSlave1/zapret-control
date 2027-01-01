# ZAPRET//CTRL 2.0

Панель управления для [zapret](https://github.com/bol-van/zapret) на Windows 10. Работает с **zapret 2** (`winws2.exe`, Lua-стратегии) и с **zapret 1** (`winws.exe`). Читает существующие `.bat`-профили, запускает выбранную стратегию и показывает состояние обхода.

Это не VPN: приложение не шифрует трафик, не меняет DNS, службы, драйверы и реестр. Единственное, что оно создаёт в системе, — задачу автозапуска в Планировщике, и только если включить её в настройках. Неофициальный GUI, с авторами zapret не связан.

## Требования

- Windows 10 x64.
- [.NET 8 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/8.0).
- Установленный zapret: `bin\winws2.exe` и `WinDivert64.sys` (для zapret 2) или `bin\winws.exe` (для zapret 1).
- Права администратора — только для запуска и остановки обхода. Статус и диагностика работают без них.

## Запуск

1. Скачай `ZapretControl.exe` и `SHA256.txt` из [Releases](https://github.com/AshSlave1/zapret-control/releases/latest) и сверь хеш:
   ```powershell
   certutil -hashfile .\ZapretControl.exe SHA256
   ```
2. Запусти. Папку zapret приложение ищет само (рядом с exe, на рабочем столе, в типовых каталогах). Если не нашло — укажи вручную: **Настройки → Обзор → Применить**.
3. Выбери стратегию на вкладке **Стратегии**. Приложение подставляет профиль из списка «рабочих» (`knownGood`), а если он пуст — `general (ALT)` для zapret 2. Жёстко зашитого `general` больше нет: он стартует, но на TSPU не пробивает.
4. Нажми **Запустить обход**. Для запуска `winws2.exe` приложение попросит перезапуск от администратора.
5. Остановка — одна кнопка **Остановить обход**, без разблокировок и удержаний.

## Что умеет

- **Профили zapret 2** — разбирает `.bat` на глобальные аргументы и инстансы (`--name`, `--filter-tcp`, `--filter-udp`, `--filter-l7`, `--hostlist`, `--ipset`, `--payload`, `--lua-desync`), понимает `--lua-init`, `--template`, `--import` и секции `--new`. Профили zapret 1 тоже читает.
- **Редактор стратегии** — отдельное окно: список инстансов (добавить, удалить, переставить), поля имени, фильтров, опций, payload и действий, предпросмотр командной строки и проверка аргументов перед сохранением. Исходный `.bat` сохраняется в `.bak`.
- **Рейтинг стратегий** — кнопка **Замерить** запускает профиль, измеряет Cloudflare и CDN YouTube, пишет результат в историю и ставит оценку на карточку. Лучшая стратегия получает метку «★ ЛУЧШАЯ». Оценка: `Cloudflare × 0,4 + YouTube × 0,6`.
- **Перезапуск при смене стратегии** — тумблер в настройках: выбор другого профиля останавливает текущий обход и запускает новый.
- **YouTube WS** — режимы `disabled`, `ws-disorder`, `ws-fake`, `ws-disorder2` (`utils\youtube_ws.enabled`).
- **Game Filter** — режимы `disabled`, `tcp`, `udp`, `all` и диапазоны портов (`utils\game_filter.enabled`).
- **Диагностика** — процесс, служба WinDivert, TCP timestamps, сторонние DPI-инструменты, целостность профилей, VPN/прокси, доступность Discord/YouTube/Google/Cloudflare и DNS. Только чтение.
- **Проверка сайта** — DNS, HTTP-статус и задержка; домен можно сразу добавить в общий список или в исключения.
- **Списки** — редактор `list-general-user.txt`, `list-exclude-user.txt`, `ipset-exclude-user.txt` с валидацией и `.bak`.
- **Журнал, история статусов, история замеров, детали процесса** (PID, родитель, старт, командная строка).
- **Бэкапы** — настройки, списки, история замеров и рейтинги одним zip; перед восстановлением делается страховочная копия.
- **Портативный режим** — данные в папке `data` рядом с exe.
- **Мелочи** — мини-монитор поверх окон, избранные стратегии, поиск по журналу, ночные замеры в 20:00/22:00/00:00, уведомления в трее, `F5` — обновить, `Ctrl+D` — диагностика, кнопка **Обновить** на вкладках стратегий и списков.

## Редактор и сохранение

- При сохранении пути внутри папки zapret записываются как `%~dp0`, поэтому профиль переносится вместе с папкой.
- Тумблеры YouTube WS и Game Filter остаются в `.bat` переменными (`%YoutubeWSOptions%`, `%YoutubeWSProfile%`, `%GameFilterTCP%`, `%GameFilterUDP%`) — после правки стратегии переключатели продолжают работать.
- `winws2.exe` или `winws.exe` выбирается по поколению zapret; `service.bat` в список стратегий не попадает.

## YouTube WS и Game Filter

Карточки появляются, только если в папке есть `bin\winws2.exe`. Настройки пишутся в `utils\youtube_ws.enabled` и `utils\game_filter.enabled` (строки `mode=`, `tcp=`, `udp=`), соответствуют переключателям `load_youtube_ws` и `load_game_filter` в `service.bat`. Перед записью создаётся `.bak`; если обход запущен, приложение предложит перезапустить его.

## Безопасность

- Закрытие окна и выход из приложения **не останавливают** `winws2.exe` / `winws.exe`.
- Остановка — только по кнопке и только после подтверждения; приложение не решает за пользователя.
- Приложение останавливает процесс, который запустило само, сразу. Внешний `winws2.exe` — тоже, но с отдельным подтверждением.
- Если `winws2.exe` уже запущен, второй экземпляр не создаётся.

## Данные

В `%LOCALAPPDATA%\ZapretControl\`:

- `config.json` — настройки;
- `logs\app.log` — журнал;
- `speed-history.csv`, `status-history.csv`, `strategy-ratings.csv` — история и рейтинги;
- `backups\*.zip` — резервные копии.

В портативном режиме всё лежит в `data` рядом с `ZapretControl.exe`. Режим включается галочкой в настройках или файлом `portable.flag` и применяется после перезапуска.

## Сборка

```powershell
$env:DOTNET_ROOT="$env:LOCALAPPDATA\dotnet-sdk"
$env:PATH="$env:DOTNET_ROOT;$env:PATH"

dotnet build .\ZapretControl.csproj -c Debug
dotnet publish .\ZapretControl.csproj -c Release -r win-x64 --self-contained false -o .\publish
```

Exe — framework-dependent single-file: один файл, но нужен .NET 8 Desktop Runtime.

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\tools\make-icon.ps1
powershell -NoProfile -ExecutionPolicy Bypass -File .\tools\create-shortcut.ps1
```

## English

**ZAPRET//CTRL** is an unofficial Windows 10 GUI for the zapret DPI-bypass package. It supports zapret 2 (`winws2.exe`, Lua strategies) and zapret 1 (`winws.exe`). It reads existing `.bat` profiles, starts the selected strategy, and shows the current state. It is not a VPN and does not change DNS, services, drivers, or registry settings; the only system change is an optional scheduled task for autostart.

- Visual strategy editor with per-instance fields, command-line preview, and argument validation.
- Strategy rating from Cloudflare and YouTube CDN measurements; best score is marked on the card.
- YouTube WS and Game Filter switches for zapret 2 (`utils\youtube_ws.enabled`, `utils\game_filter.enabled`).
- Optional restart of the running bypass when another strategy is selected.
- Safe mode by default: process control is locked; stopping or switching requires explicit unlock and confirmation. External `winws2.exe` / `winws.exe` is never stopped automatically, and exiting the app never stops the bypass.
- Diagnostics, per-site DNS/HTTP check, lists editor, log, status history, backups, portable mode, scheduled speed tests, tray notifications, and a compact always-on-top monitor.

Requirements: Windows 10 x64, .NET 8 Desktop Runtime, an existing zapret installation, administrator rights to start/stop the bypass.

## Лицензия

MIT — текст в [LICENSE](LICENSE). История изменений — в [CHANGELOG.md](CHANGELOG.md). Текущая версия: **2.0.0**.
