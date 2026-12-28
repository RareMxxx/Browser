using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace L1Browser;

public partial class BrowserPane
{
    private static void Check(bool success, string scenario)
    {
        if (!success) throw new InvalidOperationException(scenario);
        Console.WriteLine("OK " + scenario);
    }

    private static void Press(TextBox box, Key key)
    {
        var args = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(box),
            Environment.TickCount, key) { RoutedEvent = Keyboard.PreviewKeyDownEvent };
        box.RaiseEvent(args);
        if (!args.Handled)
        {
            args.RoutedEvent = Keyboard.KeyDownEvent;
            box.RaiseEvent(args);
        }
        if (!args.Handled) throw new InvalidOperationException("Unhandled key: " + key);
    }

    private void Snapshot()
    {
        var host = (FrameworkElement)Window.GetWindow(this).Content;
        var popup = (FrameworkElement)Suggestions.Child;
        var origin = host.PointFromScreen(popup.PointToScreen(new Point()));
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.DrawRectangle(new VisualBrush(host), null, new Rect(host.RenderSize));
            dc.DrawRectangle(new VisualBrush(popup), null, new Rect(origin, popup.RenderSize));
        }
        var bitmap = new RenderTargetBitmap((int)host.ActualWidth, (int)host.ActualHeight, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var file = File.Create(Path.Combine(App.DataFolder, "suggestions.png"));
        encoder.Save(file);
    }

    private static async Task Until(Func<bool> ready, string condition)
    {
        long start = Environment.TickCount64;
        while (!ready())
        {
            if (Environment.TickCount64 - start > 45_000) throw new TimeoutException(condition);
            await Task.Delay(30);
        }
    }

    private async Task LoadedPage(string url)
    {
        await Until(() => Error.IsVisible || (!_loading && Core?.Source == url && Core.DocumentTitle.Length > 0),
            "Load " + url);
        if (Error.IsVisible) throw new InvalidOperationException(Error.ToolTip?.ToString());
        Check(!Suggestions.IsOpen && Location.Text == url && Url == url, "WebView2, model and address agree");
    }

    private static void MouseEvent(UIElement target, RoutedEvent routedEvent) =>
        target.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left)
            { RoutedEvent = routedEvent });

    private void ToggleLive()
    {
        LiveSearch.IsChecked = LiveSearch.IsChecked != true;
        LiveSearch.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
    }

    private IEnumerable<SearchSuggestion> Rows => Choices.Items.Cast<SearchSuggestion>();

    internal async Task CheckSuggestions(string site, string[] args)
    {
        var requests = new List<string>();
        var cancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var late = new TaskCompletionSource<string[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        _fetchSuggestions = (text, token) =>
        {
            requests.Add(text);
            if (text == "slow")
            {
                token.Register(() => cancelled.TrySetResult());
                return late.Task;
            }
            return Task.FromResult(new[] { "example.test", "другой вариант" });
        };
        Check(Empty && !_session.GoogleSearchSuggestions && _library.History.Count == 0 &&
            _library.Bookmarks.Count == 0, "Empty browser, offline by default");
        EditAddress();
        Check(Search.IsKeyboardFocused, "Search focus");
        Search.Text = "goog";
        Search.CaretIndex = Search.Text.Length;
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Check(Suggestions.IsOpen && Suggestions.PlacementTarget == SearchBox && Choices.IsVisible &&
            Choices.Items.Count >= 3 && Choices.Items[0] is SearchSuggestion { Url: "https://google.com/" } &&
            Choices.ItemContainerGenerator.ContainerFromIndex(0) is ListBoxItem { IsVisible: true, ActualHeight: > 0 },
            "Rendered Google list in the start field");
        if (args.Contains("--snapshot")) Snapshot();
        await Task.Delay(320);
        Check(requests.Count == 0 && _lookup == null && LiveSearch.IsVisible && LiveSearch.IsChecked == false,
            "No access before consent");
        Press(Search, Key.Down);
        Check(Choices.SelectedIndex == 0 && Search.IsKeyboardFocused, "First choice");
        Press(Search, Key.Up);
        Check(Choices.SelectedIndex == Choices.Items.Count - 1, "Wrap up");
        Press(Search, Key.Down);
        Press(Search, Key.Escape);
        Check(!Suggestions.IsOpen && Search.Text == "goog" && Search.IsKeyboardFocused, "Escape preserves draft");
        Press(Search, Key.Down);
        Press(Search, Key.Tab);
        Check(Search.Text == "https://google.com/" && Search.CaretIndex == Search.Text.Length &&
            !Suggestions.IsOpen && Empty, "Tab completes without navigating");
        Search.Text = "погод";
        SearchButton.Focus();
        Check(!Suggestions.IsOpen && Choices.Items.Count == 0, "Dismiss on blur");
        EditAddress();
        MouseEvent(Search, Mouse.PreviewMouseUpEvent);
        Check(Suggestions.IsOpen && _lookup == null && requests.Count == 0, "Click reopens local results");
        ToggleLive();
        Check(_session.GoogleSearchSuggestions && _lookup != null, "Explicit opt-in");
        Search.Text = "go";
        Search.Text = "goog";
        await Until(() => Rows.Any(s => s.Text == "example.test"), "mock result");
        Check(requests.SequenceEqual(["goog"]) && Rows.First(s => s.Text == "example.test").Url ==
            "https://www.google.com/search?q=example.test", "Debounce and search-only remote result");
        int remoteIndex = Rows.TakeWhile(row => row.Text != "example.test").Count();
        for (int i = 0; i <= remoteIndex; i++) Press(Search, Key.Down);
        Press(Search, Key.Tab);
        Check(Address.Resolve(Search.Text) == "https://www.google.com/search?q=example.test",
            "Tab then Enter cannot turn a search result into a direct link");
        Search.Text = "slow";
        await Until(() => requests.Contains("slow"), "slow request");
        Press(Search, Key.Escape);
        await cancelled.Task.WaitAsync(TimeSpan.FromSeconds(2));
        Search.Text = "погод";
        Press(Search, Key.Down);
        late.SetResult(["stale"]);
        await Task.Delay(320);
        Check(Choices.SelectedIndex == 0 && !Rows.Any(s => s.Text == "stale") && requests.Count == 2,
            "Escape cancels request, late reply cannot replace selection");
        Search.Text = "вкладка";
        NewInner();
        Check(!Suggestions.IsOpen && Search.Text == "" && _lookup == null, "New tab cancels pending request");
        CycleInner(-1);
        Check(!Suggestions.IsOpen && Search.Text == "вкладка" && _lookup == null, "Draft restored privately");
        EditAddress();
        MouseEvent(Search, Mouse.PreviewMouseUpEvent);
        await Task.Delay(320);
        Check(requests.Count == 2 && _lookup == null && Suggestions.IsOpen, "Focus and click never transmit draft");
        ToggleLive();
        Check(!_session.GoogleSearchSuggestions && _lookup == null, "Explicit opt-out");
        if (args.Contains("--live")) await LiveChecks();
        _library.Visit("https://www.google.com/search?q=%D0%BF%D0%BE%D0%B3%D0%BE%D0%B4%D0%B0+%D0%B2+%D0%A2%D1%83%D0%BB%D0%B5", "Google");
        Search.Text = "ПОГОД";
        Check(Rows.First() is { Text: "погода в Туле", Hint: "История" }, "Decode Google terms with spaces");
        _library.RemoveHistory(null);
        Press(Search, Key.Escape);
        Press(Search, Key.Down);
        Check(!Rows.Any(row => row.Hint == "История"), "No separate term cache");
        _library.Visit(site + "/past", "История погоды");
        _library.ToggleBookmark(site + "/saved", "Закладка погоды");
        _library.Visit(site + "/saved", "Ещё погода");
        Search.Text = "пОгОд";
        Check(Rows.First().Url == site + "/saved" && Rows.Count(s => s.Url == site + "/saved") == 1 &&
            Rows.ElementAt(1).Url == site + "/past", "Cyrillic bookmark and history, deduplicated");
        Press(Search, Key.Down);
        Press(Search, Key.Enter);
        await LoadedPage(site + "/saved");
        EditAddress();
        Location.Text = "goog";
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Check(Location.IsKeyboardFocused && Suggestions.IsOpen && Suggestions.PlacementTarget == AddressField &&
            Choices.IsVisible && Rows.First().Url == "https://google.com/", "Rendered suggestions on a loaded page");
        Press(Location, Key.Escape);
        Check(!Suggestions.IsOpen && Location.Text == "goog", "Location Escape");
        Location.Text = "история";
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        var item = (ListBoxItem)Choices.ItemContainerGenerator.ContainerFromIndex(0);
        Check(item.DataContext is SearchSuggestion row && row.Url == site + "/past", "History click target");
        MouseEvent(item, Mouse.PreviewMouseDownEvent);
        Check(Url == site + "/past" && !Suggestions.IsOpen, $"Click on history opens selected URL ({Url})");
        await LoadedPage(site + "/past");
        EditAddress();
        Location.Text = "погод";
        ToggleLive();
        Location.Text = site + "/ordinary";
        Check(_lookup == null && !LiveSearch.IsVisible, "Do not transmit a URL");
        Press(Location, Key.Enter);
        await LoadedPage(site + "/ordinary");
        EditAddress();
        MouseEvent(Location, Mouse.PreviewMouseUpEvent);
        await Task.Delay(320);
        Check(requests.Count == 2 && Suggestions.IsOpen && !LiveSearch.IsVisible &&
            Rows.Any(s => s.Url == site + "/past"), "Address focus and click show local history only");
        HideBar(true);
        Check(!Suggestions.IsOpen, "Hide toolbar dismisses popup");
        HideBar(false);
        _session.GoogleSearchSuggestions = false;
        _library.Visit(site + "/fake", "google.com");
        _library.Visit(site + "/bidi", "page\u202egoogle");
        Check(SearchSuggestions.Build("google.com", _library)[0].Url == "https://google.com/" &&
            SearchSuggestions.Build("goog", _library).All(row => !row.Text.Contains('\u202e')),
            "Visited titles cannot impersonate the typed address or inject directional formatting");
    }

    private async Task LiveChecks()
    {
        var offline = _fetchSuggestions;
        var sent = new List<string>();
        _fetchSuggestions = (text, token) =>
        {
            if (text is not ("goog" or "погод")) throw new InvalidOperationException("Unexpected network input");
            sent.Add(text);
            return GoogleSuggestions.FetchAsync(text, token);
        };
        try
        {
            Search.Text = "goog";
            ToggleLive();
            foreach (string term in new[] { "goog", "погод" })
            {
                Search.Text = term;
                await Until(() => _lookup == null, "Google request");
                int count = Rows.Count(row => row.Hint == "Поиск Google" && row.Text != term);
                Check(count > 0, $"Live Google: {term} / {count} completions");
            }
            Check(sent.SequenceEqual(["goog", "погод"]), "Only the two fixed test queries were sent");
            ToggleLive();
        }
        finally { _fetchSuggestions = offline; }
    }
}
