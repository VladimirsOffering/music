# Волна — локальное музыкальное веб-приложение

«Волна» — прослушивание свободной музыки из **Internet Archive** и **YouTube** с персональным радио-потоком, который подстраивается под лайки и дизлайки. Работает на одном ПК и в локальной сети; аккаунтов и API-ключей не требует — у каждого браузера свой анонимный профиль.

## Возможности

- **Радио** — бесконечная лента чанками по 10 треков, история до 500 записей («Сбросить повторы» очищает её и буфер кандидатов). Показываются до 9 готовых следующих треков; клик переключает на них без сброса очереди. Ползунок «Лайкнутые — Новые» (по умолчанию 60% новых) применяется к новым трекам. «Новый поток» перезапускает сессию, очищает буфер кандидатов и запускает новую подборку.
- **Рекомендации** — буфер из 100 кандидатов: алгоритм (популярность, жанры, теги, артисты, обратная связь) + поисковые запросы от локального `opencode`. Кандидат ищется в Internet Archive (точное совпадение), иначе на YouTube; не найден — пропускается.
- **Пожелания для ИИ** — поле на странице радио (до 300 символов), хранится в профиле; при сохранении сбрасывается буфер кандидатов и запускается новая генерация `opencode`, активная очередь при этом не прерывается.
- **Расход opencode** — счётчик токенов за сессию в верхней панели (сбрасывается при обновлении страницы).
- **Жанры** — 15 фиксированных: Electronic, Rock, Pop, Hip-Hop, R&B / Soul, Jazz, Classical, Folk / Acoustic, Ambient, Metal, Reggae, Latin, Blues, Soundtrack, Русское.
- **Источники** — Internet Archive и/или YouTube; выбор запоминается в браузере.
- **Лайк / дизлайк** — в плеере, радио и списках. Дизлайк скрывает трек везде (вернуть можно в «Скрытых») и переключает на следующий.
- **Поиск** — по выбранным источникам; резервное добавление YouTube-видео по ссылке.
- **Импорт из Яндекс Музыки** — публичный плейлист превращается в список понравившихся YouTube-треков.
- **Плеер** — нижняя панель, перемотка, громкость, автопереход; очередь и позиция переживают перезагрузку. Чанк предзагружается (скрытые YouTube IFrame + `Audio` IA), автопереход с кроссфейдом 0.8 с. Чекбокс «Показывать видео» показывает клип в карточке радио.
- **Оформление** — русский интерфейс, тёмная тема.

## Требования

- Windows 10/11 (`start.bat`) или Linux (`start.sh`; ручной запуск возможен на любой ОС)
- .NET SDK 9, Node.js 20+ и npm
- Доступ к `archive.org` и `youtube.com`

## Запуск

Все настройки — в `backend/MusicApp.Api/appsettings.json`: адрес и порт сервера (`Server:Host`, `Server:Port`, `Server:LanIp`), путь к БД, прокси YouTube, путь к `opencode`, таймауты, лимиты и параметры рекомендаций. Локальные переопределения храните в `backend/MusicApp.Api/appsettings.Local.json` (файл в `.gitignore`, создаётся/заполняется локально); backend, скрипты и Vite читают его автоматически. Стандартные переменные окружения .NET (`ASPNETCORE_URLS`, `Recommendation__OpencodeEnabled`, `YouTube__ProxyUrl` и т. п.) имеют приоритет.

**Windows:** дважды щёлкните `start.bat` — он проверит зависимости, соберёт frontend, запустит backend в окне **Volna Backend** на адресе из `Server:Host`/`Server:Port` (отдаёт React и API) и откроет браузер. Окно не закрывайте; остановка — закрыть окно или `stop.bat`. Повторный запуск не поднимает второй сервер.

**Linux (демон):**

```bash
chmod +x start.sh stop.sh status.sh
./start.sh        # установка зависимостей и настройка
./status.sh
./stop.sh
```

`start.sh` сам ставит недостающие зависимости (.NET SDK 9 в `~/.dotnet`, Node.js 20+ в `~/.local/volna-node`, пакеты через системный менеджер) и запускает backend через `nohup`. При первом запуске (или `--reconfigure`) спрашивает порт (по умолчанию из `Server:Port`), адрес, путь к `opencode` и включение ИИ-подсказок; ответы — в `.env`. Порт: `VOLNA_PORT=… ./start.sh`, прокси: `YouTube__ProxyUrl`. Лог/PID — в `backend/MusicApp.Api/storage/`. `opencode` ищется в `PATH` и `~/.opencode/bin`, `~/.local/bin`, или задаётся `OPENCODE_PATH` / `Recommendation:OpencodePath`. Для LAN откройте порт из `Server:Port`: `sudo ufw allow from 192.168.0.0/16 to any port <PORT> proto tcp`.

**Вручную:**

```powershell
cd frontend
npm.cmd install
npm.cmd run build
cd ..
dotnet run --project backend\MusicApp.Api\MusicApp.Api.csproj
```

Откройте `http://localhost:<PORT>` (порт из `Server:Port`). Для разработки frontend: `npm.cmd run dev -- --host 127.0.0.1` (Vite использует `Frontend:DevPort` и проксирует `/api` на адрес из `Server:Host`/`Server:Port`). В PowerShell используется `npm.cmd`.

## Сеть и профили

- С другого устройства откройте `http://<IP>:<PORT>` (порт из `Server:Port`); один раз запустите `allow-lan.bat` от администратора, чтобы открыть этот порт в файрволе для локальной подсети. IP для подсказки берётся из `Server:LanIp`.
- Только для доверенной сети: логина и HTTPS нет, не публикуйте порт в интернет.
- **Профили:** сервер выдаёт HttpOnly-cookie `volna_profile` и создаёт пользователя. У каждого свои лайки, скрытые, радио, очередь, буфер и импорт; каталог и кэш общие. `localhost` без cookie получает профиль `Users.Id = 1`. Для API — заголовок `X-Profile-Id: <ключ>` (приоритет над cookie).
- SQLite в режиме WAL; достаточно для небольшого числа пользователей.

## Проверка

```powershell
dotnet test MusicApp.sln
```

```powershell
cd frontend
npm.cmd run build
npm.cmd run lint
```

## Структура

```text
backend/MusicApp.Api/
  Configuration/    чтение настроек
  Catalog/ Contracts/ Data/ Domain/ Endpoints/ Recommendations/ Services/ Sources/
  appsettings.json  основной конфиг (appsettings.Local.json — локальные переопределения)
  storage/          music.db (создаётся автоматически)
backend/MusicApp.Api.Tests/
frontend/src/       api/ components/ hooks/ lib/ pages/ player/ store/
```

## Как работает backend

- **БД:** SQLite + EF Core, миграции при старте (`Database:Path`, по умолчанию `backend/MusicApp.Api/storage/music.db`).
- **Каталог:** кэш в БД; TTL подборок IA — 24 ч, YouTube — 12 ч (после ошибки — 5 мин). Поиск — живые запросы.
- **Радио:** чанки по 10; буфер 100 кандидатов. Алгоритм: популярность (главный вес), жанры, теги, артисты, обратная связь, квота на русскоязычные треки, ~20% исследования; `opencode` в фоне предлагает до 10 поисковых запросов, код разворачивает их в треки. Настройки: `Recommendation:OpencodeEnabled`, `Recommendation:OpencodeTimeoutSeconds`.
- **Internet Archive:** Advanced Search по `netlabels` и `audio_music`, приоритет MP3; фильтры подкастов/речи, длительность 45 с – 20 мин, дедупликация.
- **YouTube:** поиск без API-ключа через `ytInitialData`; на Windows — через headless Edge (CDP), иначе прямой HTTP (`YouTube:ProxyUrl`). Кириллица даёт тег `russian`. Встраиваемость проверяется через oEmbed (кэш 24 ч); воспроизведение — YouTube IFrame Player API.
- **Импорт Яндекс Музыки:** публичный API `api.music.yandex.net` + поиск треков на YouTube; ~1–2 минуты на 140 треков.

## API

| Метод | Путь | Назначение |
|---|---|---|
| GET | `/api/health` | Проверка сервера |
| GET | `/api/meta` | Жанры и источники |
| GET | `/api/catalog?genre=&sources=&limit=&offset=` | Треки жанра |
| GET | `/api/search?q=&sources=` | Поиск |
| PUT | `/api/tracks/{id}/feedback` | `{ "value": "like" \| "dislike" \| "none" }` |
| GET | `/api/library/likes` | Понравившиеся |
| GET | `/api/library/hidden` | Скрытые |
| POST | `/api/radio/reset-history` | Сбросить историю выданных треков |
| POST | `/api/radio/sessions` | `{ "sources": [...], "newShare": 0.6 }` — запуск радио |
| POST | `/api/radio/sessions/{id}/refill` | Следующая порция треков |
| GET | `/api/opencode/usage` | Расход токенов opencode |
| GET/PUT | `/api/opencode/prompt` | Пожелания для ИИ (до 300 символов) |
| POST | `/api/tracks/{id}/unplayable` | Пометить трек недоступным |
| POST | `/api/youtube/resolve` | Добавить YouTube-видео по ссылке |
| POST | `/api/import/yandex` | Импорт плейлиста Яндекс Музыки |

`sources`: `internetArchive`, `youtube`; по умолчанию оба.

## Ограничения

- **YouTube без ключа:** парсинг неофициальный и может ломаться при изменении разметки или CAPTCHA; резерв — добавление по ссылке или прокси.
- **Предзагрузка:** до 11 скрытых YouTube IFrame и до 9 аудио IA — заметный расход памяти и трафика.
- **Скрытый YouTube-плеер:** воспроизведение только звука может быть нестабильным; невстраиваемые видео пропускаются.
- **Проверка:** Internet Archive проверен end-to-end; живой сценарий YouTube нужно подтвердить на вашем подключении.
- **opencode:** локальный процесс, только предлагает поисковые запросы; при недоступности или таймауте 90 с рекомендации работают на алгоритме.

## Сброс данных

Остановите приложение и удалите `backend/MusicApp.Api/storage/music.db` (и `music.db-wal`, `music.db-shm`). При следующем запуске база создастся заново.
