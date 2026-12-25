# L1 Browser 1.3.1

[Русский](#работа-в-браузере) · [English](#using-l1-browser) · [Клавиши / Shortcuts](#клавиши--shortcuts)

## Работа в браузере

Каждая **рабочая вкладка** начинается с сетки 2×2. В каждой **панели** можно открыть несколько вкладок с независимой навигацией. Введите адрес сайта, `localhost:8080` или запрос для поиска в Google.

### Запуск

Нужны Windows x64 и Microsoft Edge WebView2 Runtime. В сборку входит .NET. В [GitHub Releases](https://github.com/RareMxxx/Browser/releases) публикуются три варианта и файл контрольных сумм `SHA256SUMS.txt`.

- `L1Browser-x64.msi` устанавливает браузер для текущего пользователя и добавляет ярлык в меню «Пуск».
- `L1Browser.exe` можно запустить без установки.
- `L1Browser-portable-x64.zip` распакуйте в доступную для записи папку. Оставьте `portable.flag` рядом с `L1Browser.exe`. При запуске браузер создаст там папку `Data`.

### Панели и вкладки

- **Сетка** на 1, 2, 3, 4 или 6 панелей скрывает лишние страницы при уменьшении. Перетаскивайте границы для изменения размеров. Двойной щелчок выравнивает панели.
- **Сохранить раскладку…** запоминает геометрию и блокировку размеров. **Сохранить набор с сайтами…** сохраняет ещё адреса, вложенные вкладки, профили и настройки панелей. Откройте набор из меню сетки в новой рабочей вкладке.
- **Синхронная прокрутка** в меню сетки связывает вертикальную прокрутку документов по процентам. Вложенные области сайта прокручиваются отдельно.
- **Перетаскивайте панели** за шесть точек слева от адреса или надпись «Страница». Двойной щелчок разворачивает панель. В меню `…` вынесите её в отдельное окно. Закройте окно для возврата в сетку.
- **Плюс в панели**, Ctrl+щелчок и ссылки на новое окно открывают вложенную вкладку. Для выбора другой панели щёлкните ссылку правой кнопкой. Блокировка автоматических всплывающих окон может мешать входу на некоторые сайты.
- **Булавка** закрепляет стартовый адрес. Меню панели управляет масштабом, звуком, автообновлением от 15 секунд до 30 минут и профилем. Для разных аккаунтов выберите разные профили до входа. Смена профиля перезагружает страницы.
- **Снимок всей страницы** сохраняет PNG. Длинные страницы могут уменьшаться. **Перевести на русский** передаёт URL публичной страницы в Google Translate после подтверждения.

### Анализ с ИИ

1. Нажмите **ИИ** или `Ctrl+Alt+I` и откройте настройки шестерёнкой. Нажмите **OpenAI** или **DeepSeek**, чтобы подставить параметры сервиса. Введите свой ключ API и нажмите **Применить**. Запросы могут быть платными.
2. Выберите панель в списке. **Страница** извлечёт до 50 000 знаков текста основного документа, в том числе ниже экрана. Лишнее можно стереть. Поля ввода, встроенные фреймы и Shadow DOM пропускаются.
3. Для графика, скана или таблицы нажмите **Область** или `Ctrl+Alt+S`. Обведите фрагмент на снимке видимой части страницы и нажмите Enter. Рамку можно нарисовать заново. Esc отменяет выбор. Для этого режима нужна модель с поддержкой изображений.
4. Проверьте материал, введите вопрос и нажмите **Отправить**. Ответ появится в панели.

По умолчанию доступен только текст. Чтобы включить **Область**, отметьте **Модель поддерживает изображения** и нажмите **Применить**. При смене модели или адреса отметка сбрасывается.

Для OpenAI оставьте адрес пустым. Кнопка [DeepSeek](https://api-docs.deepseek.com/guides/vision/) подставляет `https://api.deepseek.com/chat/completions` и `deepseek-flash`. Для другого совместимого сервиса укажите полный HTTPS-адрес с окончанием `/chat/completions` и название модели. При смене адреса введите ключ заново. После смены провайдера браузер очистит предыдущий вопрос и материал.

Провайдер получит вопрос и один выбранный материал — текст из предпросмотра либо вырезанный фрагмент. Проверьте, нет ли личных данных, в том числе видимых полей на снимке. Каждое обращение независимо. ИИ не нажимает кнопки и не управляет сайтами. Закрытие панели очищает материал и ответ. Ключ действует до выхода из браузера, если не включено сохранение с защитой Windows DPAPI. В резервную копию ключ не входит.

### Управление и данные

- **Щит** включает фильтр рекламных доменов. По умолчанию он выключен. Для исключения выберите «Разрешить рекламу на сайте» в меню панели и обновите страницу. Фильтр пропускает часть рекламы.
- **Верхнее меню** `…` открывает закладки, историю, загрузки текущего сеанса и расширения. Для импорта закладок подходят экспорт HTML и файл `Bookmarks` Chrome или Edge. Расширения WebView2 загружаются из папки с `manifest.json` для выбранного профиля. Оставьте папку на месте.
- **Память панелей** показывает память процессов отрисовки WebView2. Общие процессы учитываются в сумме один раз. Через две минуты скрытые страницы без звука могут перейти в спящий режим. Эту функцию можно выключить.
- **Настройки** позволяют выбрать толщину разделителей от 1 до 16, переназначить сочетания клавиш и переключать рабочие вкладки боковыми кнопками мыши. При автоскрытии подведите мышь к верхнему краю окна для возврата интерфейса.

После перезапуска браузер загружает страницы заново и пытается восстановить прокрутку. Несохранённый ввод и история переходов отдельных вкладок не восстанавливаются.

Обычный каталог данных — `%LOCALAPPDATA%\L1Browser`, переносной — `Data` рядом с EXE. Переменная `L1BROWSER_DATA` задаёт другой путь. В `session.json` хранится сеанс, в `library.json` — общие закладки и 500 последних уникальных адресов. JSON содержит полные адреса в открытом виде.

В «Настройках» → «Резервная копия» можно экспортировать сеанс в JSON. Восстановление добавляет вкладки к открытым и заменяет наборы, раскладки и настройки. В копию не входят библиотека, файлы cookie, пароли и токен GitHub.

В «Настройках» → «Обновления» доступна ручная проверка GitHub Releases. Проверку при запуске можно включить отдельно. Нужен токен только для `RareMxxx/Browser` с правом `Contents: Read-only`. Браузер хранит его локально под защитой Windows DPAPI. После подтверждения браузер скачивает обновление и сверяет SHA-256 с данными релиза перед установкой.

## Using L1 Browser

Each **workspace tab** starts with four panes. Each **pane** can hold multiple tabs with independent navigation histories. Enter a URL, a local address such as `localhost:8080`, or a Google search query.

### Getting started

Windows x64 and Microsoft Edge WebView2 Runtime are required. The build includes .NET. [GitHub Releases](https://github.com/RareMxxx/Browser/releases) contains three packages and `SHA256SUMS.txt`.

- `L1Browser-x64.msi` installs for the current user and adds a Start menu shortcut.
- `L1Browser.exe` runs without installation.
- Extract `L1Browser-portable-x64.zip` to a writable folder. Keep `portable.flag` beside `L1Browser.exe`. The app creates a local `Data` folder on launch.

### Panes and tabs

- Use the **grid menu** to select 1, 2, 3, 4 or 6 panes. Smaller layouts hide extra pages until you switch back. Drag dividers to resize, double-click to equalize, or lock the proportions.
- **Save layout** stores geometry and locking. **Save set with sites** also stores URLs, nested tabs, profile selections and pane settings. Open a saved set in a new workspace tab from the grid menu.
- **Synchronized scrolling** matches the vertical scroll percentage across visible documents. Nested scroll areas on a page remain independent.
- Drag the dotted handle or the empty pane title to swap panes. Double-click to expand or restore. Use the pane menu `…` to detach a pane and close its window to return it to the grid.
- Click **+** inside a pane to add a tab. Ctrl+click and links targeting a new window open inside the same pane. Right-click a link to choose a different pane. Automatic popups are blocked, which may affect sign-in.
- **Pin** a URL to open it at startup. The pane menu controls zoom, sound, refresh intervals from 15 seconds to 30 minutes and profiles. Choose different profiles before signing into separate accounts. Switching profiles reloads the pane’s pages.
- Save a full-page PNG from the pane menu. Very long pages may be scaled down. Translating a page to Russian sends its URL to Google Translate after confirmation.

### AI analysis

1. Click **ИИ** or press `Ctrl+Alt+I` and open the gear menu. Click **OpenAI** or **DeepSeek** to fill in the service settings. Enter your API key and click **Применить**. Charges may apply.
2. Choose a pane. **Страница** collects up to 50,000 characters from the main document, including content below the fold. You can edit the preview. The extractor skips form fields, embedded frames and shadow DOM.
3. For a chart, scan or table, choose **Область** or press `Ctrl+Alt+S`. Drag a rectangle on the viewport snapshot. Drag again to redraw, press Enter to confirm or Esc to cancel. This mode requires a model that supports images.
4. Review the material, type a question and click **Отправить**. The answer appears in the sidebar.

Text only by default. To enable **Область**, check **Модель поддерживает изображения** and click **Применить**. Changing the model or endpoint resets the checkbox.

Leave the address blank for OpenAI. The [DeepSeek](https://api-docs.deepseek.com/guides/vision/) button fills in `https://api.deepseek.com/chat/completions` and `deepseek-flash`. For another compatible service, enter a full HTTPS URL ending in `/chat/completions` and a model name. Changing endpoints requires a new key entry and clears the previous question and source.

The provider receives your question and one source, either the preview text or only the cropped image. Check for private details, including visible form fields in the crop. Each request is independent. The assistant cannot click buttons or control websites. Closing the sidebar clears the source and answer. The key lasts until exit unless saved with Windows DPAPI. Backups exclude the key.

### Controls and data

- The **shield** toggles the ad domain filter, off by default. Allow an individual host from the pane menu and reload the page. The filter leaves page markup intact and may miss ads.
- The **top menu** `…` opens bookmarks, history, current downloads and extensions. Import bookmarks from an HTML export or a Chrome or Edge `Bookmarks` file. Install compatible unpacked extensions for a profile from a folder containing `manifest.json`. Keep that folder in place.
- **Pane memory** shows WebView2 renderer memory and counts shared processes once in the total. Hidden silent pages may suspend after two minutes. You can turn sleep off.
- **Settings** include divider thickness from 1 to 16, keyboard remapping and optional workspace switching with the mouse side buttons. Move the pointer to the top edge to reveal hidden controls.

After restart, pages reload and the browser attempts to restore their scroll positions. Unsaved input and per-tab navigation histories do not persist.

The default data folder is `%LOCALAPPDATA%\L1Browser`, or `Data` beside the portable EXE. Override it with `L1BROWSER_DATA`. Sessions go in `session.json`, shared bookmarks and the latest 500 distinct history URLs in `library.json`. JSON files contain full URLs in plain text.

Use **Settings → Backup** to export a session as JSON. Importing adds tabs to the open ones and replaces saved sets, layouts and settings. Exports exclude the library, cookies, passwords and GitHub token.

Use **Settings → Updates** to check GitHub Releases manually or enable startup checks. Provide a GitHub token limited to `RareMxxx/Browser` with `Contents: Read-only` permission. The browser stores it locally using Windows DPAPI. After confirmation, it downloads the update and verifies its SHA-256 against the GitHub release digest before installation.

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
| Ctrl+Alt+S | Выделить область для ИИ | Select an area for analysis |
| Ctrl+Enter | В поле вопроса — отправить запрос | Send from the question field |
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
dotnet publish L1Browser.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -o dist
```

MSI и ZIP в `dist\packages` / Build MSI and ZIP in `dist\packages`

```powershell
dotnet tool install wix --version 5.0.2 --tool-path .tools\wix
.\packaging\Package.ps1
```

[Фон начального экрана / Start page artwork](Assets/Scenes.md)
