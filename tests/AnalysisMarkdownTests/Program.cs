using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using L1Browser;

internal static class Program
{
    private static void Check(bool success, string scenario)
    {
        if (!success) throw new InvalidOperationException(scenario);
    }

    [STAThread]
    private static void Main(string[] args)
    {
        const string answer = """
            ## Итоги недели
            **Спрос** вырос на *12%*. Для сверки используйте `id`.

            - Перепроверьте итог
            2. Сравните с прошлой неделей
            > Обновлено вчера

            | Регион | Заказы | Сумма | Источник |
            | :--- | :---: | ---: | --- |
            | Север | 222 | 15 030 ₽ | A\|B |
            | Юг | 145 | 11 700 ₽ | `left|right` |

            ```csharp
            var message = "<Button Click='Never' />";
                Console.WriteLine(message);
            ```
            """;

        foreach (int width in new[] { 245, 350, 730 })
        {
            var result = AnalysisMarkdown.Render(answer);
            var host = new ScrollViewer
            {
                Content = result, Background = new SolidColorBrush(Color.FromRgb(23, 30, 41)),
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                Padding = new Thickness(5), FontFamily = new FontFamily("Segoe UI")
            };
            const int height = 560;
            // A conversation box must ignore the application's implicit text input template.
            host.Resources[typeof(TextBox)] = new Style(typeof(TextBox))
            {
                Setters = { new Setter(Control.TemplateProperty, new ControlTemplate(typeof(TextBox))) }
            };
            host.Measure(new Size(width, height));
            host.Arrange(new Rect(0, 0, width, height));
            host.UpdateLayout();
            Check(result.ActualWidth <= width && result.ActualHeight > 155, "Answer layout");
            var rows = ((StackPanel)result).Children;
            Check(rows.Count == 7 && rows[0] is TextBlock { Text: "Итоги недели", FontSize: 18 }, "Heading");
            var runs = ((TextBlock)rows[1]).Inlines.Cast<Run>().ToArray();
            Check(runs.Any(x => x.Text == "Спрос" && x.FontWeight == FontWeights.Bold) &&
                runs.Any(x => x.Text == "12%" && x.FontStyle == FontStyles.Italic) &&
                runs.Any(x => x.Text == "id" && x.FontFamily.Source.Contains("Consolas")), "Inline styles");
            Check(rows[2] is DockPanel && rows[3] is DockPanel && rows[4] is Border, "List and quote");
            var table = (ScrollViewer)rows[5];
            var grid = (Grid)table.Content;
            Check(grid.Children.Count == 12 && grid.RowDefinitions.Count == 3 && grid.ColumnDefinitions.Count == 4, "Table");
            var cells = grid.Children.Cast<Border>().Select(b => (TextBlock)b.Child).ToArray();
            Check(cells[7].Text == "A|B" && cells[11].Inlines.FirstInline is Run { Text: "left|right" } &&
                cells[6].TextAlignment == TextAlignment.Right,
                "Table escaping and alignment");
            var block = (StackPanel)rows[6];
            var code = (TextBox)block.Children[1];
            Check(((DockPanel)block.Children[0]).Children[0] is Button { Content: "Копировать", IsEnabled: true } &&
                code.IsReadOnly && code.Text.ReplaceLineEndings("\n") ==
                "var message = \"<Button Click='Never' />\";\n    Console.WriteLine(message);", "Code and indentation");
            if (width == 245) Check(table.ScrollableWidth > 0 && code.ExtentWidth > code.ViewportWidth, "Horizontal overflow");
            if (width == 730) Check(table.ScrollableWidth == 0 && code.ExtentWidth <= code.ViewportWidth, "Wide columns");
            int wheels = 0;
            host.AddHandler(Mouse.MouseWheelEvent, new MouseWheelEventHandler((_, _) => wheels++), true);
            code.RaiseEvent(new MouseWheelEventArgs(Mouse.PrimaryDevice, 0, -120)
                { RoutedEvent = Mouse.PreviewMouseWheelEvent });
            Check(wheels == 1, "Short code lets the conversation scroll");

            if (args is ["--preview"])
            {
                var image = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
                image.Render(host);
                var output = new PngBitmapEncoder();
                output.Frames.Add(BitmapFrame.Create(image));
                using var file = File.Create(Path.Combine(Path.GetTempPath(), $"markdown-{width}.png"));
                output.Save(file);
            }
        }

        const string inert = "![alt](https://example.invalid/a.png) <Image Source='file:///a' /> [run](javascript:alert())";
        Check(((StackPanel)AnalysisMarkdown.Render(inert)).Children[0] is TextBlock { Text: inert }, "Inert markup");
        var fenced = (StackPanel)AnalysisMarkdown.Render("~~~~text\r\n  a\r\n~~~\r\n  b");
        Check(((StackPanel)fenced.Children[0]).Children[1] is TextBox box &&
            box.Text.ReplaceLineEndings("\n") == "  a\n~~~\n  b", "Unclosed fence");
        string oversized = new('X', 120_001);
        Check(AnalysisMarkdown.Render(oversized) is ListBox plain && string.Concat(plain.Items.Cast<object>()) == oversized, "Long text fallback");
        var bounded = (StackPanel)AnalysisMarkdown.Render(string.Concat(Enumerable.Repeat("* Test\n", 1_000)) + "last");
        Check(bounded.Children.Count <= 241 && bounded.Children[^1] is TextBox tail && tail.Text.EndsWith("last"), "Block limit");
        var many = (StackPanel)AnalysisMarkdown.Render(string.Concat(Enumerable.Repeat("**x** ", 8_000)) + "end");
        Check(many.Children[0] is TextBlock styled && styled.Inlines.Count < 1600 &&
            styled.Inlines.LastInline is Run run && run.Text.EndsWith("end"), "Run limit");
        var largeTable = (StackPanel)AnalysisMarkdown.Render("|a|b|\n|---|---|\n" +
            string.Concat(Enumerable.Repeat("|col 1|col 2|\n", 1_000)) + "last");
        Check(largeTable.Children[0] is ScrollViewer { Content: Grid boundedGrid } &&
            boundedGrid.Children.Count <= 300 && largeTable.Children[^1] is TextBox rest &&
            rest.Text.EndsWith("last"), "Bounded table and intact tail");
        LiveMarkdown(inert);
        Console.WriteLine("Analysis Markdown WPF tests passed (245, 350, 730 DIP).");
    }

    private static void LiveMarkdown(string inert)
    {
        var host = new StackPanel();
        var view = new ScrollViewer
        {
            Content = host, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto
        };
        void Layout(int width = 350)
        {
            view.Measure(new Size(width, 180));
            view.Arrange(new Rect(0, 0, width, 180));
            view.UpdateLayout();
        }
        string? copied = null;
        var stream = new AnalysisMarkdown.Live(host, text => copied = text);
        const string prefix = "## Итог\r\n**заголовко**\n- Один\n2. Два\n|А|Б|\n|-|-|\n|1|2|\n~~~~js\n  const a";
        foreach (char c in prefix) stream.Append(c.ToString());
        var rows = host.Children;
        Check(rows.Count == 6 && rows[0] is TextBlock { Text: "Итог", FontSize: 18 }
            && rows[1] is TextBlock { Inlines.FirstInline: Run { Text: "заголовко" } bold }
            && bold.FontWeight == FontWeights.Bold && rows[2] is DockPanel && rows[3] is DockPanel
            && rows[4] is ScrollViewer { Content: Grid { Children.Count: 4 } }, "Live paragraphs, list and table");
        var block = (StackPanel)rows[5];
        var code = (TextBox)block.Children[1];
        Layout();
        code.Select(2, 5);
        view.ScrollToVerticalOffset(33);
        Layout();
        double offset = view.VerticalOffset;
        foreach (var part in new[] { " = 1;\r", "\n~", "~~\n", "  ", "b\n~", "~~~", "\n", inert })
            stream.Append(part);
        Layout();
        Check(offset > 0 && view.VerticalOffset == offset, "Manual scroll preserved");
        Check(rows[5] == block && code.SelectedText == "const" && code.Text.ReplaceLineEndings("\n") ==
            "  const a = 1;\n~~~\n  b" && ((DockPanel)block.Children[0]).Children[0] is Button { IsEnabled: true },
            "Live code copy source and selection");
        var copy = (Button)((DockPanel)block.Children[0]).Children[0];
        copy.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(copied?.ReplaceLineEndings("\n") == "  const a = 1;\n~~~\n  b", "Copy updated code");
        Check(rows[6] is TextBlock plain && plain.Text == inert, "Inert HTML, images and unsafe links");
        foreach (int width in new[] { 245, 730, 350 }) Layout(width);
        Check(code.SelectedText == "const" && host.ActualWidth <= 350, "Resize preserves selection");

        host.Children.Clear();
        stream = new(host);
        stream.Append(string.Concat(Enumerable.Repeat("- Test\n", 550)));
        stream.Append("last");
        Check(rows.Count == 241 && rows[^1] is ListBox tail && string.Concat(tail.Items.Cast<object>()).EndsWith("last"), "Live block limit");

        const string link = "[Справка](https://example.invalid/docs)";
        host.Children.Clear();
        stream = new(host);
        stream.Append(link[..10]);
        stream.Append(link[10..]);
        foreach (var panel in new[] { host, (StackPanel)AnalysisMarkdown.Render(link) })
            Check(panel.Children[0] is TextBlock { Inlines.FirstInline: Run { Text: "Справка (https://example.invalid/docs)" } },
                "Inert link with visible destination");

        foreach (string sample in new[] { "x", "Итог анализа по заявке. Для уточнения свяжитесь с отделом продаж. ", "Выполнено\n" })
        {
            host.Children.Clear();
            stream = new(host);
            string body = string.Concat(Enumerable.Repeat(sample, 524288 / sample.Length + 1))[..524288];
            var timer = System.Diagnostics.Stopwatch.StartNew();
            for (int i = 0; i < 1024; i++) stream.Append(body.Substring(i * 512, 512));
            long append = timer.ElapsedMilliseconds;
            Layout();
            timer.Stop();
            var box = (ListBox)rows[^1];
            Check(rows.Count == 1 && string.Concat(box.Items.Cast<object>()) == body, "Complete large response");
            Check(box.ItemContainerGenerator.ContainerFromIndex(0) is ListBoxItem { Content: TextBox first }
                && body.StartsWith(first.Text) && box.ItemContainerGenerator.ContainerFromIndex(130) == null,
                "Virtualized large text");
            box.ScrollIntoView(box.Items[^1]);
            Layout();
            Check(box.ItemContainerGenerator.ContainerFromIndex(box.Items.Count - 1) is ListBoxItem { Content: TextBox last }
                && body.EndsWith(last.Text), "Last visible slice");
            Console.WriteLine($"524288 chars, {sample.Length}-char sample, 1024 batches in {append} ms, " +
                $"{timer.ElapsedMilliseconds} ms including first WPF layout.");
        }
    }
}
