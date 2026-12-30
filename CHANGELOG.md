# L1 Browser

## 1.5.0

- Добавил отдельное окно ИИ. Чат можно закрепить поверх окон и вернуть в панель.
- Добавил отображение Markdown по мере поступления ответа. В чате `Enter` отправляет вопрос, `Shift+Enter` добавляет строку.
- Добавил в Блокнот локальную проверку орфографии по русскому и английскому словарям Windows. Левый щелчок открывает варианты, `Esc` закрывает их, `Ctrl+Z` отменяет замену.
- На сайтах добавил экспериментальные подсказки по левому щелчку для простых полей `textarea` и `input type="text"` основного документа.
- Добавил в интерфейс Roboto ([SIL OFL 1.1](Assets/Fonts/OFL.txt)).
- Добавил проверку доступности профиля для записи при запуске. Обычный профиль хранится отдельно от EXE. Portable по-прежнему использует `portable.flag` и папку `Data`.

### English

- Detach AI chat into a separate window, keep it on top or dock it again.
- Markdown renders as answers stream in. In chat, `Enter` sends a question and `Shift+Enter` inserts a new line.
- Added local notebook spell checking with the Russian and English Windows dictionaries. Left-click for suggestions, press `Esc` to dismiss them or `Ctrl+Z` to undo a replacement.
- Added experimental left-click suggestions for plain `textarea` and `input type="text"` fields in the top-level web document.
- Bundled Roboto for the interface ([SIL OFL 1.1](Assets/Fonts/OFL.txt)).
- Added a profile write check at startup. The standard profile stays separate from the EXE. Portable still uses `portable.flag` and the `Data` folder.

## 1.4.0

- В новом профиле и новых вкладках теперь открывается одна страница. Сетку можно выбрать вручную, сохранённые раскладки остались на месте.
- Добавил локальные подсказки на новой странице и в адресной строке. Подсказки Google выключены по умолчанию. Если их включить, Google получит текст запроса по мере ввода.
- Добавил локальный блокнот с деревом папок и страниц, поиском и автосохранением. Окно можно открепить, чтобы оно не оставалось поверх остальных. Кнопка «Копировать» в блокноте копирует шаблон ответа для вставки в любой чат.
- Кнопка «Блокнот» в шапке и `Ctrl+Alt+N` сворачивают блокнот и возвращают ту же заметку. Выберите «В панель», чтобы открыть её в сетке рядом с сайтом. Блокнот можно вернуть в отдельное окно.
- Добавил перенос живых вкладок между панелями и окнами, сортировку и возврат в сетку. При переносе сохраняются профиль и состояние страницы.
- Оставил вкладки видимыми при скрытых адресах. Добавил переключатели URL в компактном режиме и в отдельных окнах.
- Разделил таймеры вкладок. Можно выбрать первичный или текущий адрес, изменить ссылку и поставить отсчёт на паузу. Таймер больше не повторяет отправку формы.
- Добавил фоновую проверку стабильных релизов без обязательного токена, список изменений, прогресс, отмену и проверку пакетов. Для EXE и Portable доступен откат.
- Добавил диалоги с потоковыми ответами, Markdown, выделением текста, страницами и снимками. Тип API выбирается явно. Локальную историю можно включить отдельно.
- Исправил сохранение сеанса при частых изменениях заголовка, восстановление закреплённых страниц после редиректа и защиту библиотеки при ошибках чтения.

### English

- New profiles and new tabs start with one page. Pick a grid when you need one. Saved layouts stay available.
- Added local suggestions on new pages and in the address bar. Google suggestions are off by default. Enabling them sends search text to Google as you type.
- Added a local notebook with a folder and page tree, search and autosave. Unpin the window to turn off always-on-top mode. Use **Copy** in the notebook to copy a saved reply template and paste it into any chat.
- Use the **Notebook** button in the header or `Ctrl+Alt+N` to minimize the notebook or return to the same note. Choose **В панель** to place it beside a website in the grid. You can move it back to a separate window.
- Added live tab reordering, transfer between panes and windows, tear-off and return to the grid. Tabs keep their original profile and page state during moves.
- Kept tabs visible when hiding URLs. Added compact and detached window controls.
- Added independent timers for original or current addresses, editable URLs and pause. Timed navigation avoids form resubmission.
- Added background checks for stable releases, release notes, download progress, cancellation, package checks and EXE or Portable rollback. Public releases no longer require a token.
- Added streaming conversations, Markdown, selections, page text, crops, explicit protocol settings and optional local history.
- Fixed delayed session saves, duplicate startup tabs after redirects and library recovery after read errors.

## 1.3.1

Добавил настройки OpenAI, DeepSeek и совместимых сервисов. Добавил отдельное разрешение на отправку изображений.

Added OpenAI, DeepSeek and compatible service settings with optional image support.
