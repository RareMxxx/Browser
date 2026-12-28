using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace L1Browser;

public partial class BrowserPane
{
    private CancellationTokenSource? _lookup;
    private Func<string, CancellationToken, Task<string[]>> _fetchSuggestions = GoogleSuggestions.FetchAsync;
    private Window? _suggestionHost;
    private TextBox? _input;
    private bool _restoringInput;

    private void InitSuggestions()
    {
        foreach (var box in new[] { Search, Location })
        {
            box.TextChanged += (_, _) =>
            {
                if (!_restoringInput && box.IsKeyboardFocused)
                    Suggest(box, box.Text, allowNetwork: true);
            };
            box.PreviewKeyDown += SuggestionKeyDown;
            box.LostKeyboardFocus += (_, _) => CloseSuggestions();
            box.IsVisibleChanged += (_, _) => { if (!box.IsVisible && box == _input) CloseSuggestions(); };
            box.PreviewMouseLeftButtonUp += (_, _) =>
            {
                if (!Suggestions.IsOpen && box.IsKeyboardFocused)
                    Suggest(box, box == Location && box.Text == Url ? "" : box.Text);
            };
        }
        Unloaded += (_, _) => CloseSuggestions();
        SizeChanged += (_, _) => CloseSuggestions();
    }

    private void SetFields(string url, string? draft = null)
    {
        CloseSuggestions();
        _restoringInput = true;
        try
        {
            Location.Text = url;
            if (draft != null) Search.Text = draft;
        }
        finally { _restoringInput = false; }
    }

    private void Suggest(TextBox box, string input, bool allowNetwork = false)
    {
        CancelLookup();
        if (_disposed || !box.IsVisible || !box.IsKeyboardFocused ||
            Window.GetWindow(this) is not { IsVisible: true } host) { CloseSuggestions(); return; }
        var rows = SearchSuggestions.Build(input, _library);
        if (rows.Count == 0) { CloseSuggestions(); return; }

        if (_suggestionHost != host)
        {
            CloseSuggestions();
            _suggestionHost = host;
            host.Deactivated += DismissPopup;
            host.LocationChanged += DismissPopup;
            host.PreviewMouseDown += CheckOutsideClick;
        }
        _input = box;
        var anchor = box == Search ? SearchBox : AddressField;
        Suggestions.PlacementTarget = anchor;
        Suggestions.Width = Math.Clamp(anchor.ActualWidth, 245, 620);
        Choices.ItemsSource = rows;
        Choices.SelectedIndex = -1;
        LiveSearch.IsChecked = _session.GoogleSearchSuggestions;
        LiveSearch.Visibility = GoogleSuggestions.CanSend(input) ? Visibility.Visible : Visibility.Collapsed;
        Suggestions.IsOpen = true;
        if (allowNetwork && _session.GoogleSearchSuggestions && LiveSearch.Visibility == Visibility.Visible)
            _ = CompleteAsync(box, input);
    }

    private async Task CompleteAsync(TextBox box, string text)
    {
        using var request = new CancellationTokenSource();
        _lookup = request;
        try
        {
            await Task.Delay(250, request.Token);
            if (!_session.GoogleSearchSuggestions || _lookup != request || !box.IsKeyboardFocused ||
                box.Text != text || !Suggestions.IsOpen) return;
            var results = await _fetchSuggestions(text, request.Token);
            if (results.Length > 0 && _lookup == request && _session.GoogleSearchSuggestions &&
                Suggestions.IsOpen && _input == box && box.IsKeyboardFocused && box.Text == text &&
                Choices.SelectedIndex < 0 && !Choices.IsMouseOver)
                Choices.ItemsSource = SearchSuggestions.Build(text, _library, results);
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        finally { if (_lookup == request) _lookup = null; }
    }

    private void ToggleLiveSearch(object sender, RoutedEventArgs e)
    {
        _session.GoogleSearchSuggestions = LiveSearch.IsChecked == true;
        Changed?.Invoke();
        if (_input is { } box) Suggest(box, box.Text, allowNetwork: true);
    }

    private void SuggestionKeyDown(object sender, KeyEventArgs e)
    {
        if (Keyboard.Modifiers != ModifierKeys.None || sender is not TextBox box) return;
        if (e.Key is Key.Down or Key.Up)
        {
            if (!Suggestions.IsOpen) Suggest(box, box == Location && box.Text == Url ? "" : box.Text);
            if (!Suggestions.IsOpen) return;
            CancelLookup();
            int count = Choices.Items.Count;
            int index = Choices.SelectedIndex;
            Choices.SelectedIndex = e.Key == Key.Down ? (index + 1) % count : index <= 0 ? count - 1 : index - 1;
            Choices.ScrollIntoView(Choices.SelectedItem);
        }
        else if (Suggestions.IsOpen && e.Key == Key.Escape) CloseSuggestions();
        else if (Suggestions.IsOpen && Choices.SelectedItem is SearchSuggestion selected)
        {
            if (e.Key == Key.Enter) Navigate(selected.Url, takeFocus: true);
            else if (e.Key == Key.Tab)
            {
                CloseSuggestions();
                _restoringInput = true;
                // Tab then Enter must keep search terms such as "example.com" as searches.
                try
                {
                    box.Text = Address.Resolve(selected.Completion) == selected.Url ? selected.Completion : selected.Url;
                    box.CaretIndex = box.Text.Length;
                }
                finally { _restoringInput = false; }
            }
            else return;
        }
        else return;
        e.Handled = true;
    }

    private void ChooseSuggestion(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject source &&
            ItemsControl.ContainerFromElement(Choices, source) is ListBoxItem { DataContext: SearchSuggestion selected })
        {
            e.Handled = true;
            Navigate(selected.Url, takeFocus: true);
        }
    }

    private void CancelLookup()
    {
        _lookup?.Cancel();
        _lookup = null;
    }

    private void DismissPopup(object? sender, EventArgs e) => CloseSuggestions();

    private void CheckOutsideClick(object sender, MouseButtonEventArgs e)
    {
        // Popup content is in a separate HWND, but preview events can still route through the owner.
        if (e.OriginalSource is DependencyObject source && Suggestions.Child is { } content &&
            PresentationSource.FromDependencyObject(source) == PresentationSource.FromVisual(content)) return;
        if (_input?.IsMouseOver != true) CloseSuggestions();
    }

    private void CloseSuggestions()
    {
        CancelLookup();
        if (_suggestionHost is not { } host) return;
        host.Deactivated -= DismissPopup;
        host.LocationChanged -= DismissPopup;
        host.PreviewMouseDown -= CheckOutsideClick;
        _suggestionHost = null;
        _input = null;
        Suggestions.IsOpen = false;
        Choices.ItemsSource = null;
    }
}
