using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;

namespace L1Browser;

// Model output only becomes text in native controls. Never parse XAML/HTML, resolve URLs or load images.
internal static partial class AnalysisMarkdown
{
    private const int MaxCharacters = 120_000, MaxNewlines = 2_000, MaxBlocks = 240, InitialBudget = 1_500;
    private static readonly Brush Ink = ColorBrush(0xE2, 0xEA, 0xF5);
    private static readonly Brush Mint = ColorBrush(0x92, 0xE7, 0xCE);
    private static readonly Brush Panel = ColorBrush(0x10, 0x16, 0x1F);
    private static readonly Brush Slate = ColorBrush(0x29, 0x34, 0x45);
    private static readonly FontFamily Mono = new("Consolas, Courier New");
    private static readonly Regex Markup = new(
        @"`[^`\n]+`|\*\*[^*\n]+\*\*|__[^_\n]+__|~~[^~\n]+~~|\*[^*\n]+\*|\b_[^_\n]+_\b|\[[^\]\n]+\]\(https?://[^\s()]+\)",
        RegexOptions.NonBacktracking);
    private static readonly Regex ListItem = new(@"^([-+*]|\d{1,9}[.)])\s+", RegexOptions.NonBacktracking);

    private static Brush ColorBrush(byte red, byte green, byte blue)
    {
        var brush = new SolidColorBrush(Color.FromRgb(red, green, blue));
        brush.Freeze();
        return brush;
    }

    internal static FrameworkElement Render(string text, Action<string>? writeClipboard = null)
    {
        // Bound both parsing and layout costs. Preserve the full original response for long answers.
        if (text.Length > MaxCharacters || text.AsSpan().Count('\n') > MaxNewlines) return new LongText(text);
        string[] lines = text.ReplaceLineEndings("\n").Split('\n');
        var result = new StackPanel();
        int budget = InitialBudget;
        for (int i = 0; i < lines.Length;)
        {
            string line = lines[i].Trim();
            if (line.Length == 0) { i++; continue; }
            if (budget <= 0 || result.Children.Count >= MaxBlocks)
            {
                string tail = string.Join('\n', lines[i..]);
                result.Children.Add(tail.Length > 16_384 ? new LongText(tail) : Plain(tail));
                break;
            }

            FrameworkElement block;
            if (Fence(line) is { } fence)
            {
                int first = ++i;
                while (i < lines.Length && !Closes(lines[i], fence)) i++;
                block = Code(line[fence.Length..].Trim(), string.Join('\n', lines[first..i]), writeClipboard, out _);
                if (i < lines.Length) i++;
                budget -= 12;
            }
            else if (line.Contains('|') && i + 1 < lines.Length &&
                     Table(lines, ref i, ref budget) is { } table) block = table;
            else
            {
                block = Paragraph(lines[i++], ref budget);
                budget -= 3;
            }
            block.Margin = new Thickness(0, 0, 0, 8);
            result.Children.Add(block);
        }
        return result;
    }

    private static string? Fence(string line)
    {
        if (!line.StartsWith("```") && !line.StartsWith("~~~")) return null;
        int length = 3;
        while (length < line.Length && line[length] == line[0]) length++;
        return line[..length];
    }

    private static bool Closes(ReadOnlySpan<char> line, string fence)
    {
        line = line.Trim();
        return line.Length >= fence.Length && line.Trim(fence[0]).IsEmpty;
    }

    private static FrameworkElement Paragraph(string raw, ref int budget)
    {
        string line = raw.Trim();
        int hashes = 0;
        while (hashes < line.Length && line[hashes] == '#') hashes++;
        if (hashes is >= 1 and <= 6 && hashes < line.Length && line[hashes] == ' ')
        {
            var title = Formatted(line[hashes..].TrimStart(), ref budget);
            title.FontSize = hashes switch { 1 => 20, 2 => 18, _ => 16 };
            title.FontWeight = FontWeights.SemiBold;
            return title;
        }
        if (line is "---" or "***" or "___") return new Border { Height = 1, Background = Slate };
        if (line.StartsWith('>'))
            return new Border
            {
                BorderThickness = new Thickness(3, 0, 0, 0), BorderBrush = Mint,
                Padding = new Thickness(9, 2, 0, 2), Child = Formatted(line[1..].TrimStart(), ref budget)
            };
        var item = ListItem.Match(line);
        if (!item.Success) return Formatted(line, ref budget);
        var row = new DockPanel();
        row.Children.Add(new TextBlock
        {
            Text = char.IsDigit(line[0]) ? item.Groups[1].Value : "•",
            Margin = new Thickness(3 + Math.Min(6, raw.Length - raw.TrimStart().Length) * 6, 0, 7, 0),
            Foreground = Mint, FontSize = 14
        });
        row.Children.Add(Formatted(line[item.Length..], ref budget));
        return row;
    }

    private static TextBlock Formatted(string text, ref int budget)
    {
        var block = new TextBlock { Foreground = Ink, FontSize = 14, TextWrapping = TextWrapping.Wrap };
        int cursor = 0;
        foreach (Match match in Markup.Matches(text))
        {
            if (budget <= 0) break;
            string token = match.Value;
            if (token[0] == '[' && match.Index > 0 && text[match.Index - 1] == '!') continue;
            if (match.Index > cursor) block.Inlines.Add(new Run(text[cursor..match.Index]));
            int n = token[0] == token[1] ? 2 : 1;
            var run = new Run(token[n..^n]);
            if (token[0] == '[')
            {
                // Show the actual destination as inert text. Never create a Hyperlink.
                int end = token.IndexOf(']');
                run.Text = token[1..end] + " " + token[(end + 1)..];
                run.Foreground = Mint;
            }
            else if (token[0] == '`') { run.FontFamily = Mono; run.Background = Slate; run.Foreground = Mint; }
            else if (token[0] == '~') run.TextDecorations = TextDecorations.Strikethrough;
            else if (n == 2) run.FontWeight = FontWeights.Bold;
            else run.FontStyle = FontStyles.Italic;
            block.Inlines.Add(run);
            cursor = match.Index + match.Length;
            budget -= 2;
        }
        if (cursor == 0) block.Text = text;
        else if (cursor < text.Length) block.Inlines.Add(new Run(text[cursor..]));
        return block;
    }

    private static string[] Cells(string line)
    {
        var cells = new List<string>();
        var cell = new StringBuilder();
        bool code = false;
        var row = line.AsSpan().Trim();
        if (row.StartsWith("|")) row = row[1..];
        for (int j = 0; j < row.Length; j++)
        {
            if (row[j] == '\\' && j + 1 < row.Length && row[j + 1] == '|') { cell.Append('|'); j++; continue; }
            if (row[j] == '`') code = !code;
            if (row[j] != '|' || code) { cell.Append(row[j]); continue; }
            cells.Add(cell.ToString().Trim());
            cell.Clear();
            if (cells.Count > 16) return [];
        }
        if (cell.Length != 0) cells.Add(cell.ToString().Trim());
        return cells.ToArray();
    }

    private static FrameworkElement? Table(string[] lines, ref int i, ref int budget)
    {
        if (BeginTable(lines[i], lines[i + 1], ref budget) is not { } table) return null;
        i += 2;
        while (i < lines.Length && budget > 0 && table.Add(lines[i], ref budget)) i++;
        return table;
    }

    private static TableViewer? BeginTable(string first, string second, ref int budget)
    {
        if (!second.Contains('|')) return null;
        var dividers = Cells(second);
        if (dividers.Length == 0 || dividers.Any(s => s.Trim(':') is not { Length: > 0 } d || d.Trim('-').Length != 0))
            return null;
        var header = Cells(first);
        if (header.Length != dividers.Length) return null;
        var table = new TableViewer(dividers);
        table.AddRow(header, ref budget);
        return table;
    }

    private sealed class TableViewer : ScrollViewer
    {
        private readonly string[] dividers;
        private readonly Grid grid = new();

        internal TableViewer(string[] alignment)
        {
            dividers = alignment;
            foreach (var _ in dividers) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Content = grid;
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto;
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled;
        }

        internal bool Add(string line, ref int budget)
        {
            if (!line.Contains('|')) return false;
            var cells = Cells(line);
            if (cells.Length != dividers.Length) return false;
            AddRow(cells, ref budget);
            return true;
        }

        internal void AddRow(string[] cells, ref int budget)
        {
            int row = grid.RowDefinitions.Count;
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            for (int col = 0; col < cells.Length; col++)
            {
                var cell = Formatted(cells[col], ref budget);
                cell.FontSize = 13;
                cell.Padding = new Thickness(9, 6, 9, 6);
                cell.MinWidth = 68;
                cell.MaxWidth = 206;
                cell.TextAlignment = !dividers[col].EndsWith(':') ? TextAlignment.Left :
                    dividers[col].StartsWith(':') ? TextAlignment.Center : TextAlignment.Right;
                if (row == 0) { cell.FontWeight = FontWeights.SemiBold; cell.Foreground = Mint; }
                var tile = new Border
                {
                    Background = row == 0 ? Slate : Panel, Margin = new Thickness(0, 0, 1, 1), Child = cell
                };
                Grid.SetColumn(tile, col);
                Grid.SetRow(tile, row);
                grid.Children.Add(tile);
                budget -= 5;
            }
        }

        // Let wheel input over a table continue to scroll the conversation.
        protected override void OnMouseWheel(MouseWheelEventArgs e) { }
    }

    private static TextBox Plain(string text)
    {
        // The application-wide TextBox template hides both scroll bars.
        var box = new TextBox
        {
            Style = null, IsReadOnly = true, IsUndoEnabled = false, MaxHeight = 400, Background = Panel,
            BorderThickness = new Thickness(0), TextWrapping = TextWrapping.Wrap, Foreground = Ink,
            FontSize = 14, Padding = new Thickness(8), VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Text = text
        };
        box.PreviewMouseWheel += (_, e) =>
        {
            if (box.Parent is not UIElement parent || (e.Delta > 0 ? box.VerticalOffset > 0 :
                    box.VerticalOffset + box.ViewportHeight < box.ExtentHeight)) return;
            e.Handled = true;
            parent.RaiseEvent(new MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta)
                { RoutedEvent = Mouse.MouseWheelEvent });
        };
        return box;
    }

    private static FrameworkElement Code(string language, string text, Action<string>? writeClipboard, out TextBox editor)
    {
        var code = editor = Plain(text);
        var copy = new Button
        {
            Content = "Копировать", ToolTip = "Скопировать код",
            FontSize = 12, Padding = new Thickness(8, 0, 8, 0), Height = 27,
            Background = Slate, Foreground = Mint, BorderThickness = new Thickness(0), IsEnabled = text.Length > 0
        };
        copy.SetResourceReference(Control.FontFamilyProperty, "UiFont");
        if (text.Length == 0) code.TextChanged += (_, _) => copy.IsEnabled = true;
        copy.Click += (_, _) =>
        {
            try { (writeClipboard ?? Clipboard.SetText)(code.Text); copy.Content = "Скопировано"; }
            catch (ExternalException) { copy.Content = "Буфер занят"; }
        };
        copy.MouseLeave += (_, _) => copy.Content = "Копировать";
        var bar = new DockPanel { Background = Slate };
        DockPanel.SetDock(copy, Dock.Right);
        bar.Children.Add(copy);
        bar.Children.Add(new TextBlock
        {
            Text = language.Length == 0 ? "Код" : language, TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center, Foreground = Ink, FontFamily = Mono,
            FontSize = 12, Margin = new Thickness(9, 0, 4, 0)
        });
        code.FontFamily = Mono;
        code.FontSize = 13;
        code.TextWrapping = TextWrapping.NoWrap;
        code.HorizontalScrollBarVisibility = ScrollBarVisibility.Auto;
        return new StackPanel { Children = { bar, code } };
    }
}
