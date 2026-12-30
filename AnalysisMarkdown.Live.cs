using System.Text;
using System.Windows;
using System.Windows.Controls;

namespace L1Browser;

internal static partial class AnalysisMarkdown
{
    // The dispatcher supplies batches, never individual network callbacks. Only the unfinished
    // line is provisional. Closed paragraphs, code editors and table rows keep their WPF state.
    internal sealed class Live(StackPanel host, Action<string>? writeClipboard = null)
    {
        private const int PreviewLimit = 2048;
        private readonly StringBuilder _source = new(), _line = new();
        private int _budget = InitialBudget, _newlines;
        private bool _cr;
        private FrameworkElement? _preview;
        private LongText? _plain;
        private TextBox? _code;
        private string? _fence, _header;
        private TableViewer? _table;
        private int _headerBudget, _codeShown;
        private bool _codeNewline;

        internal void Append(string delta)
        {
            if (delta.Length == 0) return;
            if (_plain != null && _source.Length == 0) { _plain.AppendText(delta); return; }
            _newlines += delta.AsSpan().Count('\n');
            if (_source.Length + delta.Length > MaxCharacters || _newlines > MaxNewlines)
            {
                host.Children.Clear();
                host.Children.Add(_plain = new LongText(_source.Append(delta).ToString()));
                _source.Clear();
                return;
            }
            _source.Append(delta);
            if (_plain != null) { _plain.AppendText(delta); return; }
            // Normalize CRLF even when an SSE boundary splits the pair.
            string batch = (_cr && delta[0] == '\n' ? delta[1..] : delta).ReplaceLineEndings("\n");
            _cr = delta[^1] == '\r';
            var rest = batch.AsSpan();
            while (!rest.IsEmpty)
            {
                int end = rest.IndexOf('\n');
                var part = end < 0 ? rest : rest[..end];
                _line.Append(part);
                if (end < 0)
                {
                    Preview(part);
                    break;
                }
                RemovePreview();
                CompleteLine(_line.ToString());
                _line.Clear();
                rest = rest[(end + 1)..];
                if (_plain != null) { _plain.AppendText("\n" + rest.ToString()); return; }
            }
        }

        private void Add(FrameworkElement block)
        {
            block.Margin = new Thickness(0, 0, 0, 8);
            host.Children.Add(block);
        }

        private void RemovePreview()
        {
            if (_preview == null) return;
            host.Children.RemoveAt(host.Children.Count - 1);
            _preview = null;
        }

        private void Preview(ReadOnlySpan<char> part)
        {
            if (_code != null)
            {
                if (_codeShown > 0) AppendCode(part);
                else
                {
                    // A closing fence can straddle deltas. Don't copy it into the editor.
                    if (!part.Trim().Trim(_fence![0]).IsEmpty) AppendCode(_line.ToString());
                }
                return;
            }
            if (_preview is LongText tail) { tail.AppendText(part); return; }
            RemovePreview();
            string line = _line.ToString();
            if (_line.Length <= PreviewLimit && string.IsNullOrWhiteSpace(line)) return;
            int budget = _budget;
            // Keep very long single lines append-only until a newline or the final snapshot.
            if (_line.Length > PreviewLimit || budget <= 0 || host.Children.Count >= MaxBlocks)
                Add(_preview = new LongText(line));
            else
                Add(_preview = Paragraph(line, ref budget));
        }

        private void CompleteLine(string raw)
        {
            if (_code != null)
            {
                if (Closes(raw, _fence!)) _code = null;
                else
                {
                    AppendCode(raw.AsSpan(_codeShown));
                    _codeNewline = true;
                }
                _codeShown = 0;
                return;
            }
            if (_table != null && _budget > 0 && _table.Add(raw, ref _budget)) return;
            _table = null;
            if (_header != null)
            {
                _table = BeginTable(_header, raw, ref _headerBudget);
                _header = null;
                if (_table != null)
                {
                    host.Children.RemoveAt(host.Children.Count - 1);
                    _budget = _headerBudget;
                    Add(_table);
                    return;
                }
            }

            string line = raw.Trim();
            if (line.Length == 0) return;
            if (_budget <= 0 || host.Children.Count >= MaxBlocks)
            {
                host.Children.Add(_plain = new LongText(raw));
                return;
            }
            if (Fence(line) is { } fence)
            {
                _fence = fence;
                _codeNewline = false;
                Add(Code(line[fence.Length..].Trim(), "", writeClipboard, out _code));
                _budget -= 12;
                return;
            }
            if (line.Contains('|')) { _header = raw; _headerBudget = _budget; }
            Add(Paragraph(raw, ref _budget));
            _budget -= 3;
        }

        private void AppendCode(ReadOnlySpan<char> text)
        {
            if (_codeNewline) _code!.AppendText("\n");
            _codeNewline = false;
            if (!text.IsEmpty) _code!.AppendText(text.ToString());
            _codeShown += text.Length;
        }
    }
}
