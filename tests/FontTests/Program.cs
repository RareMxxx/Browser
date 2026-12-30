using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using L1Browser;

internal static class Program
{
    private static void Check(bool success, string scenario)
    {
        if (!success) throw new InvalidOperationException(scenario);
    }

    private static IEnumerable<GlyphRun> Runs(Drawing? drawing)
    {
        if (drawing is GlyphRunDrawing glyph) yield return glyph.GlyphRun;
        if (drawing is DrawingGroup group)
            foreach (var child in group.Children)
                foreach (var run in Runs(child)) yield return run;
    }

    private static IEnumerable<GlyphRun> Rendered(Visual visual)
    {
        foreach (var run in Runs(VisualTreeHelper.GetDrawing(visual))) yield return run;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(visual); i++)
            if (VisualTreeHelper.GetChild(visual, i) is Visual child)
                foreach (var run in Rendered(child)) yield return run;
    }

    [STAThread]
    private static void Main()
    {
        // Load the actual compiled application dictionary without starting a browser or dispatcher loop.
        var app = new App();
        app.InitializeComponent();
        var family = (FontFamily)app.FindResource("UiFont");
        Console.WriteLine($"UiFont: {family.Source} base={family.BaseUri}");
        var stack = new StackPanel { Background = new SolidColorBrush(Color.FromRgb(17, 21, 29)) };
        var faces = new[]
        {
            ("Regular", 400, FontStyles.Normal), ("SemiBold", 600, FontStyles.Normal),
            ("Bold", 700, FontStyles.Normal), ("Italic", 400, FontStyles.Italic),
            ("BoldItalic", 700, FontStyles.Italic)
        };
        const string letters = "АБВГДЕЁЖЗИЙКЛМНОПРСТУФХЦЧШЩЪЫЬЭЮЯабвгдеёжзийклмнопрстуфхцчшщъыьэюя";
        foreach (var (name, weight, style) in faces)
        {
            var text = new TextBlock { Text = $"{weight}   {name}   Съешь ещё этих мягких французских булок",
                FontWeight = FontWeight.FromOpenTypeWeight(weight), FontStyle = style, FontSize = 21,
                Foreground = Brushes.White, Margin = new Thickness(18, 8, 8, 8) };
            text.SetResourceReference(TextBlock.FontFamilyProperty, "UiFont");
            stack.Children.Add(text);
        }
        var emoji = new TextBlock { Text = "😀", FontSize = 24, Margin = new Thickness(18, 4, 0, 4), Foreground = Brushes.White };
        emoji.SetResourceReference(TextBlock.FontFamilyProperty, "UiFont");
        stack.Children.Add(emoji);
        var icon = new Button { Content = "\uE710", HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(14, 0, 0, 6) };
        stack.Children.Add(icon);
        var markdown = (StackPanel)AnalysisMarkdown.Render("```cs\nvar sample = 42;\n```");
        stack.Children.Add(markdown);
        stack.Measure(new Size(740, 400));
        int height = (int)Math.Ceiling(stack.DesiredSize.Height);
        stack.Arrange(new Rect(0, 0, 740, height));
        stack.UpdateLayout();
        var image = new RenderTargetBitmap(740, height, 96, 96, PixelFormats.Pbgra32);
        image.Render(stack);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(image));
        string path = Path.Combine(Path.GetTempPath(), $"L1-Fonts-{Guid.NewGuid():N}.png");
        using (var file = File.Create(path)) encoder.Save(file);
        Console.WriteLine(path);

        for (int i = 0; i < faces.Length; i++)
        {
            var (name, weight, style) = faces[i];
            var runs = Rendered(stack.Children[i]).ToArray();
            Check(runs.Length != 0, "Missing glyph runs");
            foreach (var run in runs)
            {
                var face = run.GlyphTypeface;
                var uri = face.FontUri;
                Console.WriteLine($"{name}: {uri} {face.Weight} {face.Style} {face.StyleSimulations}");
                Check(uri.Scheme == "pack" && uri.AbsoluteUri.EndsWith($"/Assets/Fonts/Roboto-{name}.ttf", StringComparison.OrdinalIgnoreCase),
                    "Expected embedded Roboto-" + name);
                Check(face.Weight.ToOpenTypeWeight() == weight && face.Style == style && face.StyleSimulations == StyleSimulations.None, "Synthetic or wrong face");
                Check(letters.All(c => face.CharacterToGlyphMap.TryGetValue(c, out ushort index) && index != 0) &&
                    run.GlyphIndices.All(index => index != 0), "Cyrillic coverage");
            }
        }
        var symbol = Rendered(emoji).Single();
        Console.WriteLine($"Emoji: {symbol.GlyphTypeface.FontUri}");
        Check(symbol.GlyphTypeface.FamilyNames.Values.Contains("Segoe UI Emoji") && symbol.GlyphIndices.All(g => g != 0), "Emoji fallback");
        var glyph = Rendered(icon).First();
        Console.WriteLine($"Icon: {glyph.GlyphTypeface.FontUri}");
        Check(glyph.GlyphTypeface.FamilyNames.Values.Any(n => n is "Segoe Fluent Icons" or "Segoe MDL2 Assets") &&
            glyph.GlyphIndices.All(g => g != 0), "Button icon");
        var code = (StackPanel)markdown.Children[0];
        var copy = ((DockPanel)code.Children[0]).Children[0];
        Check(Rendered(copy).Any(r => r.GlyphTypeface.FontUri.Scheme == "pack"), "Copy button font");
        var mono = Rendered(code.Children[1]).First().GlyphTypeface;
        Console.WriteLine($"Code: {mono.FontUri}");
        Check(mono.FamilyNames.Values.Any(n => n is "Consolas" or "Courier New"), "Code font");
        using var license = new StreamReader(Application.GetResourceStream(new Uri("/L1Browser;component/Assets/Fonts/OFL.txt", UriKind.Relative)).Stream);
        Check(license.ReadToEnd().Contains("SIL OPEN FONT LICENSE"), "Missing license");
        Console.WriteLine("Passed embedded Roboto, Cyrillic, emoji, icons and OFL.");
    }
}
