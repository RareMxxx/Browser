# L1 Browser 1.5.0

[Русский](#работа-в-браузере) · [English](#using-l1-browser) · [Клавиши / Shortcuts](#клавиши--shortcuts) · [Изменения / Changelog](CHANGELOG.md)

## Работа в браузере

В новом профиле и в каждой новой **рабочей вкладке** открывается одна страница. Нужны несколько страниц рядом? Выберите сетку в меню раскладок. Сохранённые раскладки остаются на месте. В каждой **панели** можно открыть несколько вкладок с независимой навигацией.

### Запуск

Нужны Windows x64 и Microsoft Edge WebView2 Runtime. В сборку входит .NET. В [GitHub Releases](https://github.com/RareMxxx/Browser/releases) публикуются три варианта и файл контрольных сумм `SHA256SUMS.txt`.

- `L1Browser-x64.msi` устанавливает браузер для текущего пользователя и добавляет ярлык в меню «Пуск».
- `L1Browser.exe` можно запустить без установки.
- `L1Browser-portable-x64.zip` распакуйте в доступную для записи папку. Оставьте `portable.flag` рядом с `L1Browser.exe`. При запуске браузер создаст там папку `Data`.

### Подсказки и блокнот

Введите адрес сайта, `localhost:8080` или поисковый запрос на новой странице либо в адресной строке. В списке появятся локальные варианты из истории, закладок, прошлых запросов и списка известных сайтов. Выберите вариант клавишами ↑ и ↓. **Enter** открывает его, **Tab** дополняет ввод, **Esc** закрывает список.

**Подсказки поиска Google** по умолчанию выключены. Их можно включить прямо в списке или в разделе **Настройки → Интерфейс**. Тогда Google будет получать текст запроса по мере ввода.

Кнопка «Блокнот» в шапке и `Ctrl+Alt+N` сворачивают блокнот и возвращают ту же заметку. Выберите «В панель», чтобы открыть её в сетке рядом с сайтом. Блокнот можно вернуть в отдельное окно. По умолчанию оно поверх остальных окон, но его можно открепить.

В дереве можно создавать папки и страницы, а поиск помогает найти нужную запись. Изменения сохраняются автоматически. Чтобы вставить готовый ответ в любой чат, откройте страницу с шаблоном и нажмите **Копировать** в блокноте.

Блокнот хранится локально в `notebook.json` рядом с `session.json`. Заметки не синхронизируются. Не храните в них пароли.

### Проверка орфографии

В Блокноте щёлкните левой кнопкой мыши по подчёркнутому слову и выберите замену. `Esc` закрывает подсказки, `Ctrl+Z` отменяет замену. Проверка выполняется локально и зависит от установленных словарей Windows для русского и английского языков (`ru-RU`, `en-US`).

На сайтах подсказки по левому щелчку работают экспериментально. Щёлкните по слову в обычном поле `textarea` или `input type="text"` основного документа. Нужны поддержка со стороны WebView2 и разрешённая в поле проверка орфографии. Встроенные фреймы и сложные редакторы не поддерживаются. Подчёркивание доступно не на всех сайтах.

### Панели и вкладки

- **Сетка** на 1, 2, 3, 4 или 6 панелей скрывает лишние страницы при уменьшении. Перетаскивайте границы для изменения размеров. Двойной щелчок выравнивает панели.
- **Сохранить раскладку…** запоминает геометрию и блокировку размеров. **Сохранить набор с сайтами…** сохраняет ещё адреса, вложенные вкладки, профили и настройки панелей. Откройте набор из меню сетки в новой рабочей вкладке.
- **Синхронная прокрутка** в меню сетки связывает вертикальную прокрутку документов по процентам. Вложенные области сайта прокручиваются отдельно.
- **Перетаскивайте панели** за шесть точек слева от адреса или надпись «Страница». Двойной щелчок разворачивает панель. В меню `…` вынесите её в отдельное окно. Закройте окно для возврата в сетку.
- **Плюс в панели**, Ctrl+щелчок и ссылки на новое окно открывают вложенную вкладку. Для выбора другой панели щёлкните ссылку правой кнопкой. Блокировка автоматических всплывающих окон может мешать входу на некоторые сайты.
- **Перенос вкладки.** Потяните её за название. Перетащите на другую полосу вкладок, прямо на страницу в соседней панели или за границу окна. Подсветка показывает место вставки. На развёрнутом экране можно потянуть вкладку вниз на её же страницу. Esc отменяет перенос.
- **Вернуть в сетку** перенесёт все вкладки из отдельного окна обратно. Крестик окна отдельных вкладок закрывает их. Крестик отделённой целой панели возвращает панель в сетку. При переносе живой вкладки сохраняются профиль и открытая страница. Звук и масштаб задаёт принимающая панель.
- **Скрыть URL** и **Показать URL** управляют адресными строками. В узком окне и при автоскрытии ищите **URL**. Вкладки остаются видимыми. В отдельном окне есть собственный переключатель. Клавиши — `Ctrl+Shift+L`.
- **Булавка** закрепляет стартовый адрес. Для разных аккаунтов задайте профили в меню панели до входа. Смена профиля перезагружает связанные с ним страницы.
- В меню панели откройте **Автообновление…** и задайте интервал от 15 секунд до 30 минут. **Первичный адрес** возвращает вкладку на сохранённый URL. Его можно отредактировать или нажать **Взять текущий адрес**. **Текущий адрес** учитывает переходы, редиректы и смену URL внутри сайта. Таймер открывает страницу через GET и не повторяет отправку формы. Под страницей видны режим, отсчёт и пауза. У каждой вкладки свой таймер, в том числе в фоне.
- **Снимок всей страницы** сохраняет PNG. Длинные страницы могут уменьшаться. **Перевести на русский** передаёт URL публичной страницы в Google Translate после подтверждения.

### ИИ-ассистент

1. Откройте **ИИ** (`Ctrl+Alt+I`) и нажмите шестерёнку. Выберите OpenAI, DeepSeek или свой сервис. Укажите модель, формат API и личный ключ. Кнопка проверки отправит короткий тестовый запрос. Провайдер может списать плату.
2. У OpenAI доступны Responses и Chat Completions. Для совместимого сервиса укажите полный HTTPS-адрес с окончанием `/responses` или `/chat/completions`. При смене адреса ключ вводится заново. Лимит ответа, режим рассуждения и параметры генерации зависят от модели.
3. Для обычного чата напишите вопрос и нажмите **Отправить**. Для анализа выберите панель, затем **Страница** (до 50 000 знаков основного документа), **Выделение** (выделенный текст основного документа) или **Область** (`Ctrl+Alt+S`). Для снимков включите **Модель поддерживает изображения**. Обведите фрагмент, нажмите Enter и проверьте предпросмотр. Esc отменяет выделение.
4. Клавиша `Enter` отправляет вопрос, а `Shift+Enter` добавляет строку. Markdown оформляется по мере поступления ответа. Поток можно остановить, вопрос повторить, ответ и фрагменты кода скопировать. Переключайтесь между диалогами через список. Плюс создаёт новый диалог, корзина удаляет текущий. Автопрокрутку можно отключить.

Нажмите **Открепить панель в отдельное окно**, чтобы вынести текущий чат из браузера. **Поверх всех окон** переключает закрепление окна ИИ. **В панель** возвращает чат в браузер.

Провайдер получает вопрос, выбранное вложение и контекст диалога, включая прошлые вложения. Проверьте снимок на личные данные. Для отдельной темы создайте новый диалог. Контекст ограничен последними 24 успешными парами, объёмом текста и снимков. Материал страницы передаётся как недоверенные данные. Ассистент не может нажимать кнопки или управлять сайтами.

По умолчанию разговоры доступны до выхода. **История на ПК** сохраняет диалоги вместе с вложениями под защитой Windows DPAPI. Сохранение API-ключа включается отдельно. Обе записи исключены из экспорта сеанса.

### Управление и данные

- **Щит** включает фильтр рекламных доменов. По умолчанию он выключен. Для исключения выберите «Разрешить рекламу на сайте» в меню панели и обновите страницу. Фильтр пропускает часть рекламы.
- **Верхнее меню** `…` открывает закладки, историю, загрузки текущего сеанса и расширения. Для импорта закладок подходят экспорт HTML и файл `Bookmarks` Chrome или Edge. Расширения WebView2 загружаются из папки с `manifest.json` для выбранного профиля. Оставьте папку на месте.
- **Память панелей** показывает память процессов отрисовки WebView2. Общие процессы учитываются в сумме один раз. Через две минуты скрытые страницы без звука могут перейти в спящий режим. Эту функцию можно выключить.
- **Настройки** позволяют выбрать толщину разделителей от 1 до 16, переназначить сочетания клавиш и переключать рабочие вкладки боковыми кнопками мыши. При автоскрытии подведите мышь к верхнему краю окна для возврата интерфейса.

После перезапуска браузер загружает страницы заново и пытается восстановить прокрутку. Несохранённый ввод и история переходов отдельных вкладок не восстанавливаются.

Обычная версия хранит профиль отдельно от EXE в `%LOCALAPPDATA%\L1Browser`. Если рядом с EXE лежит `portable.flag`, браузер использует соседнюю папку `Data`. Переменная `L1BROWSER_DATA` имеет приоритет в обоих режимах. В `session.json` хранится сеанс, в `library.json` — общие закладки и 500 последних уникальных адресов. JSON содержит полные адреса в открытом виде.

В «Настройках» → «Резервная копия» можно экспортировать сеанс в JSON. Восстановление добавляет вкладки к открытым и заменяет наборы, раскладки и настройки. В копию не входят библиотека, файлы cookie, пароли и токен GitHub.

### Обновления

В **Настройки → Обновления** видны версии, дата релиза, время проверки и список изменений. Нажмите **Проверить сейчас** или включите проверку при запуске. Индикатор рядом с меню открывает этот же раздел. Публичные стабильные релизы доступны без токена. Для закрытого доступа можно отдельно сохранить токен чтения GitHub через Windows DPAPI.

Браузер сверяет размер, SHA-256 и версию пакета. Для EXE и Portable до выхода доступна кнопка **Вернуть предыдущую версию**. После выхода резервный файл `.bak` остаётся рядом с EXE. Для ручного восстановления закройте браузер и замените EXE проверенной копией. MSI устанавливается через Windows Installer.

**Переход с 1.3.1.** В старой версии проверка требует токен. Для первого обновления без него [скачайте релиз](https://github.com/RareMxxx/Browser/releases/latest), закройте браузер и запустите MSI либо замените EXE. В Portable сохраните `Data` и `portable.flag`.

## Using L1 Browser

New profiles and new **workspace tabs** start with one page. To see several pages side by side, pick a grid from the layout menu. Your saved layouts stay available. Each **pane** can hold multiple tabs with independent navigation histories.

### Getting started

Windows x64 and Microsoft Edge WebView2 Runtime are required. The build includes .NET. [GitHub Releases](https://github.com/RareMxxx/Browser/releases) contains three packages and `SHA256SUMS.txt`.

- `L1Browser-x64.msi` installs for the current user and adds a Start menu shortcut.
- `L1Browser.exe` runs without installation.
- Extract `L1Browser-portable-x64.zip` to a writable folder. Keep `portable.flag` beside `L1Browser.exe`. The app creates a local `Data` folder on launch.

### Suggestions and notebook

Type a URL, a local address such as `localhost:8080`, or a search query on a new page or in the address bar. Local suggestions come from your history, bookmarks, past searches and a list of popular sites. Use ↑ and ↓ to select a suggestion. **Enter** opens it, **Tab** completes your input, and **Esc** closes the list.

**Google search suggestions** are off by default. You can turn them on in the list or under **Settings → Interface**. When enabled, Google receives your search text as you type.

Use the **Notebook** button in the header or `Ctrl+Alt+N` to minimize the notebook or return to the same note. Choose **В панель** to place it beside a website in the grid. You can move it back to a separate window. The window stays on top until you unpin it.

Organize pages in a folder tree and search your notes. Changes save automatically. To reuse a saved reply, open its page, click **Copy** in the notebook and paste the template into any chat.

The notebook lives in `notebook.json` next to `session.json` on this device. Notes don’t sync. Keep passwords out of the notebook.

### Spell checking

In the notebook, left-click an underlined word and choose a replacement. Press `Esc` to dismiss suggestions or `Ctrl+Z` to undo a replacement. Spell checking runs locally using the installed Windows dictionaries for Russian and English (`ru-RU`, `en-US`).

On websites, left-click suggestions are experimental. Click a word in a plain `textarea` or `input type="text"` in the top-level document. This requires WebView2 support and spell checking enabled for that field. Embedded frames and rich text editors are unsupported. Underlining varies by site.

### Panes and tabs

- Use the **grid menu** to select 1, 2, 3, 4 or 6 panes. Smaller layouts hide extra pages until you switch back. Drag dividers to resize, double-click to equalize, or lock the proportions.
- **Save layout** stores geometry and locking. **Save set with sites** also stores URLs, nested tabs, profile selections and pane settings. Open a saved set in a new workspace tab from the grid menu.
- **Synchronized scrolling** matches the vertical scroll percentage across visible documents. Nested scroll areas on a page remain independent.
- Drag the dotted handle or the empty pane title to swap panes. Double-click to expand or restore. Use the pane menu `…` to detach a pane and close its window to return it to the grid.
- Click **+** inside a pane to add a tab. Ctrl+click and links targeting a new window open inside the same pane. Right-click a link to choose a different pane. Automatic popups are blocked, which may affect sign-in.
- Drag a tab title to reorder it, move it to another pane or window, or tear it off outside the browser. The highlighted gap shows the insertion point. On a maximized screen, drag down over the same page. Press Esc to cancel.
- **Вернуть в сетку** returns all tabs in a separate window. Closing a tab window closes its tabs. Closing a detached pane returns it to the grid. A transferred tab retains its browser profile and live page. Mute and zoom follow the destination pane.
- Use **Скрыть URL**, **Показать URL** or the compact **URL** button to toggle the address bars without hiding tabs. Detached windows have their own switch. The shortcut is `Ctrl+Shift+L`.
- Pin a startup URL. Choose separate profiles before signing into different accounts. Switching profiles reloads affected pages.
- In the pane menu, open **Автообновление…** and choose an interval from 15 seconds to 30 minutes. Primary mode returns to the saved URL. Edit it or use the current URL as the new primary. Current mode follows links, redirects and SPA URL changes. Timed navigation uses GET to avoid resubmitting forms. A countdown and pause button appear under the page. Timers run independently, including in the background.
- Save a full-page PNG from the pane menu. Very long pages may be scaled down. Translating a page to Russian sends its URL to Google Translate after confirmation.

### AI assistant

1. Open **ИИ** (`Ctrl+Alt+I`) and click the gear. Select OpenAI, DeepSeek or a compatible service. Enter your model, API format and personal key. The connection test sends a short request. Provider charges may apply.
2. Choose Responses or Chat Completions for OpenAI. Custom HTTPS endpoints must end in `/responses` or `/chat/completions`. A new address requires a fresh key entry. Output limits, reasoning and generation settings depend on model support.
3. Ask a question directly or attach **Страница** (up to 50,000 characters), **Выделение** (selected text from the main document) or **Область** (`Ctrl+Alt+S`). Enable image support for screenshots. Draw a rectangle, press Enter and review the crop. Esc cancels.
4. Press `Enter` to send or `Shift+Enter` for a new line. Markdown renders as the answer streams in. Stop generation, retry a question, copy answers or code, or disable auto-scroll. Use the conversation list to switch chats, the plus button to start one and the trash icon to delete one.

Choose **Открепить панель в отдельное окно** to move the current chat into a separate window. Toggle **Поверх всех окон** to keep it on top. Choose **В панель** to dock it again.

The provider receives your question, the selected attachment and recent conversation history, including previous attachments. Check for private details before sending. Start a new conversation for an unrelated topic. Context includes at most 24 completed exchanges, subject to text and image size limits. Page contents are untrusted input. The assistant has no site controls.

Chats last until exit by default. **История на ПК** stores chats and attachments with Windows DPAPI. Saving the API key is a separate choice. Session exports exclude both.

### Controls and data

- The **shield** toggles the ad domain filter, off by default. Allow an individual host from the pane menu and reload the page. The filter leaves page markup intact and may miss ads.
- The **top menu** `…` opens bookmarks, history, current downloads and extensions. Import bookmarks from an HTML export or a Chrome or Edge `Bookmarks` file. Install compatible unpacked extensions for a profile from a folder containing `manifest.json`. Keep that folder in place.
- **Pane memory** shows WebView2 renderer memory and counts shared processes once in the total. Hidden silent pages may suspend after two minutes. You can turn sleep off.
- **Settings** include divider thickness from 1 to 16, keyboard remapping and optional workspace switching with the mouse side buttons. Move the pointer to the top edge to reveal hidden controls.

After restart, pages reload and the browser attempts to restore their scroll positions. Unsaved input and per-tab navigation histories do not persist.

The standard app keeps its profile separate from the EXE in `%LOCALAPPDATA%\L1Browser`. With `portable.flag` beside the EXE, the browser uses the adjacent `Data` folder. `L1BROWSER_DATA` overrides either location. Sessions go in `session.json`, shared bookmarks and the latest 500 distinct history URLs in `library.json`. JSON files contain full URLs in plain text.

Use **Settings → Backup** to export a session as JSON. Importing adds tabs to the open ones and replaces saved sets, layouts and settings. Exports exclude the library, cookies, passwords and GitHub token.

### Updates

**Settings → Updates** shows installed and latest versions, release and check dates and release notes. Check manually or enable startup checks. The update indicator near the menu opens this section. Stable public releases require no token. An optional GitHub read token can be stored with Windows DPAPI for private access.

The browser checks file size, SHA-256 and version. EXE and Portable users can roll back before exit. A `.bak` remains beside the executable for manual recovery with the browser closed. MSI uses Windows Installer.

**Upgrading from 1.3.1.** Its built-in checker still requires a token. For the first token-free upgrade, [download the release](https://github.com/RareMxxx/Browser/releases/latest), close the browser, then run the MSI or replace the EXE. Preserve `Data` and `portable.flag` in Portable.

## Клавиши / Shortcuts

Сочетания по умолчанию / Default bindings

| Клавиши / Keys | Действие | Action |
|---|---|---|
| Ctrl+Alt+T / Ctrl+Alt+W | Создать или закрыть вкладку в панели | New or close tab in pane |
| Ctrl+Alt+← / Ctrl+Alt+→ | Предыдущая или следующая вкладка в панели | Previous or next tab in pane |
| Ctrl+T / Ctrl+W / Ctrl+Shift+T | Создать, закрыть или вернуть рабочую вкладку | New, close or reopen workspace tab |
| Ctrl+Tab / Ctrl+Shift+Tab | Следующая или предыдущая рабочая вкладка | Next or previous workspace tab |
| Ctrl+Shift+L | Скрыть или вернуть адреса | Toggle address bars |
| Ctrl+Shift+A | Автоскрытие интерфейса | Toggle auto-hide |
| Ctrl+L / Alt+1…6 | Адрес активной или указанной панели | Edit active or numbered address |
| Ctrl+Enter | Развернуть панель или вернуть сетку | Expand or restore a pane |
| Ctrl+Shift+P | Закрепить стартовый адрес | Toggle startup pin |
| Ctrl+Shift+M | Выключить или вернуть звук | Toggle mute |
| Ctrl+Plus / Minus / 0 | Увеличить, уменьшить, сбросить масштаб | Zoom in, out or reset |
| F5 / Ctrl+R | Обновить страницу | Reload |
| Ctrl+Shift+S | Снимок всей страницы в PNG | Full-page PNG screenshot |
| Ctrl+Alt+I | Открыть или закрыть панель ИИ | Toggle AI analysis |
| Ctrl+Alt+N | Свернуть блокнот или вернуться к той же заметке | Minimize the notebook or return to the same note |
| Ctrl+Alt+S | Выделить область для ИИ | Select an area for analysis |
| Enter, Ctrl+Enter | Отправить вопрос в чате ИИ | Send a question in AI chat |
| Shift+Enter | Новая строка в чате ИИ | New line in AI chat |
| Ctrl+D / Ctrl+Shift+O | Переключить закладку или открыть список | Toggle bookmark or show bookmarks |
| Ctrl+H / Ctrl+J | История или загрузки | History or downloads |
| Ctrl+, | Настройки | Settings |
| Alt+F | Главное меню | Main menu |
| F11 / Esc | Полный экран или выход | Toggle or exit full screen |

## Сборка и тесты / Build and test

Windows x64 · .NET 10 SDK · Microsoft Edge WebView2 Runtime

```powershell
dotnet run --project tests/SessionTests -c Release
dotnet run --project tests/AnalysisTests -c Release
dotnet run --project tests/FilterTests -c Release
dotnet run --project tests/SuggestionTests -c Release
dotnet run --project tests/NotebookTests -c Release
dotnet run --project tests/LibraryTests -c Release
dotnet run --project tests/AnalysisMarkdownTests -c Release
dotnet run --project tests/AnalysisPanelTests -c Release
dotnet run --project tests/UpdateTests -c Release
dotnet run --project tests/UpdateTests -c Release -- --ui
dotnet run --project tests/TabTests -c Release -- --gestures
dotnet run --project tests/WindowTests -c Release -- --all
dotnet run --project tests/WindowTests -c Release -- --stress
.\tests\RefreshTests\Run.ps1
$version = ([xml](Get-Content -Raw L1Browser.csproj)).Project.PropertyGroup.Version
$stage = "D:\Codex-Work\L1Browser\Build\$version\candidate"
dotnet publish L1Browser.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -o $stage
```

Тестовые пакеты в `$stage` / Test packages in `$stage`

```powershell
dotnet tool install wix --version 5.0.2 --tool-path .tools\wix
.\packaging\Package.ps1 -Exe "$stage\L1Browser.exe" -Output $stage
.\tests\VerifyDistribution.ps1 -Output $stage
```

### Ярлык после приёмки / Desktop shortcut after acceptance

После каждого подтверждённого стабильного выпуска обновите на этом ПК один ярлык `L1 Browser.lnk`. До приёмки держите новые сборки отдельно от рабочего EXE. Для команд ниже поместите проверенный EXE в `dist\L1Browser.exe`, а контрольные суммы того же выпуска в `dist\packages\SHA256SUMS.txt`. Сохраните работающую копию до закрытия браузера. Выполняйте этот шаг локально под учётной записью пользователя.

After accepting each stable release, update the same `L1 Browser.lnk` on this PC. Stage candidates separately. Once the browser is closed, place the verified EXE at `dist\L1Browser.exe` and the matching release manifest at `dist\packages\SHA256SUMS.txt`. Run these commands locally as the desktop user.

```powershell
.\packaging\Set-DesktopShortcut.ps1
.\packaging\Set-DesktopShortcut.ps1 -VerifyOnly
```

Скрипт сверяет SHA-256, прямой путь к EXE и рабочую папку. Для другого постоянного расположения укажите `-Exe` и `-Manifest` в обеих командах.

The script checks SHA-256, the direct EXE target and the working directory. For a different permanent location, pass `-Exe` and `-Manifest` to both commands.

[Фон начального экрана / Start page artwork](Assets/Scenes.md)

Шрифт интерфейса / UI font — Roboto ([SIL Open Font License 1.1](Assets/Fonts/OFL.txt)).
