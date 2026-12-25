using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace L1Browser;

public partial class BrowserPane
{
    internal string AnalysisLabel => $"Панель {_index + 1} · " + (Address.WebUri(Url)?.Host ?? "пустая");
    internal long AnalysisRevision { get; private set; }
    internal bool ReadyForAnalysis => IsVisible && !_disposed && !_loading && _view?.IsVisible == true &&
        Core != null && Url.Length != 0 && ActiveTab.ErrorText == null;
}

internal partial class AnalysisPanel : UserControl
{
    private readonly AnalysisConnection _connection = new(App.DataFolder);
    private CancellationTokenSource? _operation;
    private BrowserPane? _target;
    private BrowserPane? _captured;
    private long _revision;
    private bool _truncated;
    private bool _loadedKey;
    internal bool Busy => _operation != null;
    internal Func<BrowserPane[]> ListSources { get; set; } = () => [];
    internal Action<BrowserPane>? SelectSource { get; set; }
    internal Action? SyncSource { get; set; }
    internal event Action? CloseRequested;
    internal event Action<BrowserPane>? RevealRequested;

    public AnalysisPanel()
    {
        InitializeComponent();
        Model.TextChanged += (_, _) => Vision.IsChecked = false;
        ApiAddress.TextChanged += (_, _) =>
        {
            Vision.IsChecked = false;
            Secret.Clear();
            UpdateKeyHint();
        };
        Prompt.TextChanged += (_, _) => Hint.Visibility = Prompt.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        Refresh();
    }

    internal void Open()
    {
        if (!_loadedKey)
        {
            _loadedKey = true;
            TryKeyChange(_connection.Load);
        }
        Refresh();
    }

    internal void SetSource(BrowserPane? pane)
    {
        _target = pane;
        string label = pane?.AnalysisLabel ?? "Выберите панель";
        if (SourceName.Text != label) SourceName.Text = label;
        if (_captured != null && !Busy && !Settings.IsVisible)
        {
            if (!SourceMatches) ShowMessage(StaleSource);
            else if (Status.Text == StaleSource) ShowMessage();
        }
    }

    private const string StaleSource = "Источник изменился. Нажмите «Страница» или «Область» заново.";
    private bool SourceMatches => _captured != null && _captured == _target &&
        _captured.AnalysisRevision == _revision && _captured.ReadyForAnalysis;

    internal void FocusQuestion()
    {
        Prompt.Focus();
        Keyboard.Focus(Prompt);
    }

    private void PickSource(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu { PlacementTarget = SourceButton, Placement = PlacementMode.Bottom,
            MinWidth = SourceButton.ActualWidth, MaxWidth = Math.Max(340, ActualWidth) };
        foreach (var pane in ListSources())
        {
            var item = new MenuItem { Header = pane.AnalysisLabel, IsChecked = pane == _target };
            item.Click += (_, _) => SelectSource?.Invoke(pane);
            menu.Items.Add(item);
        }
        menu.IsOpen = menu.HasItems;
    }

    private void ShowMessage(string text = "")
    {
        Message.Visibility = text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        Status.Text = text;
    }

    private void Refresh()
    {
        Clear.IsEnabled = Config.IsEnabled = Connection.IsEnabled = SourceButton.IsEnabled =
            Modes.IsEnabled = Presets.IsEnabled = Prompt.IsEnabled = !Busy;
        Document.IsReadOnly = Busy;
        Send.Content = Busy ? "Отменить" : _connection.Connected ? "Отправить" : "Настроить API";
        ConnectionName.Text = _connection.Connected ? _connection.Model : "Свой API";
        string host = _connection.Endpoint == "" ? "OpenAI" : new Uri(_connection.Endpoint).Host;
        ConnectionName.ToolTip = _connection.Connected ? host + " · " + _connection.Model : "Настроить API";
        Disclosure.Text = _connection.Connected
            ? $"Вопрос и материал получит {host} по кнопке «Отправить» или Ctrl+Enter."
            : "Для анализа укажите свой ключ API и модель.";
        RegionButton.IsEnabled = _connection.SupportsImages;
        RegionButton.Opacity = _connection.SupportsImages ? 1 : .45;
        RegionHelp.Text = _connection.SupportsImages ? "«Область» позволяет выделить фрагмент страницы мышью." : TextOnly;
        RegionButton.ToolTip = RegionHelp.Text;
    }

    private const string TextOnly = "Включён режим «Только текст». Для снимков отметьте «Модель поддерживает изображения» в настройках ИИ.";

    private void ClearSource()
    {
        _captured = null;
        Document.Clear();
        Crop.Source = null;
        Origin.ToolTip = null;
        Summary.Text = Origin.Text = "";
        Answer.Clear();
        Snapshot.Visibility = Result.Visibility = Visibility.Collapsed;
        Intro.Visibility = Visibility.Visible;
        _truncated = false;
        Body.ScrollToTop();
    }

    internal void Reset()
    {
        _operation?.Cancel();
        _operation = null;
        _target = null;
        ClearSource();
        Prompt.Clear();
        HideSettings();
        ShowMessage();
        Refresh();
    }

    private void Clear_Click(object sender, RoutedEventArgs e)
    {
        ClearSource();
        Prompt.Clear();
        Refresh();
        ShowMessage();
    }

    private void Close_Click(object sender, RoutedEventArgs e) => CloseRequested?.Invoke();

    private void Page_Click(object sender, RoutedEventArgs e) => PrepareSelected(false);
    private void Region_Click(object sender, RoutedEventArgs e) => PrepareSelected(true);

    internal void PrepareSelected(bool region)
    {
        SyncSource?.Invoke();
        Prepare(_target, region);
    }

    internal async void Prepare(BrowserPane? pane, bool region)
    {
        if (Busy) return;
        if (region)
        {
            if (!_loadedKey) Open();
            if (!_connection.SupportsImages)
            {
                if (pane != null && !IsVisible) RevealRequested?.Invoke(pane);
                ShowMessage(TextOnly);
                return;
            }
        }
        using var operation = _operation = new CancellationTokenSource();
        var ct = operation.Token;
        HideSettings();
        ClearSource();
        ShowMessage(region ? "Готовлю снимок…" : "Читаю текст…");
        Refresh();
        try
        {
            if (pane?.ReadyForAnalysis != true || pane.Core is not { } core ||
                Window.GetWindow(pane) is not { IsVisible: true, WindowState: not WindowState.Minimized } owner)
                throw new InvalidOperationException("Откройте страницу в выбранной панели и дождитесь загрузки.");

            string label = pane.AnalysisLabel;
            long revision = pane.AnalysisRevision;
            var time = DateTime.Now;
            (string Text, bool Truncated) page = ("", false);
            BitmapSource? image = null;
            if (region) image = await PageCapture.ImageAsync(core, ct);
            else page = await PageCapture.TextAsync(core, ct);
            ct.ThrowIfCancellationRequested();
            if (!pane.ReadyForAnalysis || pane.Core != core || pane.AnalysisRevision != revision || pane.AnalysisLabel != label)
                throw new InvalidOperationException("Вкладка изменилась. Выберите страницу ещё раз.");
            if (image != null)
            {
                image = RegionPicker.Pick(owner, image);
                if (image == null) { ShowMessage(); return; }
                ct.ThrowIfCancellationRequested();
                image = await Task.Run(() => ScaleForAnalysis(image), ct);
            }
            else if (string.IsNullOrWhiteSpace(page.Text))
                throw new InvalidOperationException(_connection.SupportsImages ? "Текст страницы недоступен. Выберите область мышью." : "На странице нет доступного текста.");

            ct.ThrowIfCancellationRequested();
            if (pane.AnalysisRevision != revision || !pane.ReadyForAnalysis)
                throw new InvalidOperationException(StaleSource);
            ShowMessage();
            RevealRequested?.Invoke(pane);
            _captured = pane;
            _revision = revision;
            Intro.Visibility = Visibility.Collapsed;
            Snapshot.Visibility = Visibility.Visible;
            Origin.Text = $"{label} · {time:HH:mm:ss}";
            Origin.ToolTip = Origin.Text;
            Document.Visibility = region ? Visibility.Collapsed : Visibility.Visible;
            Picture.Visibility = region ? Visibility.Visible : Visibility.Collapsed;
            if (image != null)
            {
                Crop.Source = image;
                Summary.Text = $"Область · {image.PixelWidth} × {image.PixelHeight} пикс.";
                PreviewAdvice.Text = "Для анализа выбран этот фрагмент. Проверьте, нет ли на нём личных данных.";
            }
            else
            {
                _truncated = page.Truncated;
                Document.Text = page.Text;
                Document.ScrollToHome();
                PreviewAdvice.Text = "Удалите лишнее прямо в тексте. Для обновления снова нажмите «Страница».";
            }
            SetPreview(true);
            End(operation);
            FocusQuestion();
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            if (_operation == operation) ShowMessage();
        }
        catch (Exception ex) when (ex is InvalidOperationException or NotSupportedException or COMException
            or ArgumentException or IOException or OverflowException)
        {
            if (ct.IsCancellationRequested) return;
            if (pane != null && !IsVisible) RevealRequested?.Invoke(pane);
            ClearSource();
            ShowMessage(ex is InvalidOperationException ? ex.Message : "Не удалось подготовить материал. Попробуйте ещё раз.");
        }
        finally
        {
            End(operation);
        }
    }

    private static BitmapSource ScaleForAnalysis(BitmapSource cropped)
    {
        // Scale the independent crop only. Never filter pixels across the user's selection boundary.
        double scale = Math.Min(1, Math.Min(2560d / Math.Max(cropped.PixelWidth, cropped.PixelHeight),
            Math.Sqrt(3_600_000d / (cropped.PixelWidth * (double)cropped.PixelHeight))));
        if (scale >= 1) return cropped;
        var reduced = new TransformedBitmap(cropped, new ScaleTransform(scale, scale));
        reduced.Freeze();
        return reduced;
    }

    private static byte[] Encode(BitmapSource image)
    {
        using var bytes = new MemoryStream();
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(image));
        png.Save(bytes);
        return bytes.ToArray();
    }

    private void End(CancellationTokenSource operation)
    {
        if (_operation != operation) return;
        _operation = null;
        Refresh();
    }

    private string PageText => Document.Text.ReplaceLineEndings("\n");

    private void DocumentChanged(object sender, TextChangedEventArgs e)
    {
        if (Summary == null) return;
        Summary.Text = $"Текст · {PageText.Length:N0} знаков" + (_truncated ? " · взята часть страницы" : "");
        Result.Visibility = Visibility.Collapsed;
        Answer?.Clear();
    }

    private void SetPreview(bool visible)
    {
        Preview.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        Fold.Content = visible ? "\uE70E" : "\uE70D";
    }

    private void TogglePreview(object sender, RoutedEventArgs e) => SetPreview(Preview.Visibility != Visibility.Visible);

    private void QuickPrompt(object sender, RoutedEventArgs e)
    {
        Prompt.Text = (string)((Button)sender).Tag;
        Prompt.Focus();
        Prompt.SelectAll();
    }

    private void Send_Click(object sender, RoutedEventArgs e) => SendQuestion();

    private async void SendQuestion()
    {
        if (Busy) { _operation!.Cancel(); return; }
        if (!_connection.Connected) { ShowSettings(); return; }
        BitmapSource? image = Crop.Source as BitmapSource;
        if (image != null && !_connection.SupportsImages) { ShowMessage(TextOnly); return; }
        string? text = image == null ? PageText : null;
        if (image == null && string.IsNullOrWhiteSpace(text))
        {
            ShowMessage("Сначала выберите «Страница» или «Область».");
            return;
        }
        string question = Prompt.Text.Trim();
        if (question.Length == 0)
        {
            ShowMessage("Введите вопрос или нажмите «Кратко».");
            Prompt.Focus();
            return;
        }
        using var operation = _operation = new CancellationTokenSource();
        var ct = operation.Token;
        Refresh();
        ShowMessage("Жду ответ API…");
        try
        {
            var bytes = image == null ? null : await Task.Run(() => Encode(image), ct);
            ct.ThrowIfCancellationRequested();
            SyncSource?.Invoke();
            if (!SourceMatches) throw new InvalidOperationException(StaleSource);
            string response = await AnalysisApi.AskAsync(_connection.Key, _connection.Model, question, text, bytes, ct,
                    endpoint: _connection.Endpoint);
            ct.ThrowIfCancellationRequested();
            SetPreview(false);
            Answer.Text = response;
            Result.Visibility = Visibility.Visible;
            Body.UpdateLayout();
            Body.ScrollToVerticalOffset(Result.TranslatePoint(new Point(), Body).Y + Body.VerticalOffset);
            ShowMessage();
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            if (_operation == operation) ShowMessage("Ожидание ответа отменено.");
        }
        catch (Exception ex) when (ex is InvalidOperationException or COMException or IOException
            or ArgumentException or NotSupportedException or System.ComponentModel.Win32Exception or UnauthorizedAccessException)
        {
            if (_operation == operation)
                ShowMessage(ex is InvalidOperationException ? ex.Message : "Не удалось отправить запрос.");
        }
        finally { End(operation); }
    }

    private void CopyAnswer(object sender, RoutedEventArgs e)
    {
        try { Clipboard.SetText(Answer.Text); ShowMessage("Ответ скопирован."); }
        catch (ExternalException) { ShowMessage("Буфер обмена занят. Повторите попытку."); }
    }

    private void KeyPressed(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            if (Busy) _operation!.Cancel();
            else if (Settings.IsVisible) HideSettings();
            else CloseRequested?.Invoke();
        }
        else if (e.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.Control && Prompt.IsKeyboardFocused)
        {
            e.Handled = true;
            if (!e.IsRepeat && !Busy) SendQuestion();
        }
    }

    private void Config_Click(object sender, RoutedEventArgs e)
    {
        if (Settings.IsVisible) HideSettings();
        else ShowSettings();
    }

    private void UpdateKeyHint()
    {
        KeyState.Text = !_connection.Connected ? "Вставьте личный ключ API."
            : ApiAddress.Text.Trim() != _connection.Endpoint ? "Для нового адреса введите ключ заново."
            : "Чтобы оставить текущий ключ, не заполняйте поле.";
    }

    private void UseOpenAI(object sender, RoutedEventArgs e) => UseProvider("", AnalysisApi.DefaultModel);
    private void UseDeepSeek(object sender, RoutedEventArgs e) =>
        UseProvider(AnalysisApi.DeepSeekEndpoint, AnalysisApi.DeepSeekModel);

    private void UseProvider(string endpoint, string model)
    {
        if (ApiAddress.Text != endpoint) ApiAddress.Text = endpoint;
        if (Model.Text != model) Model.Text = model;
        ShowMessage();
        Secret.Focus();
    }

    private void ShowSettings()
    {
        ShowMessage();
        Analysis.Visibility = Clear.Visibility = Visibility.Collapsed;
        Settings.Visibility = Visibility.Visible;
        Settings.ScrollToTop();
        Remember.IsChecked = _connection.Saved;
        ApiAddress.Text = _connection.Endpoint;
        Model.Text = _connection.Model;
        Forget.Visibility = _connection.Connected || _connection.Saved ? Visibility.Visible : Visibility.Collapsed;
        UpdateKeyHint();
        Vision.IsChecked = _connection.SupportsImages;
        Secret.Focus();
    }

    private void HideSettings()
    {
        Secret.Clear();
        Settings.Visibility = Visibility.Collapsed;
        Analysis.Visibility = Clear.Visibility = Visibility.Visible;
        ShowMessage();
    }

    private bool TryKeyChange(Action change)
    {
        try { change(); return true; }
        catch (InvalidOperationException ex) { ShowMessage(ex.Message); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException or JsonException)
        {
            ShowMessage("Проверьте доступ к папке профиля и заново введите ключ в параметрах ИИ.");
        }
        return false;
    }

    private void ApplyKey(object sender, RoutedEventArgs e)
    {
        bool changingProvider = _connection.Connected && ApiAddress.Text.Trim() != _connection.Endpoint;
        if (!TryKeyChange(() => _connection.Apply(Secret.Password, Model.Text, Remember.IsChecked == true,
            ApiAddress.Text, Vision.IsChecked == true))) return;
        if (changingProvider || (!_connection.SupportsImages && Crop.Source != null)) ClearSource();
        if (changingProvider) Prompt.Clear();
        HideSettings();
        Refresh();
        Prompt.Focus();
    }

    private void ForgetKey(object sender, RoutedEventArgs e)
    {
        if (TryKeyChange(_connection.Forget))
        {
            HideSettings();
            ClearSource();
            Prompt.Clear();
            ShowMessage("Ключ удалён.");
        }
        Refresh();
    }
}
