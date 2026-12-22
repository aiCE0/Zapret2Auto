# Уведомления о сторонних компонентах и идеях

Собственный код Zapret2 Auto (оболочка в `src/`, сборочные скрипты и оригинальные материалы) лицензирован **PolyForm Noncommercial License 1.0.0** — см. корневой `LICENSE`. Компоненты ниже сохраняют свои исходные лицензии; эта лицензия не ограничивает права, предоставленные их авторами. Изменённые файлы, производные от z2k, остаются под MIT.

## zapret2 / winws2 v1.0.9

- Автор: bol-van и участники проекта.
- Источник: https://github.com/bol-van/zapret2
- Релиз: v1.0.9, https://github.com/bol-van/zapret2/releases/tag/v1.0.9
- Лицензия: MIT, Copyright (c) 2016-2026 bol-van.
- Полный текст лицензии и документация автора: `engine/licenses/zapret2-LICENSE.txt`, `engine/licenses/zapret2-readme.md`.

В `engine\` включены официальные двоичные файлы `windows-x86_64`, официальные Lua-модули (`zapret-lib.lua`, `zapret-antidpi.lua`, `zapret-auto.lua` добавлен нами), официальные блоб-пакеты из `files\fake` и официальные примеры фильтров WinDivert. Двоичные файлы не пересобирались и не модифицировались; их SHA-256 сверяются приложением при запуске. Добавленный нами `zapret-auto.lua` не заменяет официальные модули, а лишь настраивает случайный SNI для стандартного fake TLS.

## Идеи и проверенные сообществом наборы параметров

При проектировании каталога стратегий и алгоритма проверки использованы как справочники следующие открытые проекты:

- **Asterlike/zapret2UI** — https://github.com/Asterlike/zapret2UI (MIT). В частности, его каталоги стратегий и заметки о совместимости помогли выбрать комбинации Lua-параметров zapret2, семейства `hostfakesplit`, `fake + seqovl`, `wssize`, многоступенчатые fake/syndata-связки и понять, какие сигналы использовать при проверке доступности. Исходный код этого интерфейса в нашем приложении не используется.
- **Flowseal/zapret-discord-youtube** — https://github.com/Flowseal/zapret-discord-youtube. Источник распространённых в сообществе рецептов для Discord/YouTube, часть которых в переводе на `winws2` используется в каталоге.
- Документация и примеры из релиза **bol-van/zapret2** (в том числе многостратегийный пример из `docs/readme.md` и описания сигнатур `--lua-desync` в `docs/manual.md`).

Параметры стратегий — это конфигурационные строки открытого движка, а не исходный код сторонних оболочек. Вся оболочка (WinForms-интерфейс, менеджер процессов, проверки HTTPS, логика автоподбора, сохранение состояния, сборка) написана для этого проекта.

## z2k-warpd (Windows-порт) и WARP

- **necronicle/z2k**, ветка `z2k-enhanced`, исходники `z2k-warpd`: https://github.com/necronicle/z2k
- Copyright (c) 2026 Necronicle. Лицензия MIT — `tunnels/warp/LICENSE.z2k.txt`.
- В `tunnels/warp/z2k-warpd.exe` собран Windows amd64-порт: движок регистрации Cloudflare, WireGuard UDP, MASQUE-h2, лестница транспортов и health-мониторинг взяты из z2k-warpd. Наши добавления — `tunnels/warp-src/main.go`, `winroute.go` (Windows-обвязка, маршруты, Wintun, остановка по stop-файлу) и замена `flock` на `LockFileEx` в `internal/engine/lock.go`. Изменения и ограничения перечислены в `tunnels/warp-src/README.md`. Исходник доступен в архиве и по адресу проекта; изменённые файлы z2k остаются под MIT.
- В `engine/zapret2auto/z2k-fooling-ext.lua` включён z2k-модуль dynamic TTL (`z2k_dynamic_ttl`); в `engine/zapret2auto/lists/rkn-domains.txt` — список `files/lists/extra_strats/TCP/RKN/List.txt` из z2k (125 439 строк, снимок 2026-12-22); в `engine/zapret2auto/lists/telegram-ips.txt` — `files/lists/telegram_ips.txt` из z2k. Эти файлы распространяются под MIT-лицензией z2k (Copyright (c) 2026 Necronicle; списки собраны из открытых источников сообщества).
- В `src/AutoModeCatalog.cs` и `src/StrategyCatalog.cs` мы самостоятельно адаптировали идею z2k: winws2-профиль `--hostlist-auto` как последний детектор, подключение RKN-списка к DPI-профилям, добавление `fool=z2k_dynamic_ttl` к стратегиям без явного TTL и маршрутизация автохостлиста/проб через split-WARP. Наша обвязка лицензирована PolyForm Noncommercial License 1.0.0 (см. корневой `LICENSE`), это не копия shell/panel-кода z2k; сторонние файлы z2k остаются под MIT.
- В составе `z2k-warpd` используются (через Go-модули) `golang.zx2c4.com/wireguard` (MIT; копия с двумя патчами памяти от z2k, `third_party/wireguard`), `golang.zx2c4.com/wintun` (MIT), `golang.org/x/crypto`, `golang.org/x/net`, `golang.org/x/sys`, `golang.org/x/text` (BSD-3-Clause). Тексты лицензий соответствующих модулей лежат в `tunnels/warp/licenses/` и в исходном архиве.
- **Wintun 0.14.1** — `tunnels/warp/wintun.dll`, официальная подписанная 64-битная DLL от WireGuard LLC, https://www.wintun.net/. Распространяется по лицензии из архива Wintun; текст — `tunnels/warp/LICENSE.wintun.txt`. DLL не изменялась (SHA-256 `e5da8447dc2c320edc0fc52fa01885c103de8c118481f683643cacc3220dafce`).
- Cloudflare WARP и WARP+ — товарные знаки Cloudflare, Inc. Реализация независимая, не одобрена Cloudflare и не аффилирована с ней.

## Flowseal/tg-ws-proxy v1.12.0

- Автор: Flowseal и участники проекта, https://github.com/Flowseal/tg-ws-proxy.
- Copyright (c) 2026 Flowseal. Лицензия MIT — `tunnels/tgws/LICENSE.tgws.txt`.
- `tunnels/tgws/TgWsProxy.exe` — неизменённый официальный asset `TgWsProxy_windows.exe` релиза v1.12.0; SHA-256 `859575ced24c65fadfa189bef8c75611f3f0a149633e553320434625fa84d67a`, совпадает с digest GitHub API. Для Windows 7/8 используется другой официальный asset — `TgWsProxy_windows_7_64bit.exe` v1.12.0 (`tunnels/tgws/TgWsProxy_win7.exe`, SHA-256 `da923b8834e51304cdf70d4bd34da6f6ffad0ed8dfab500c9b3489b42bc55b4a`, также сверен с digest GitHub API). Оба запускаются в портативном режиме и используются только как локальный MTProto-прокси для Telegram Desktop.

## Платформа и инструменты

- .NET Framework 4.8, WinForms, `System.Net.Http`, `System.Web.Extensions` (JavaScriptSerializer для JSON GitHub API, статуса WARP и конфига TgWsProxy), `System.IO.Compression` и `System.ServiceProcess` — компоненты Microsoft Windows/.NET Framework, распространяются по лицензии Microsoft для соответствующей платформы. В поставку входит только скомпилированный нами EXE, системные библиотеки не копируются.
- WinDivert — компонент в составе официального релиза zapret2; его файлы распространяются вместе с zapret2 по MIT-лицензии (см. текст лицензии zapret2).
- Шрифты интерфейса: Segoe UI, Consolas (системные шрифты Windows).
- Иконка приложения нарисована генератором из `assets/make_icon.py` с использованием Pillow; в релиз входит только готовый файл значка.

## Оговорка

Zapret2 Auto — независимый проект. Он не связан с авторами zapret2, Asterlike/zapret2UI, Flowseal/zapret-discord-youtube, Necronicle/z2k, WireGuard LLC или правообладателями упомянутых сервисов. Названия сервисов и товарные знаки принадлежат их владельцам. Использование программы для обхода сетевых ограничений остаётся ответственностью пользователя и должно соответствовать применимому законодательству.
