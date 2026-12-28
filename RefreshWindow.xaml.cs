using System.Windows;
using System.Windows.Media;

namespace L1Browser;

internal partial class RefreshWindow : Window
{
    private readonly InnerTab _state;
    private bool _edited;
    internal int Seconds => InnerTab.RefreshIntervals[Interval.SelectedIndex];
    internal RefreshMode Mode => Primary.IsChecked == true ? RefreshMode.Primary : RefreshMode.Current;
    internal string PrimaryUrl { get; private set; } = "";

    internal static string IntervalLabel(int seconds) => seconds switch
    {
        0 => "Выкл.",
        < 60 => $"{seconds} с",
        _ => $"{seconds / 60} мин"
    };

    internal RefreshWindow(InnerTab state)
    {
        InitializeComponent();
        _state = state;
        Interval.ItemsSource = InnerTab.RefreshIntervals.Select(IntervalLabel);
        Interval.SelectedIndex = Array.IndexOf(InnerTab.RefreshIntervals, state.RefreshSeconds);
        Primary.IsChecked = state.RefreshMode == RefreshMode.Primary;
        Current.IsChecked = !Primary.IsChecked;
        PrimaryAddress.Text = state.RefreshSeconds == 0 ? state.Url : state.PrimaryUrl;
        PrimaryAddress.TextChanged += (_, _) => _edited = true;
    }

    private void UseCurrent_Click(object sender, RoutedEventArgs e)
    {
        _edited = true;
        PrimaryAddress.Text = _state.Url;
        PrimaryAddress.ScrollToHome();
    }

    private void Apply_Click(object sender, RoutedEventArgs e)
    {
        string address = !_edited && _state.RefreshSeconds == 0 ? _state.Url : PrimaryAddress.Text.Trim();
        if (Seconds > 0)
        {
            if (address.Any(char.IsControl) || Address.WebUri(address) is not { } uri)
            {
                Note.Foreground = Brushes.Wheat;
                Note.Text = "Введите полный адрес с http:// или https:// без логина и пароля.";
                PrimaryAddress.Focus();
                return;
            }
            PrimaryUrl = uri.AbsoluteUri;
        }
        DialogResult = true;
    }
}
