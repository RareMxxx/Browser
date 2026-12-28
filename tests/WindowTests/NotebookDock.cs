using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using L1Browser;
using Microsoft.Web.WebView2.Core;

internal sealed partial class Suite
{
    private async Task CheckNotebookDock(Window window)
    {
        static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var button = (Button)Get(window, "Dock");
        var toggle = (Button)Get(main, "Notebook");
        var editor = (TextBox)Get(window, "Editor");
        async Task Choose(string label)
        {
            Click(button);
            await Idle();
            var menu = (ContextMenu)Get(main, "_menu");
            var item = menu.Items.OfType<MenuItem>().Single(i => ((string)i.Header).StartsWith(label));
            Check(menu.IsOpen && item.IsVisible && item.IsEnabled, "Dock menu offers " + label);
            menu.IsOpen = false;
            item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            await Idle();
            Check(!window.IsVisible && Window.GetWindow(editor) == main && editor.IsVisible &&
                editor.Text == PendingNote && Clickable(button), "Same editable note in the grid, undock available");
        }

        main.Width = 1180;
        main.Height = 640;
        await Idle();
        var original = Panes[1];
        var core = Core(original);
        await Js(original, "window.keepNotebookTest=42");
        await Choose("Панель 2");
        Check(!original.IsVisible && Panes[0].IsVisible && !View(original)!.IsVisible,
            "Only the selected browser controller is hidden");
        editor.Text += " …";
        Click(toggle);
        await Idle();
        Check(!editor.IsVisible && original.IsVisible && !window.IsVisible, "Toggle reveals the original page");
        Click(toggle);
        await Idle();
        Check(editor.IsVisible && !original.IsVisible && editor.Text == PendingNote + " …",
            "Toggle returns the same draft to the same pane");
        editor.Text = PendingNote;
        Tabs.SelectedIndex = 0;
        await Idle();
        Check(!editor.IsVisible && Panes[0].IsVisible, "Notebook follows its own workspace");
        Tabs.SelectedIndex = 1;
        await Idle();
        Check(editor.IsVisible && !original.IsVisible, "Workspace still has its editor");
        Click(button);
        await Idle();
        Check(window.IsVisible && Window.GetWindow(editor) == window && original.IsVisible &&
            Core(original) == core && await Js(original, "window.keepNotebookTest") == "42",
            "Undocking preserves WebView2, DOM and editor");

        Tabs.SelectedIndex = 0;
        var site = Panes[0];
        await Ready(site, "archive");
        await Choose("Рядом с сайтом");
        Check(site.IsVisible && !Panes[1].IsVisible && (int)Get(Tabs.SelectedItem, "Count") == 2,
            "Create a second slot beside the single site");
        await NotebookSnapshot(site);
        Click(button);
        await Idle();
        Check(window.IsVisible && site.IsVisible && (int)Get(Tabs.SelectedItem, "Count") == 1,
            "Remove only the empty automatically added slot");
        Tabs.SelectedIndex = 1;
        await Idle();
        await Choose("Панель 2");
        Call(Current, "ChangeCount", 1);
        await Idle();
        Check(window.IsVisible && Window.GetWindow(editor) == window && editor.Text == PendingNote,
            "Removing the slot returns the notebook to its own window");
        Call(Current, "ChangeCount", 2);
        await Idle();
        Check(original.IsVisible && Core(original) == core, "Restored slot contains the same page");
        Call(main, "AddTab");
        await Idle();
        await Choose("Панель 1");
        Call(main, "CloseTab", Tabs.SelectedItem);
        await Idle();
        Check(window.IsVisible && Window.GetWindow(editor) == window && editor.Text == PendingNote &&
            NotebookWindows().Length == 1, "Closing the host workspace preserves the only notebook");
        Tabs.SelectedIndex = 1;
        await Idle();
    }

    private async Task NotebookSnapshot(BrowserPane pane)
    {
        // WPF's renderer omits native child windows. Capture the loopback document separately.
        var view = View(pane)!;
        using var stream = new MemoryStream();
        await Core(pane).CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, stream);
        stream.Position = 0;
        var page = BitmapFrame.Create(stream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
        var dpi = VisualTreeHelper.GetDpi(main);
        var bitmap = new RenderTargetBitmap((int)Math.Ceiling(main.ActualWidth * dpi.DpiScaleX),
            (int)Math.Ceiling(main.ActualHeight * dpi.DpiScaleY), dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
        bitmap.Render(main);
        var overlay = new DrawingVisual();
        using (var context = overlay.RenderOpen())
            context.DrawImage(page, view.TransformToAncestor(main).TransformBounds(new Rect(view.RenderSize)));
        bitmap.Render(overlay);
        var image = new PngBitmapEncoder();
        image.Frames.Add(BitmapFrame.Create(bitmap));
        using var file = File.Create(Path.Combine(root, "notebook-beside.png"));
        image.Save(file);
    }
}
