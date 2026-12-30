using System.Text;
using System.Windows;
using System.Windows.Controls;

namespace L1Browser;

internal static partial class AnalysisMarkdown
{
    // One wrapped TextBox eagerly measures even the invisible part of a 512 KiB answer.
    // Keep the text, but create read-only editors only for the visible slices.
    private sealed class LongText : ListBox
    {
        private const int ChunkSize = 2048;
        private StringBuilder? _tail;

        internal LongText(string text)
        {
            MaxHeight = 400;
            Padding = new Thickness(8);
            Background = Panel;
            BorderThickness = new Thickness(0);
            HorizontalContentAlignment = HorizontalAlignment.Stretch;
            ScrollViewer.SetHorizontalScrollBarVisibility(this, ScrollBarVisibility.Disabled);
            VirtualizingPanel.SetScrollUnit(this, ScrollUnit.Pixel);
            VirtualizingPanel.SetCacheLength(this, new VirtualizationCacheLength(0));
            AppendText(text);
        }

        internal void AppendText(ReadOnlySpan<char> text)
        {
            while (!text.IsEmpty)
            {
                if (_tail == null || _tail.Length >= ChunkSize)
                {
                    _tail = new StringBuilder();
                    Items.Add(_tail);
                }
                int n = Math.Min(ChunkSize - _tail.Length, text.Length);
                if (char.IsHighSurrogate(text[n - 1]) && n < text.Length) n++;
                _tail.Append(text[..n]);
                if (ItemContainerGenerator.ContainerFromIndex(Items.Count - 1) is ListBoxItem { Content: TextBox box })
                    box.AppendText(text[..n].ToString());
                text = text[n..];
            }
        }

        protected override void PrepareContainerForItemOverride(DependencyObject element, object item)
        {
            base.PrepareContainerForItemOverride(element, item);
            var row = (ListBoxItem)element;
            row.Padding = row.BorderThickness = new Thickness(0);
            row.Focusable = false;
            var text = Plain(item.ToString()!);
            text.MaxHeight = double.PositiveInfinity;
            text.Padding = new Thickness(0);
            text.VerticalScrollBarVisibility = ScrollBarVisibility.Disabled;
            row.Content = text;
        }
    }
}
