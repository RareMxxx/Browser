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
        Check(AnalysisMarkdown.Render(oversized) is TextBox plain && plain.Text == oversized, "Long text fallback");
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
        Console.WriteLine("Analysis Markdown WPF tests passed (245, 350, 730 DIP).");
    }
}
