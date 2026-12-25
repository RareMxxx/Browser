# L1 Browser 1.1

[Русский](#работа-в-браузере) · [English](#using-l1-browser)

## Работа в браузере

В одной вкладке можно открыть 1, 2, 3, 4 или 6 страниц. Новая вкладка начинается с четырёх панелей. Введите адрес сайта, локального сервера или запрос для поиска в Google. Для запуска под Windows x64 нужны `L1Browser.exe` и Microsoft Edge WebView2 Runtime. В готовую сборку входит .NET.

- **Сетка** рядом с кнопкой «Адреса» меняет число панелей. Уменьшение их числа скрывает лишние страницы до возврата к большей сетке. Перетащите границу для изменения размеров или дважды щёлкните по ней для выравнивания. Можно закрепить размеры и сохранить раскладку под именем. Шаблон хранит геометрию и блокировку размеров, адреса остаются у вкладки.
- **Шесть точек** слева от адреса служат ручкой. Перетащите её на другую страницу для обмена панелями или дважды щёлкните, чтобы развернуть панель и вернуться обратно. В пустой панели используйте надпись «Страница».
- **Булавка** закрепляет стартовый адрес. Можно переходить по ссылкам, а при следующем запуске панель откроет закреплённый сайт. Без закрепления восстанавливается последний адрес.
- **Меню панели** `…` позволяет выбрать профиль, масштаб, звук и интервал обновления от 15 секунд до 30 минут. При смене профиля страница загрузится заново. Для разных аккаунтов выберите разные профили до входа. Одноимённые профили используют общие данные сайтов.
- **Щит** включает сетевую блокировку рекламы. По умолчанию она выключена. При включённом фильтре выберите «Разрешить рекламу на сайте» в меню панели для конкретного хоста. Обновите страницу для повторной загрузки ресурсов. Фильтр использует встроенный список доменов, не удаляет элементы разметки и не блокирует все виды рекламы.
- **Верхнее меню** `…` открывает закладки, историю, загрузки и расширения. Там же можно включить автоскрытие. Подведите мышь к верхнему краю окна для возврата интерфейса. Через две минуты скрытые панели без звука переходят в спящий режим, если WebView2 позволяет. Эту функцию можно выключить.
- **Расширения** устанавливаются из локальной папки с `manifest.json` для открытого профиля. Используйте доверенные расширения и оставляйте их папки на месте. Совместимость зависит от WebView2. Менеджер загрузок показывает текущий сеанс.

### Хранение данных

Папка `%LOCALAPPDATA%\L1Browser` содержит настройки и вкладки в `session.json`, закладки и последние 500 уникальных адресов в `library.json`, данные сайтов в `WebView2`. История и закладки общие для всех профилей. Файлы JSON содержат полные адреса в открытом виде. Для отдельного тестового экземпляра задайте другой каталог в `L1BROWSER_DATA`.

После перезапуска страницы загружаются заново. Несохранённый ввод, прокрутка и цепочка переходов не восстанавливаются. Ссылки на новое окно открываются в первой панели новой вкладки с тем же профилем. Автоматические всплывающие окна блокируются, что может помешать некоторым сценариям входа.

## Using L1 Browser

L1 Browser runs on Windows x64 with Microsoft Edge WebView2 Runtime. The published executable includes .NET. Type a URL, a local address such as `localhost:8080`, or a Google search query in any pane.

- Use the grid menu to select 1, 2, 3, 4 or 6 panes. New tabs start with four. Smaller layouts hide extra pages until you switch back. Drag dividers to resize, double-click to equalize, or lock the proportions. Named presets store layout and lock settings only.
- Drag the dotted handle or the empty pane title to swap pages. Double-click to expand or restore a pane. Pin a URL to return to it on startup. Other panes restore their last URL.
- Each pane menu controls zoom, sound, refresh intervals and profile. Pick different profiles before signing into separate accounts. Switching profiles reloads the page.
- The shield toggles a local advertising domain filter, off by default. Allow an individual host from its pane menu. Reload to re-request resources. The filter does not remove page elements or block every ad.
- The top menu opens the library and controls auto-hide and sleep. Move the pointer to the top edge to reveal controls. Hidden silent pages may suspend after two minutes. Downloads are listed for this session. To install a compatible unpacked extension, select a trusted folder with a `manifest.json` for an open profile and keep the folder in place.
- Tabs, bookmarks and the latest 500 distinct history URLs are stored as plain JSON under `%LOCALAPPDATA%\L1Browser`. History and bookmarks are shared across profiles. Set `L1BROWSER_DATA` to a separate directory for testing. Scroll position, form input and navigation stacks do not persist across restarts. User-initiated popups open in a new tab. Automatic popups are blocked, which may affect sign-in.

## Клавиши / Shortcuts

| Клавиши / Keys | Действие | Action |
|---|---|---|
| Ctrl+Shift+L | Скрыть или вернуть адреса | Toggle address bars |
| Ctrl+Shift+A | Автоскрытие интерфейса | Toggle auto-hide |
| Ctrl+L / Alt+1…6 | Адрес активной или указанной панели | Edit active or numbered address |
| Ctrl+Enter | Развернуть панель или вернуть сетку | Expand or restore a pane |
| Ctrl+Shift+P | Закрепить стартовый адрес | Toggle startup pin |
| Ctrl+Shift+M | Выключить или вернуть звук | Toggle mute |
| Ctrl+Plus / Minus / 0 | Увеличить, уменьшить, сбросить масштаб | Zoom in, out or reset |
| F5 / Ctrl+R | Обновить страницу | Reload |
| Ctrl+D / Ctrl+Shift+O | Добавить закладку или открыть список | Toggle bookmark or show bookmarks |
| Ctrl+H / Ctrl+J | История или загрузки | History or downloads |
| Alt+F | Главное меню | Main menu |
| F11 / Esc | Полный экран или выход | Toggle or exit full screen |
| Ctrl+T / Ctrl+W / Ctrl+Shift+T | Создать, закрыть или вернуть вкладку | New, close or reopen tab |
| Ctrl+Tab / Ctrl+Shift+Tab | Следующая или предыдущая вкладка | Next or previous tab |

## Сборка и тесты / Build and test

Windows x64 · .NET 10 SDK · Microsoft Edge WebView2 Runtime

```powershell
dotnet run --project tests/SessionTests -c Release
dotnet run --project tests/FilterTests -c Release
dotnet publish L1Browser.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -o dist
```

[Фон начального экрана / Start page artwork](Assets/Scenes.md)
