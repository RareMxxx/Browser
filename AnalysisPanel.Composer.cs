using System.Windows;
using System.Windows.Input;

namespace L1Browser;

internal partial class AnalysisPanel
{
    private bool _composing;
    private const string EnterHint = "Enter — отправить, Shift+Enter — новая строка";

    private void BindComposer()
    {
        SizeChanged += (_, _) =>
        {
            PanelTitle.Visibility = ActualWidth >= 288 ? Visibility.Visible : Visibility.Collapsed;
            MessageScroll.MaxHeight = ActualHeight < 390 ? 38 : 62;
        };
        // Include changes to the status banner. Keep a visible slice of the conversation
        // even at minimum window height. TextBox itself measures wrapping and line breaks.
        Analysis.SizeChanged += (_, _) =>
        {
            double height = Analysis.ActualHeight;
            Presets.Visibility = height >= 425 ? Visibility.Visible : Visibility.Collapsed;
            LineHint.Visibility = Analysis.ActualWidth >= 425 ? Visibility.Visible : Visibility.Collapsed;
            Disclosure.MaxHeight = height < 360 ? 19 : 38;
            // Changing TextBox.MaxLines during a reflow can make WPF assign a
            // negative MaxHeight to PART_ContentHost. Limit the editor itself.
            int lines = Math.Clamp((int)((height - 140) / 42), 2, 8);
            Prompt.MaxHeight = Math.Ceiling(lines * Prompt.FontFamily.LineSpacing * Prompt.FontSize);
        };
        Prompt.TextChanged += (_, _) =>
        {
            Hint.Visibility = Prompt.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            if (Prompt.Text.Length != 0) BindDraft();
            UpdateSubmitState();
        };

        // Let the IME handle candidate confirmation. Standard keystrokes auto-complete,
        // while IME/dead-key compositions can span multiple key presses.
        TextCompositionManager.AddPreviewTextInputStartHandler(Prompt, (_, e) =>
        {
            if (e.TextComposition.AutoComplete == TextCompositionAutoComplete.Off)
                SetComposing(true);
        });
        TextCompositionManager.AddPreviewTextInputUpdateHandler(Prompt, (_, _) => SetComposing(true));
        TextCompositionManager.AddPreviewTextInputHandler(Prompt, (_, _) => SetComposing(false));
        Prompt.LostKeyboardFocus += (_, _) => SetComposing(false);
    }

    private void SetComposing(bool active)
    {
        if (_composing == active) return;
        _composing = active;
        UpdateSubmitState();
    }

    private void RefreshComposer()
    {
        bool setup = !_connection.Connected;
        bool otherChat = _running != null && _running.Chat != _chat;
        Send.Tag = Busy ? "stop" : setup ? "setup" : "send";
        Send.Content = Busy ? (otherChat ? "Стоп в чате" : "Стоп") : setup ? "Настроить API" : "Отправить";
        Send.ToolTip = Busy ? (otherChat ? "Остановить ответ в другом диалоге" : "Остановить запрос (Esc)")
            : setup ? "Настроить подключение" : EnterHint;
        // The sender is still taking a snapshot during image encoding. Once the request
        // owns that snapshot, the editor is available for the next draft.
        Prompt.IsReadOnly = Busy && _running == null;
        Presets.IsEnabled = !Prompt.IsReadOnly;
        UpdateSubmitState();
    }

    private void UpdateSubmitState()
    {
        Send.IsEnabled = !_closed && (Busy ? !_operation!.IsCancellationRequested :
            !_restoring && !_composing && (!_connection.Connected || !string.IsNullOrWhiteSpace(Prompt.Text)));
    }

    private void StopOperation()
    {
        if (_operation is not { IsCancellationRequested: false } operation) return;
        Send.IsEnabled = false;
        operation.Cancel();
    }

    private void ComposerClick(object sender, RoutedEventArgs e)
    {
        if (!Send.IsEnabled || !Send.IsVisible) return;
        if (Busy) StopOperation();
        else Send_Click(sender, e);
    }

    private void PromptKeyDown(object sender, KeyEventArgs e)
    {
        if (e.OriginalSource != Prompt || !Prompt.IsVisible || _composing || e.Key != Key.Enter) return;
        var modifiers = e.KeyboardDevice.Modifiers;
        if (modifiers == ModifierKeys.Shift)
        {
            e.Handled = true;
            if (Prompt.IsReadOnly || e.IsRepeat) return;
            int position = Prompt.SelectionStart;
            string newline = Environment.NewLine;
            if (Prompt.Text.Length - Prompt.SelectionLength + newline.Length > Prompt.MaxLength) return;
            Prompt.SelectedText = newline;
            Prompt.CaretIndex = position + newline.Length;
            return;
        }
        if (modifiers is not (ModifierKeys.None or ModifierKeys.Control)) return;
        e.Handled = true;
        if (e.IsRepeat || Busy || !Send.IsEnabled || string.IsNullOrWhiteSpace(Prompt.Text)) return;
        SendQuestion(false);
    }
}
