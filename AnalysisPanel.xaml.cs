using System.IO;
using System.Net.Http;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

[assembly: InternalsVisibleTo("AnalysisPanelTests")]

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
    private readonly AnalysisHistory _history = new(App.DataFolder);
    private CancellationTokenSource? _operation;
    private CancellationTokenSource? _capture;
    private BrowserPane? _target;
    private bool _loadedKey, _closed;
    internal bool Busy => _operation != null;
    internal HttpClient? Client { get; set; }
    internal Func<BrowserPane[]> ListSources { get; set; } = () => [];
    internal Action<BrowserPane>? SelectSource { get; set; }
    internal Action? SyncSource { get; set; }
    internal event Action? CloseRequested;
    internal event Action? FloatRequested;
    internal event Action<BrowserPane>? RevealRequested;

    internal void SetFloating(bool value)
    {
        FloatButton.ToolTip = value ? "Пристыковать панель к браузеру" : "Открепить панель в отдельное окно";
        FloatIcon.Data = Geometry.Parse(value
            ? "M1,1 H15 V14 H1 Z M10,1 V14 M4,7.5 H8 M6,5.5 L8,7.5 6,9.5"
            : "M7,3 H1 V15 H13 V9 M7,9 L15,1 M9,1 H15 V7");
    }

    private void Float_Click(object sender, RoutedEventArgs e)
    {
        if (!_closed) FloatRequested?.Invoke();
    }

    public AnalysisPanel()
    {
        InitializeComponent();
        _chats.Add(_chat);
        BindSettings();
        SetFloating(false);
        BindComposer();
        Refresh();
    }

    internal void Open()
    {
        if (!_loadedKey)
        {
            _loadedKey = true;
            TryKeyChange(_connection.Load);
            if (_history.Exists) RestoreHistory();
        }
        Refresh();
    }

    internal void SetSource(BrowserPane? pane)
    {
        _target = pane;
        string label = pane?.AnalysisLabel ?? "Выберите панель";
        if (SourceName.Text != label) SourceName.Text = label;
        // A new source only affects the NEXT capture. The draft and request own their snapshots.
    }

    internal void FocusQuestion()
    {
        if (!_closed && Prompt.IsVisible && Window.GetWindow(this)?.IsActive == true)
            Prompt.Focus();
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
        bool editing = Settings.Visibility == Visibility.Visible;
        Clear.Visibility = NewChat.Visibility = editing ? Visibility.Collapsed : Visibility.Visible;
        Config.IsEnabled = Connection.IsEnabled = SourceButton.IsEnabled = Modes.IsEnabled = Snapshot.IsEnabled =
            Clear.IsEnabled = Fields.IsEnabled = Back.IsEnabled = Apply.IsEnabled = !Busy;
        NewChat.IsEnabled = Chats.IsEnabled = !Busy || _running != null;
        Keep.IsEnabled = !_historyUnavailable && !_saving && !_restoring && !Busy;
        Retry.IsEnabled = !Busy && _chat.Turns.Count > 0;
        Test.Content = Busy ? "Стоп" : "Проверить";
        RefreshComposer();
        ChatName.Text = Title(_chat);
        ConnectionName.Text = _connection.Connected ? _connection.Model : "Свой API";
        string host = new Uri(_connection.Settings.Address).IdnHost;
        ConnectionName.ToolTip = _connection.Connected ? host + " · " + _connection.Model : "Настроить API";
        Disclosure.Text = !_connection.Connected ? "Для отправки подключите свой API."
            : WrongAddress ? "Диалог привязан к другому адресу API. Создайте новый чат."
            : $"{host} получит вопрос, вложения и контекст диалога.";
        Disclosure.ToolTip = Disclosure.Text;
        RegionButton.IsEnabled = _connection.SupportsImages;
        RegionHelp.Text = _connection.SupportsImages ? "«Область» позволяет выделить фрагмент страницы мышью." : TextOnly;
        RegionButton.ToolTip = RegionHelp.Text;
    }

    private const string TextOnly = "Для снимков отметьте «Модель поддерживает изображения» в настройках ИИ.";
    private bool WrongAddress => _connection.Connected && _chat.Address != null && _chat.Address != _connection.Settings.Address;

    private void BindDraft()
    {
        if (_connection.Connected) _chat.Address ??= _connection.Settings.Address;
    }

    internal void HidePanel()
    {
        _operation?.Cancel();
        _target = null;
        HideSettings();
        Refresh();
    }

    internal void Reset()
    {
        if (_closed) return;
        _closed = true;
        if (_running is { } generation && Keep.IsChecked == true)
        {
            generation.Commit("", "Генерация остановлена при закрытии браузера.");
            SaveHistory();
        }
        HidePanel();
        _pulse.Stop();
        _history.Flush();
    }

    private void Close_Click(object sender, RoutedEventArgs e) => CloseRequested?.Invoke();
    private void Page_Click(object sender, RoutedEventArgs e) => PrepareSelected(false);
    private void Region_Click(object sender, RoutedEventArgs e) => PrepareSelected(true);
    private void Selection_Click(object sender, RoutedEventArgs e)
    {
        SyncSource?.Invoke();
        Prepare(_target, false, true);
    }

    internal void PrepareSelected(bool region)
    {
        SyncSource?.Invoke();
        Prepare(_target, region);
    }

    private sealed record Attachment(string Label, string? Text, BitmapSource? Image, bool Truncated);
    private void RemoveSource(object sender, RoutedEventArgs e) => Display(null);

    private void Display(Attachment? attachment)
    {
        _chat.Source = attachment;
        if (attachment != null) BindDraft();
        Crop.Source = attachment?.Image;
        Document.Text = attachment?.Text ?? "";
        Snapshot.Visibility = attachment == null ? Visibility.Collapsed : Visibility.Visible;
        Intro.Visibility = attachment == null && _chat.Turns.Count == 0 && _running?.Chat != _chat
            ? Visibility.Visible : Visibility.Collapsed;
        if (attachment == null) return;
        Origin.Text = attachment.Label;
        Origin.ToolTip = Origin.Text;
        Document.Visibility = attachment.Image == null ? Visibility.Visible : Visibility.Collapsed;
        Picture.Visibility = attachment.Image == null ? Visibility.Collapsed : Visibility.Visible;
        if (attachment.Image is { } image)
        {
            Summary.Text = $"Область · {image.PixelWidth} × {image.PixelHeight} пикс.";
            PreviewAdvice.Text = "Проверьте, нет ли на снимке личных данных.";
        }
        else
        {
            UpdateSummary();
            Document.ScrollToHome();
            PreviewAdvice.Text = "Можно удалить лишнее прямо в тексте. Для обновления прикрепите материал заново.";
        }
        SetPreview(true);
    }

    // Hiding the chat abandons a pending attachment, but never stops a model response.
    internal void CancelCapture() => _capture?.Cancel();

    internal async void Prepare(BrowserPane? pane, bool region, bool selection = false)
    {
        if (Busy || _closed) return;
        if (!_loadedKey) Open();
        // Settings can still be open inside a hidden host. Keep all unapplied fields intact.
        bool editing = Settings.Visibility == Visibility.Visible;
        if (editing || region && !_connection.SupportsImages)
        {
            if (pane != null && !IsVisible) RevealRequested?.Invoke(pane);
            ShowMessage(editing ? "Примените настройки или нажмите «Назад», затем повторите захват." : TextOnly);
            return;
        }
        using var operation = _capture = _operation = new CancellationTokenSource();
        var ct = operation.Token;
        var host = Window.GetWindow(this);
        var focus = Keyboard.FocusedElement;
        bool reveal = !IsVisible;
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
            else page = await PageCapture.TextAsync(core, ct, selection);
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
                throw new InvalidOperationException(selection ? "Выделите текст основной страницы вне полей ввода."
                    : _connection.SupportsImages ? "Текст недоступен. Выберите область мышью." : "На странице нет доступного текста.");

            ct.ThrowIfCancellationRequested();
            ShowMessage();
            if (reveal && !IsVisible) RevealRequested?.Invoke(pane);
            string kind = selection ? "Выделение" : region ? "Область" : "Страница";
            Display(new($"{kind} · {label} · {time:HH:mm:ss}", region ? null : page.Text, image, page.Truncated));
            Body.ScrollToEnd();
            if (Window.GetWindow(this) == host && (Keyboard.FocusedElement == focus || Keyboard.FocusedElement == null))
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
            if (reveal && pane != null && !IsVisible) RevealRequested?.Invoke(pane);
            ShowMessage(ex is InvalidOperationException ? ex.Message : "Не удалось подготовить материал. Попробуйте ещё раз.");
        }
        finally
        {
            _capture = null;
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

    private void UpdateSummary()
    {
        Summary.Text = $"Текст · {Document.Text.ReplaceLineEndings("\n").Length:N0} знаков" +
            (_chat.Source?.Truncated == true ? " · взята только часть" : "");
    }

    private void DocumentChanged(object sender, TextChangedEventArgs e)
    {
        if (_chat.Source is not { Image: null } source) return;
        _chat.Source = source with { Text = Document.Text.ReplaceLineEndings("\n") };
        UpdateSummary();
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
        FocusQuestion();
        Prompt.SelectAll();
    }

    private void KeyPressed(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && !_composing)
        {
            e.Handled = true;
            if (e.IsRepeat) return;
            if (Busy) StopOperation();
            else if (Settings.IsVisible) HideSettings();
            else CloseRequested?.Invoke();
        }
    }
}
