using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace L1Browser;

public partial class NotebookWindow
{
    private sealed record Word(int Start, string Value);
    private sealed record Mark(Word Word, Rect Bounds);
    private sealed record Press(Mark Mark, Point Point, int Start, int Length);
    private static readonly Regex Tokens = new(@"[\p{L}\p{M}\d_]+(?:['’][\p{L}\p{M}\d_]+)*", RegexOptions.CultureInvariant);

    private readonly DispatcherTimer _spellTimer = new(DispatcherPriority.Background);
    private readonly List<Mark> _marks = [];
    private CancellationTokenSource? _checking, _suggesting;
    private Press? _pressed, _choice;

    private void ConnectSpelling()
    {
        _spellTimer.Tick += CheckVisibleWords;
        Editor.Loaded += ShowDictionaryStatus;
        Editor.TextChanged += (_, _) => ResetSpelling();
        Editor.SizeChanged += (_, _) => ResetSpelling();
        Editor.IsVisibleChanged += (_, _) => ResetSpelling();
        Editor.Loaded += (_, _) => ResetSpelling();
        Editor.Unloaded += (_, _) => StopSpelling();
        Editor.AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler((_, _) => ResetSpelling()));
        Editor.SelectionChanged += (_, _) => DismissSpelling();
        Editor.LostKeyboardFocus += (_, _) => DismissSpelling();
        Surface.PreviewMouseDown += (_, e) =>
        {
            if (e.OriginalSource is DependencyObject target && !SpellingMenu.IsAncestorOf(target)) DismissSpelling();
        };
        Editor.PreviewMouseLeftButtonDown += StartWordClick;
        Editor.AddHandler(MouseLeftButtonUpEvent, new MouseButtonEventHandler(FinishWordClick), true);
    }

    private async void ShowDictionaryStatus(object sender, RoutedEventArgs e)
    {
        Editor.Loaded -= ShowDictionaryStatus;
        Count.ToolTip = await LocalSpelling.AvailabilityAsync() switch
        {
            (true, true) => "Орфография Windows · русский и английский. Нажмите на подчёркнутое слово для замены.",
            (true, false) => "Орфография Windows · русский. Английский словарь недоступен.",
            (false, true) => "Орфография Windows · английский. Русский словарь недоступен.",
            _ => "Орфография недоступна. Установите русские или английские языковые компоненты Windows."
        };
    }

    private void StopSpelling()
    {
        _spellTimer.Stop();
        _checking?.Cancel();
        _checking?.Dispose();
        _checking = null;
        _pressed = null;
        DismissSpelling();
        _marks.Clear();
        SpellingMarks.Data = null;
    }

    private void ResetSpelling()
    {
        StopSpelling();
        if (!Editor.IsLoaded || !Editor.IsVisible || Editor.IsReadOnly || Editor.Text.Length < 2) return;
        _spellTimer.Interval = TimeSpan.FromMilliseconds(190);
        _spellTimer.Start();
    }

    private static List<Word> VisibleWords(string text, int start, int end)
    {
        const int limit = 16_384;
        // Include words clipped at either viewport edge, never guess at a cut-off token.
        int offset = Math.Max(0, start - 65);
        int length = Math.Min(limit, Math.Min(text.Length, end + 65) - offset);
        var words = new List<Word>();
        foreach (var token in Tokens.EnumerateMatches(text.AsSpan(offset, length)))
        {
            int index = offset + token.Index;
            if (index > end || words.Count >= 2048) break;
            if (index + token.Length <= start || token.Length is < 2 or > 64 ||
                token.Index == 0 && offset > 0 || token.Index + token.Length == length && offset + length < text.Length)
                continue;
            if (index > 0 && text[index - 1] is '/' or '@' or '\\' ||
                index + token.Length < text.Length && text[index + token.Length] is '/' or '@' or '\\') continue;
            words.Add(new(index, text.Substring(index, token.Length)));
        }
        return words;
    }

    private async void CheckVisibleWords(object? sender, EventArgs e)
    {
        _spellTimer.Stop();
        if (!Editor.IsVisible || !Editor.IsMeasureValid || Editor.ActualWidth <= 0 || Editor.ActualHeight <= 0) return;
        // TextBox line offsets can disagree with UTF-16 offsets after consecutive CRLFs.
        // Use the same character geometry for viewport, hit testing and underlining.
        int start = Editor.GetCharacterIndexFromPoint(new Point(0, 0), true);
        int end = Editor.GetCharacterIndexFromPoint(new Point(Editor.ActualWidth - 1, Editor.ActualHeight - 1), true) + 1;
        if (start < 0 || end <= start) return;
        var words = VisibleWords(Editor.Text, start, end);
        if (words.Count == 0) return;

        _checking = new();
        var token = _checking.Token;
        try
        {
            var errors = await LocalSpelling.ErrorsAsync(words.Select(w => w.Value), token);
            if (token.IsCancellationRequested || !Editor.IsVisible || errors.Count == 0) return;
            DrawMarks(words.Where(word => errors.Contains(word.Value)));
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
    }

    private void DrawMarks(IEnumerable<Word> words)
    {
        var path = new StreamGeometry();
        using (var drawing = path.Open())
        {
            foreach (var word in words)
            {
                int from = word.Start, end = from + word.Value.Length;
                // A long word can wrap in a narrow docked pane.
                while (from < end)
                {
                    Rect left = Editor.GetRectFromCharacterIndex(from);
                    int next = end;
                    Rect right = Editor.GetRectFromCharacterIndex(next - 1, true);
                    if (right.Top != left.Top)
                    {
                        next = from + 1;
                        while (next < end && Editor.GetRectFromCharacterIndex(next).Top == left.Top) next++;
                        right = Editor.GetRectFromCharacterIndex(next - 1, true);
                    }
                    from = next;
                    if (left.IsEmpty || right.IsEmpty || right.X <= left.X || left.Bottom < 0 || left.Top > Editor.ActualHeight)
                        continue;

                    _marks.Add(new(word, new Rect(left.TopLeft, right.BottomLeft)));
                    double y = left.Bottom - 1.5;
                    drawing.BeginFigure(new(left.X, y), false, false);
                    for (double x = left.X; x + 3 <= right.X; x += 4)
                    {
                        drawing.QuadraticBezierTo(new(x + 1, y - 2), new(x + 2, y), true, true);
                        drawing.QuadraticBezierTo(new(x + 3, y + 2), new(x + 4, y), true, true);
                    }
                }
            }
        }
        path.Freeze();
        SpellingMarks.Data = path;
    }

    private void StartWordClick(object sender, MouseButtonEventArgs e)
    {
        _pressed = null;
        if (e.ClickCount != 1 || Keyboard.Modifiers != ModifierKeys.None || Editor.IsReadOnly) return;
        var point = e.GetPosition(Editor);
        if (_marks.Find(m => m.Bounds.Contains(point)) is { } hit)
            _pressed = new(hit, point, Editor.SelectionStart, Editor.SelectionLength);
    }

    private void FinishWordClick(object sender, MouseButtonEventArgs e)
    {
        var press = _pressed;
        _pressed = null;
        if (press == null || !Editor.IsKeyboardFocused || Editor.SelectionLength != 0 ||
            Keyboard.Modifiers != ModifierKeys.None) return;
        var point = e.GetPosition(Editor);
        var movement = point - press.Point;
        if (!press.Mark.Bounds.Contains(point) || Math.Abs(movement.X) >= SystemParameters.MinimumHorizontalDragDistance ||
            Math.Abs(movement.Y) >= SystemParameters.MinimumVerticalDragDistance) return;
        OpenSpelling(press);
    }

    private async void OpenSpelling(Press press)
    {
        DismissSpelling();
        _choice = press;
        _suggesting = new();
        var token = _suggesting.Token;
        string[] values;
        try { values = await LocalSpelling.SuggestAsync(press.Mark.Word.Value, token); }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { return; }
        if (token.IsCancellationRequested || !ReferenceEquals(_choice, press)) return;
        double width = SpellingLayer.ActualWidth - 14;
        if (width < 45) { DismissSpelling(); return; }
        foreach (string value in values)
        {
            var item = new Button
            {
                Style = (Style)Surface.FindResource("Action"), Focusable = false, Content = value,
                Foreground = (Brush)Surface.FindResource("Mint"), ToolTip = value,
                Height = 27, FontSize = 14
            };
            item.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            if (item.DesiredSize.Width > width && SpellingChoices.Children.Count > 0) break;
            double used = item.DesiredSize.Width;
            item.MaxWidth = width;
            item.Click += (_, _) => ReplaceWord(press, value);
            SpellingChoices.Children.Add(item);
            width -= used;
            if (width < 30) break;
        }
        if (SpellingChoices.Children.Count == 0)
            SpellingChoices.Children.Add(new TextBlock { Text = "Нет вариантов", Margin = new(7, 4, 7, 4) });

        SpellingMenu.Visibility = Visibility.Visible;
        SpellingMenu.Measure(new Size(SpellingLayer.ActualWidth, SpellingLayer.ActualHeight));
        var origin = Editor.TranslatePoint(press.Mark.Bounds.TopLeft, SpellingLayer);
        Canvas.SetLeft(SpellingMenu, Math.Clamp(origin.X - 8, 0, Math.Max(0, SpellingLayer.ActualWidth - SpellingMenu.DesiredSize.Width)));
        Canvas.SetTop(SpellingMenu, Math.Max(0, origin.Y - SpellingMenu.DesiredSize.Height - 5));
    }

    private bool DismissSpelling(bool restore = false)
    {
        if (_choice is not { } choice) return false;
        _choice = null;
        _suggesting?.Cancel();
        _suggesting?.Dispose();
        _suggesting = null;
        SpellingMenu.Visibility = Visibility.Collapsed;
        SpellingChoices.Children.Clear();
        if (restore) Editor.Select(choice.Start, choice.Length);
        return true;
    }

    private void ReplaceWord(Press press, string value)
    {
        if (!ReferenceEquals(_choice, press) || !Editor.IsKeyboardFocused || Editor.IsReadOnly || !Editor.IsVisible) return;
        var word = press.Mark.Word;
        DismissSpelling();
        if (word.Start + word.Value.Length > Editor.Text.Length ||
            !Editor.Text.AsSpan(word.Start, word.Value.Length).SequenceEqual(word.Value)) return;

        int Move(int index) => index <= word.Start ? index :
            index < word.Start + word.Value.Length ? word.Start + Math.Min(index - word.Start, value.Length) :
            index + value.Length - word.Value.Length;

        using (Editor.DeclareChangeBlock())
        {
            Editor.Select(word.Start, word.Value.Length);
            Editor.SelectedText = value;
            int start = Move(press.Start);
            Editor.Select(start, Move(press.Start + press.Length) - start);
        }
    }
}
