using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;

namespace L1Browser;

internal partial class AnalysisPanel
{
    private sealed class Chat
    {
        internal readonly List<AnalysisTurn> Turns = [];
        internal string? Address;
        internal string Draft = "";
        internal Attachment? Source;
        internal int VisibleTurns = 8;
    }

    private sealed class Generation(Chat chat, AnalysisInput input, AnalysisContext context, int replace)
    {
        internal readonly Chat Chat = chat;
        internal readonly AnalysisInput Input = input;
        internal readonly bool Shortened = context.Shortened;
        internal volatile bool Thinking;
        internal bool HasText { get { lock (_text) return _text.Length != 0; } }
        private readonly StringBuilder _text = new();
        private int _shown;

        internal void Append(string value)
        {
            lock (_text) _text.Append(value);
        }

        internal string Read(bool all)
        {
            lock (_text)
            {
                if (!all && _shown == _text.Length) return "";
                string text = all ? _text.ToString() : _text.ToString(_shown, _text.Length - _shown);
                _shown = _text.Length;
                return text;
            }
        }

        internal void Commit(string answer, string? issue)
        {
            var turns = Chat.Turns;
            // A failed retry keeps the last good answer visible. Exclude both rows from
            // the next retry, and replace the pair together if the retry succeeds.
            bool keepOriginal = replace > 0 && issue != null && turns[^replace].Issue == null;
            int remove = replace - (keepOriginal ? 1 : 0);
            if (remove > 0) turns.RemoveRange(turns.Count - remove, remove);
            turns.Add(new(Input, issue == null ? answer : Read(true), issue, keepOriginal));
        }
    }

    private readonly List<Chat> _chats = [];
    private Chat _chat = new();
    private Generation? _running;
    private AnalysisMarkdown.Live? _markdown;
    internal Action<string> WriteClipboard { get; set; } = Clipboard.SetText;
    private readonly DispatcherTimer _pulse = new(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(75) };
    private bool _saving, _historyUnavailable, _restoring;

    private string Title(Chat chat)
    {
        string title = chat.Turns.FirstOrDefault()?.Input.Question ??
            (_running?.Chat == chat ? _running.Input.Question : chat.Draft);
        if (title.Length > 60) title = title[..60] + "…";
        return (chat == _running?.Chat ? "● " : "") +
            (string.IsNullOrWhiteSpace(title) ? "Новый диалог" : title.ReplaceLineEndings(" "));
    }

    private void PickChat(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu { PlacementTarget = Chats, Placement = PlacementMode.Bottom,
            MinWidth = Chats.ActualWidth, MaxWidth = Math.Max(270, ActualWidth) };
        _chat.Draft = Prompt.Text;
        foreach (var chat in _chats)
        {
            var item = new MenuItem { IsChecked = chat == _chat, ToolTip = chat.Address == null ? null : new Uri(chat.Address).IdnHost,
                Header = new TextBlock { Text = Title(chat), TextTrimming = TextTrimming.CharacterEllipsis,
                    MaxWidth = Math.Max(160, ActualWidth - 100) } };
            item.Click += (_, _) => SelectChat(chat);
            menu.Items.Add(item);
        }
        menu.IsOpen = true;
    }

    private void SelectChat(Chat chat)
    {
        _chat.Draft = Prompt.Text;
        _chat = chat;
        Prompt.Text = chat.Draft;
        Display(chat.Source);
        ShowMessage();
        RenderChat();
        Refresh();
        Body.ScrollToEnd();
    }

    private void New_Click(object sender, RoutedEventArgs e) => NewChatCore();

    private void NewChatCore()
    {
        if (_running?.Chat != _chat && _chat.Turns.Count == 0 && _chat.Source == null &&
            Prompt.Text.Length == 0 && _chat.Address == null) return;
        var chat = new Chat();
        _chats.Insert(0, chat);
        SelectChat(chat);
        FocusQuestion();
    }

    private void Clear_Click(object sender, RoutedEventArgs e)
    {
        if (Busy) return;
        if ((_chat.Turns.Count > 0 || _chat.Source != null || Prompt.Text.Length > 0) &&
            MessageBox.Show(Window.GetWindow(this), "Удалить этот диалог и его вложения?", "Ассистент",
                MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        DeleteChat();
    }

    private void DeleteChat()
    {
        if (Busy) return;
        _chats.Remove(_chat);
        if (_chats.Count == 0) _chats.Add(new());
        SelectChat(_chats[0]);
        SaveHistory();
    }

    private async void RestoreHistory()
    {
        _restoring = true;
        Keep.IsChecked = true;
        Keep.IsEnabled = false;
        try
        {
            var saved = await _history.ReadAsync();
            if (_closed) return;
            foreach (var item in saved)
            {
                var chat = new Chat { Address = item.Address };
                chat.Turns.AddRange(item.Turns);
                _chats.Add(chat);
            }
            if (saved.Length != 0 && !Busy && _chat.Source == null && Prompt.Text.Length == 0 &&
                _chat.Turns.Count == 0 && _chats.Count == saved.Length + 1)
            {
                _chats.RemoveAt(0);
                SelectChat(_chats[0]);
            }
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or CryptographicException or JsonException or InvalidOperationException)
        {
            Keep.IsChecked = false;
            _historyUnavailable = true;
            ShowMessage("Не удалось открыть историю. Существующий файл сохранён. Новые диалоги останутся в памяти.");
        }
        finally
        {
            _restoring = false;
            Refresh();
            if (_saveAfterRestore) SaveHistory();
        }
    }

    private bool _saveAfterRestore;
    private long _saveVersion;

    private void Keep_Click(object sender, RoutedEventArgs e)
    {
        bool keep = Keep.IsChecked == true;
        string message = keep
            ? "Сохранять все диалоги и отправленные вложения на этом ПК? Windows зашифрует их для вашей учётной записи."
            : "Удалить сохранённую историю с диска? До выхода из браузера диалоги останутся в памяти.";
        if (MessageBox.Show(Window.GetWindow(this), message, "История ИИ",
            MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes)
        {
            Keep.IsChecked = !keep;
            return;
        }
        SaveHistory(true);
    }

    private async void SaveHistory(bool explicitChange = false)
    {
        if (_restoring) { _saveAfterRestore = true; return; }
        bool keep = Keep.IsChecked == true;
        if (_historyUnavailable || (!keep && !explicitChange)) return;
        var version = ++_saveVersion;
        Keep.IsEnabled = false;
        _saving = true;
        var snapshot = keep ? _chats.Where(c => c.Turns.Count > 0)
            .Select(c => new SavedChat(c.Address!, [.. c.Turns])).ToArray() : null;
        bool saved = await _history.SaveAsync(snapshot);
        if (_closed || version != _saveVersion) return;
        _saving = false;
        if (!saved)
        {
            Keep.IsChecked = _history.Exists;
            ShowMessage("Не удалось изменить историю на диске. Проверьте доступ и размер архива (до 64 МиБ).");
        }
        Refresh();
    }

    private void Earlier_Click(object sender, RoutedEventArgs e)
    {
        _chat.VisibleTurns += 8;
        RenderChat();
    }

    private void RenderChat()
    {
        Transcript.Children.Clear();
        int skip = Math.Max(0, _chat.Turns.Count - _chat.VisibleTurns);
        Earlier.Visibility = skip == 0 ? Visibility.Collapsed : Visibility.Visible;
        foreach (var turn in _chat.Turns.Skip(skip))
        {
            var header = new DockPanel { Margin = new Thickness(0, 9, 0, 3) };
            if (turn.Answer.Length != 0)
            {
                var copy = new Button { Content = "\uE8C8", ToolTip = "Скопировать ответ", VerticalAlignment = VerticalAlignment.Top };
                copy.Click += (_, _) => CopyAnswer(turn.Answer);
                DockPanel.SetDock(copy, Dock.Right);
                header.Children.Add(copy);
            }
            header.Children.Add(new TextBlock { Text = turn.Input.Question, Foreground = (Brush)FindResource("Mint"),
                TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center, FontWeight = FontWeights.SemiBold });
            Transcript.Children.Add(header);
            if (turn.Input.Origin is { } origin)
                Transcript.Children.Add(new TextBlock { Text = origin, Style = (Style)FindResource("Label"),
                    FontSize = 12, Margin = new Thickness(0, 0, 0, 6) });
            if (turn.Answer.Length != 0) Transcript.Children.Add(AnalysisMarkdown.Render(turn.Answer, WriteClipboard));
            if (turn.Issue != null)
                Transcript.Children.Add(new TextBlock { Text = turn.Issue, TextWrapping = TextWrapping.Wrap, Foreground = Brushes.PeachPuff });
            Transcript.Children.Add(new Border { Background = new SolidColorBrush(Color.FromRgb(44, 55, 70)), Height = 1,
                Margin = new Thickness(0, 6, 0, 0) });
        }
        Intro.Visibility = _chat.Source == null && _chat.Turns.Count == 0 && _running?.Chat != _chat
            ? Visibility.Visible : Visibility.Collapsed;
        Live.Visibility = _running?.Chat == _chat ? Visibility.Visible : Visibility.Collapsed;
        LiveAnswer.Children.Clear();
        _markdown = null;
        if (_running?.Chat == _chat)
        {
            _markdown = new(LiveAnswer, WriteClipboard);
            LiveQuestion.Text = _running.Input.Question;
            ShowLive(true);
        }
    }

    private void CopyAnswer(string text)
    {
        try { WriteClipboard(text); ShowMessage("Ответ скопирован."); }
        catch (ExternalException) { ShowMessage("Буфер обмена занят. Повторите попытку."); }
    }

    private void Scroll_Click(object sender, RoutedEventArgs e)
    {
        if (AutoScroll.IsChecked == true) Body.ScrollToEnd();
    }

    private void Tick(object? sender, EventArgs e) => ShowLive(false);

    private void ShowLive(bool all)
    {
        if (_running == null || _running.Chat != _chat) return;
        string text = _running.Read(all);
        if (text.Length != 0)
        {
            _markdown!.Append(text);
            if (AutoScroll.IsChecked == true) Body.ScrollToEnd();
        }
        LiveLabel.Text = (_running.HasText ? "Ответ" : _running.Thinking ? "Модель обдумывает вопрос…" : "Жду ответ…")
            + (_running.Shortened ? " · контекст сокращён" : "");
    }

    private void Send_Click(object sender, RoutedEventArgs e)
    {
        if (Busy) _operation!.Cancel();
        else SendQuestion(false);
    }

    private void Retry_Click(object sender, RoutedEventArgs e) => SendQuestion(true);

    private async void SendQuestion(bool retry)
    {
        if (Busy || _closed || _restoring) return;
        if (!_connection.Connected) { ShowSettings(); return; }
        if (WrongAddress) { ShowMessage(Disclosure.Text); return; }
        var chat = _chat;
        var settings = _connection.Settings;
        var last = retry ? chat.Turns.LastOrDefault() : null;
        if (retry && last == null) return;
        var source = retry ? null : chat.Source;
        if ((source?.Image != null || last?.Input.Png != null) && !settings.SupportsImages) { ShowMessage(TextOnly); return; }
        string question = last?.Input.Question ?? Prompt.Text.Trim();
        if (question.Length == 0) { ShowMessage("Введите вопрос или выберите подсказку."); Prompt.Focus(); return; }
        using var operation = _operation = new CancellationTokenSource();
        var ct = operation.Token;
        Refresh();
        ShowMessage();
        Generation? generation = null;
        string? issue = null;
        string answer = "";
        try
        {
            byte[]? png = source?.Image is { } image ? await Task.Run(() => Encode(image), ct) : null;
            ct.ThrowIfCancellationRequested();
            var input = last?.Input ?? new AnalysisInput(question, source?.Text, png, source?.Label);
            input.Validate();
            int replace = !retry ? 0 : last!.FailedRetry && chat.Turns.Count >= 2 ? 2 : 1;
            var context = AnalysisContext.From(chat.Turns.SkipLast(replace), input, settings.SupportsImages);
            chat.Address = settings.Address;
            _chats.Remove(chat);
            _chats.Insert(0, chat);
            generation = _running = new(chat, input, context, replace);
            if (!retry)
            {
                if (Prompt.Text.Trim() == question) Prompt.Clear();
                chat.Draft = Prompt.Text;
                Display(null);
            }
            RenderChat();
            Refresh();
            if (AutoScroll.IsChecked == true) Body.ScrollToEnd();
            _pulse.Tick += Tick;
            _pulse.Start();
            answer = await AnalysisApi.AskAsync(_connection.Key, settings, input, ct, Client,
                generation.Append, context, () => generation.Thinking = true);
            ct.ThrowIfCancellationRequested();
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { issue = "Генерация остановлена."; }
        catch (AnalysisException ex) { issue = ex.Message; }
        catch (InvalidOperationException ex) when (generation == null) { issue = ex.Message; }
        catch (Exception) { issue = "Не удалось подготовить или отправить запрос. Проверьте настройки и материал."; }
        finally
        {
            _pulse.Stop();
            _pulse.Tick -= Tick;
            _running = null;
            if (!_closed)
            {
                if (generation != null)
                {
                    generation.Commit(answer, issue);
                    SaveHistory();
                    if (chat == _chat)
                    {
                        RenderChat();
                        if (AutoScroll.IsChecked == true) Body.ScrollToEnd();
                    }
                }
                if (chat == _chat)
                {
                    if (issue != null && (generation == null || AutoScroll.IsChecked != true)) ShowMessage(issue);
                    else if (issue == null && generation?.Shortened == true)
                        ShowMessage("В запрос вошла только последняя часть диалога.");
                }
            }
            End(operation);
        }
    }
}
