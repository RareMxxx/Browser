using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;

namespace L1Browser;

internal partial class AnalysisPanel
{
    private AnalysisProtocol SelectedProtocol => (AnalysisProtocol)Protocol.SelectedIndex;
    private string? SelectedEffort => (Effort.SelectedItem as ComboBoxItem)?.Tag as string;

    private void BindSettings()
    {
        Model.TextChanged += (_, _) =>
        {
            Vision.IsChecked = false;
            UpdateTemperature();
        };
        ApiAddress.TextChanged += (_, _) => AddressChanged();
        Protocol.SelectionChanged += (_, _) =>
        {
            AddressChanged();
            SetEfforts(null);
        };
        Effort.SelectionChanged += (_, _) => UpdateTemperature();
        SetEfforts(null);
    }

    private void AddressChanged()
    {
        Vision.IsChecked = false;
        Secret.Clear();
        UpdateKeyHint();
    }

    private void SetEfforts(string? selected)
    {
        Effort.Items.Clear();
        void Add(string name, string? value)
        {
            var item = new ComboBoxItem { Content = name, Tag = value };
            Effort.Items.Add(item);
            if (value == selected) Effort.SelectedItem = item;
        }
        bool deep = SelectedProtocol == AnalysisProtocol.DeepSeek;
        Add("Как задано моделью", null);
        Add("Отключить", "none");
        if (!deep) Add("Минимальное", "minimal");
        Add("Низкое", "low");
        if (!deep) Add("Среднее", "medium");
        Add("Высокое", "high");
        Add("Максимальное", deep ? "max" : "xhigh");
        if (Effort.SelectedIndex == -1) Effort.SelectedIndex = 0;
        TokenChoice.Visibility = SelectedProtocol == AnalysisProtocol.ChatCompletions ?
            Visibility.Visible : Visibility.Collapsed;
        UpdateTemperature();
    }

    private void UpdateTemperature()
    {
        var settings = new AnalysisSettings(Model.Text.Trim(), Protocol: SelectedProtocol, Effort: SelectedEffort);
        Temperature.IsEnabled = !settings.UsesReasoning;
        Temperature.Opacity = Temperature.IsEnabled ? 1 : .45;
        TemperatureHint.Text = Temperature.IsEnabled
            ? "От 0 до 2. Пустое поле оставляет выбор модели."
            : "Для этого режима температура не передаётся.";
    }

    private void Config_Click(object sender, RoutedEventArgs e)
    {
        if (Settings.Visibility == Visibility.Visible) HideSettings();
        else ShowSettings();
    }

    private void UpdateKeyHint()
    {
        var settings = new AnalysisSettings(Protocol: SelectedProtocol);
        AddressHint.Text = $"Оставьте пустым для {settings.Address} или укажите полный HTTPS-адрес.";
        KeyState.Text = !_connection.Connected ? "Вставьте личный ключ API."
            : (settings with { Endpoint = ApiAddress.Text.Trim() }).Address != _connection.Settings.Address
                ? "Для нового адреса введите ключ заново."
                : "Оставьте поле пустым, чтобы сохранить текущий ключ.";
    }

    private void UseOpenAI(object sender, RoutedEventArgs e) => UseProvider(new());
    private void UseDeepSeek(object sender, RoutedEventArgs e) =>
        UseProvider(new(AnalysisApi.DeepSeekModel, Endpoint: AnalysisApi.DeepSeekEndpoint, Protocol: AnalysisProtocol.DeepSeek));

    private void UseProvider(AnalysisSettings settings)
    {
        Protocol.SelectedIndex = (int)settings.Protocol;
        ApiAddress.Text = settings.Endpoint;
        Model.Text = settings.Model;
        Vision.IsChecked = settings.SupportsImages;
        TokenLimit.Text = settings.MaxTokens.ToString(CultureInfo.InvariantCulture);
        TokenField.SelectedIndex = (int)settings.TokenField;
        Temperature.Text = settings.Temperature?.ToString(CultureInfo.CurrentCulture) ?? "";
        SetEfforts(settings.Effort);
        UpdateKeyHint();
        ShowMessage();
        Secret.Focus();
    }

    private void ShowSettings()
    {
        Analysis.Visibility = Visibility.Collapsed;
        Settings.Visibility = Visibility.Visible;
        Remember.IsChecked = _connection.Saved;
        Forget.Visibility = _connection.Connected || _connection.Saved ? Visibility.Visible : Visibility.Collapsed;
        UseProvider(_connection.Settings);
        SettingsScroll.ScrollToTop();
        Refresh();
    }

    private void HideSettings()
    {
        Secret.Clear();
        Settings.Visibility = Visibility.Collapsed;
        Analysis.Visibility = Visibility.Visible;
        ShowMessage();
        Refresh();
    }

    private AnalysisSettings ReadSettings()
    {
        if (!int.TryParse(TokenLimit.Text, out int limit))
            throw new InvalidOperationException("Введите целое число токенов.");
        double? temperature = null;
        if (Temperature.IsEnabled && !string.IsNullOrWhiteSpace(Temperature.Text))
        {
            if (!double.TryParse(Temperature.Text.Trim().Replace(',', '.'), NumberStyles.AllowDecimalPoint,
                CultureInfo.InvariantCulture, out double value))
                throw new InvalidOperationException("Температура должна быть от 0 до 2.");
            temperature = value;
        }
        return new AnalysisSettings(Model.Text, Vision.IsChecked == true, ApiAddress.Text, SelectedProtocol,
            limit, temperature, SelectedEffort, (TokenParameter)TokenField.SelectedIndex).Validate();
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

    private async void Test_Click(object sender, RoutedEventArgs e)
    {
        if (Busy) { _operation!.Cancel(); return; }
        AnalysisSettings settings;
        string key;
        try
        {
            settings = ReadSettings();
            key = _connection.ResolveKey(Secret.Password, settings);
        }
        catch (InvalidOperationException ex) { ShowMessage(ex.Message); return; }

        using var operation = _operation = new CancellationTokenSource();
        Refresh();
        ShowMessage("Проверяю подключение…");
        try
        {
            await AnalysisApi.AskAsync(key, settings with { MaxTokens = Math.Min(512, settings.MaxTokens) },
                new("Ответь только словом OK."), operation.Token, Client);
            operation.Token.ThrowIfCancellationRequested();
            ShowMessage("Модель ответила. Нажмите «Применить», чтобы сохранить настройки.");
        }
        catch (OperationCanceledException) { ShowMessage("Проверка отменена."); }
        catch (AnalysisException ex) { ShowMessage(ex.Message); }
        catch (Exception) { ShowMessage("Не удалось проверить подключение. Проверьте адрес и параметры."); }
        finally { End(operation); }
    }

    private void ApplyKey(object sender, RoutedEventArgs e)
    {
        if (Busy) return;
        bool connected = _connection.Connected;
        string previous = _connection.Settings.Address;
        if (!TryKeyChange(() => _connection.Apply(Secret.Password, ReadSettings(), Remember.IsChecked == true))) return;
        HideSettings();
        if (WrongAddress || connected && previous != _connection.Settings.Address &&
            (_chat.Source != null || Prompt.Text.Length != 0))
            NewChatCore();
        if (_chat.Source != null || Prompt.Text.Length != 0) BindDraft();
        Refresh();
        Prompt.Focus();
    }

    private void ForgetKey(object sender, RoutedEventArgs e)
    {
        if (!Busy && TryKeyChange(_connection.Forget))
        {
            HideSettings();
            if (_chat.Turns.Count > 0) NewChatCore();
            Display(null);
            Prompt.Clear();
            ShowMessage("Ключ удалён. История диалогов управляется отдельно.");
        }
        Refresh();
    }
}
