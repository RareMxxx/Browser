using System.Buffers.Binary;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Web.WebView2.Core;

namespace L1Browser;

internal static class PageCapture
{
    private const int MaxText = 50_000;
    private const int MaxBytes = 32 * 1024 * 1024;
    private const int MaxPixels = 16_000_000;
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(12);

    internal static Task<(string Text, bool Truncated)> TextAsync(CoreWebView2 core, CancellationToken ct, bool selection = false) =>
        CaptureAsync(core, ct, "Не удалось прочитать текст страницы.", token => ReadTextAsync(core, token, selection));

    internal static Task<BitmapSource> ImageAsync(CoreWebView2 core, CancellationToken ct) =>
        CaptureAsync(core, ct, "Не удалось сделать снимок страницы.", token => ReadImageAsync(core, token));

    private static async Task<T> CaptureAsync<T>(CoreWebView2 core, CancellationToken ct, string error,
        Func<CancellationToken, Task<T>> read)
    {
        ct.ThrowIfCancellationRequested();
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        stop.CancelAfter(Timeout);
        bool changed = false;
        void Invalidate(object? sender, EventArgs e)
        {
            changed = true;
            stop.Cancel();
        }

        try
        {
            string source = core.Source;
            core.NavigationStarting += Invalidate;
            core.SourceChanged += Invalidate;
            core.ContentLoading += Invalidate;
            var result = await read(stop.Token).WaitAsync(stop.Token);
            if (source != core.Source) changed = true;
            if (changed) throw new OperationCanceledException();
            stop.Token.ThrowIfCancellationRequested();
            return result;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (OperationCanceledException)
        {
            throw new InvalidOperationException(changed
                ? "Страница изменилась. Дождитесь загрузки и повторите попытку."
                : "Страница не ответила вовремя. Повторите попытку.");
        }
        catch (InvalidDataException ex) { throw new InvalidOperationException(ex.Message, ex); }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or ArgumentException or
            NotSupportedException or IOException or FormatException or JsonException or KeyNotFoundException)
        {
            throw new InvalidOperationException(error + " Дождитесь загрузки и повторите попытку.", ex);
        }
        finally
        {
            try
            {
                core.NavigationStarting -= Invalidate;
                core.SourceChanged -= Invalidate;
                core.ContentLoading -= Invalidate;
            }
            catch (Exception ex) when (ex is COMException or InvalidOperationException) { } // Closed pane.
        }
    }

    private static async Task<(string, bool)> ReadTextAsync(CoreWebView2 core, CancellationToken ct, bool selection)
    {
        // Use the main frame in an isolated JS world so site scripts cannot replace our DOM methods.
        using var tree = JsonDocument.Parse(await core.CallDevToolsProtocolMethodAsync("Page.getFrameTree", "{}"));
        ct.ThrowIfCancellationRequested();
        string? frameId = tree.RootElement.GetProperty("frameTree").GetProperty("frame").GetProperty("id").GetString();
        using var world = JsonDocument.Parse(await core.CallDevToolsProtocolMethodAsync("Page.createIsolatedWorld",
            JsonSerializer.Serialize(new { frameId, worldName = "L1Browser.PageText" })));
        ct.ThrowIfCancellationRequested();
        int contextId = world.RootElement.GetProperty("executionContextId").GetInt32();
        using var response = JsonDocument.Parse(await core.CallDevToolsProtocolMethodAsync("Runtime.evaluate",
            JsonSerializer.Serialize(new { contextId, expression = selection ? ReadSelection : ReadText,
                returnByValue = true, timeout = 6000 })));
        var value = response.RootElement.GetProperty("result").GetProperty("value");
        if (value.TryGetProperty("blocked", out _))
            throw new InvalidDataException("Выделение пересекает поле ввода или скрытую часть страницы. Выберите только обычный текст.");
        return (value.GetProperty("text").GetString() ?? "", value.GetProperty("truncated").GetBoolean());
    }

    private static readonly string ReadSelection = $$"""
        (() => {
          const selection = document.getSelection();
          const empty = { text: '', truncated: false };
          if (!selection || selection.isCollapsed || !selection.rangeCount ||
              document.activeElement?.matches('input,textarea,select') ||
              document.activeElement?.isContentEditable) return empty;
          if (selection.rangeCount !== 1) return { blocked: true };
          const range = selection.getRangeAt(0);
          const restricted = 'input,textarea,select,option,datalist,output,iframe,object,embed,' +
            '[hidden],[inert],[aria-hidden="true" i],[role~="textbox" i],[role~="searchbox" i],' +
            '[role~="combobox" i],[role~="spinbutton" i],[role~="listbox" i],details:not([open])';
          function unsafe(el) {
            if (el.isContentEditable || el.matches(restricted)) return true;
            const s = getComputedStyle(el);
            return s.display === 'none' || s.visibility !== 'visible' || s.contentVisibility === 'hidden' ||
              Number(s.opacity) === 0 || s.webkitTextSecurity !== 'none' ||
              s.clip === 'rect(0px, 0px, 0px, 0px)' || /^inset\((50|100)%\)$/.test(s.clipPath) ||
              s.fontSize === '0px' || /^rgba\(.*,\s*0\)$/.test(s.webkitTextFillColor);
          }
          // Both ends can be plain text while a private editor lies between them.
          const common = range.commonAncestorContainer;
          const root = common.nodeType === Node.ELEMENT_NODE ? common : common.parentElement;
          if (!root || root.getRootNode() !== document) return { blocked: true };
          for (let el = root; el; el = el.parentElement)
            if (unsafe(el)) return { blocked: true };
          const walker = document.createTreeWalker(root, NodeFilter.SHOW_ELEMENT, {
            acceptNode(el) {
              return range.intersectsNode(el) ? NodeFilter.FILTER_ACCEPT : NodeFilter.FILTER_REJECT;
            }
          });
          let visited = 0;
          for (let el = walker.nextNode(); el; el = walker.nextNode())
            if (++visited > 120000 || unsafe(el)) return { blocked: true };
          const value = selection.toString().trim();
          return { text: value.slice(0, {{MaxText}}).replace(/[\uD800-\uDBFF]$/, '').toWellFormed(),
                   truncated: value.length > {{MaxText}} };
        })()
        """;

    private static readonly string ReadText = $$"""
        (() => {
          const limit = {{MaxText}}, range = document.createRange(), stack = [];
          const skip = 'head,script,style,noscript,template,iframe,object,embed,canvas,svg,math,' +
            'input,textarea,select,option,datalist,output,button,[hidden],[inert],[aria-hidden="true" i],' +
            '[role~="textbox" i],[role~="searchbox" i],[role~="combobox" i],[role~="listbox" i],[role~="option" i],' +
            '[role~="spinbutton" i],[role~="slider" i],[role~="button" i],[role~="toolbar" i],[role~="menu" i],' +
            '[role~="navigation" i],nav';
          let text = '', gap = '', visited = 0, truncated = false;
          const newline = () => { if (text) gap = '\n'; };
          const root = document.documentElement;
          // Use document bounds, not viewport bounds. Pages below the fold are part of the text.
          const page = { left: -scrollX, top: -scrollY,
            right: root.scrollWidth - scrollX, bottom: root.scrollHeight - scrollY };
          const viewport = { left: 0, top: 0, right: innerWidth, bottom: innerHeight };
          function enter(el, parent) {
            if (el.matches(skip) || el.isContentEditable) return;
            const s = getComputedStyle(el);
            if (s.display === 'none' || s.visibility !== 'visible' || s.contentVisibility === 'hidden' ||
                Number(s.opacity) === 0 || s.webkitTextSecurity !== 'none' ||
                s.clip === 'rect(0px, 0px, 0px, 0px)' || /^inset\((50|100)%\)$/.test(s.clipPath)) return;
            let bounds = s.position === 'fixed' ? viewport : (parent?.bounds ?? page);
            const clipX = /^(hidden|clip)$/.test(s.overflowX), clipY = /^(hidden|clip)$/.test(s.overflowY);
            if ((clipX || clipY) && el !== root && el !== document.body && s.display !== 'contents') {
              const r = el.getBoundingClientRect();
              bounds = { ...bounds };
              if (clipX) { bounds.left = Math.max(bounds.left, r.left); bounds.right = Math.min(bounds.right, r.right); }
              if (clipY) { bounds.top = Math.max(bounds.top, r.top); bounds.bottom = Math.min(bounds.bottom, r.bottom); }
              if (bounds.right - bounds.left <= 1 || bounds.bottom - bounds.top <= 1) return;
            }
            const block = !s.display.startsWith('inline') && s.display !== 'contents';
            if (block || el.localName === 'br') newline();
            return { el, block, bounds, closed: el.localName === 'details' && !el.open,
              pre: s.whiteSpace.startsWith('pre') || s.whiteSpace === 'break-spaces',
              readable: s.fontSize !== '0px' && !/^rgba\(.*,\s*0\)$/.test(s.webkitTextFillColor) };
          }
          function append(node, parent) {
            if (!parent?.readable) return;
            const raw = node.data;
            const value = (parent.pre ? raw : raw.replace(/\s+/g, ' ')).trim();
            if (!value) { if (text && !gap) gap = ' '; return; }
            range.selectNodeContents(node);
            const r = range.getBoundingClientRect(), b = parent.bounds;
            if (!r.width || !r.height || r.right <= b.left || r.left >= b.right ||
                r.bottom <= b.top || r.top >= b.bottom) return;
            if (text && !gap && /^\s/.test(raw)) gap = ' ';
            const room = limit - text.length - gap.length;
            if (room > 0) text += gap + value.slice(0, room);
            truncated = value.length > room;
            gap = /\s$/.test(raw) ? ' ' : '';
          }
          // Traverse without changing the DOM, scrolling, selecting text or recursing into subframes.
          let node = root;
          while (node && !truncated) {
            if (++visited > 120000) { truncated = true; break; }
            const parent = stack.at(-1);
            if (node.nodeType === Node.ELEMENT_NODE) {
              const entry = (!parent?.closed || node.matches('summary:first-of-type')) && enter(node, parent);
              if (entry && node.firstChild) {
                stack.push(entry);
                node = node.firstChild;
                continue;
              }
            } else if (node.nodeType === Node.TEXT_NODE && !parent?.closed) append(node, parent);
            while (!node.nextSibling && stack.length) {
              const entry = stack.pop();
              if (entry.block) newline();
              node = entry.el;
            }
            node = node.nextSibling;
          }
          return { text: text.replace(/[\uD800-\uDBFF]$/, '').trimEnd().toWellFormed(), truncated };
        })()
        """;

    private static async Task<BitmapSource> ReadImageAsync(CoreWebView2 core, CancellationToken ct)
    {
        // A cancelled caller stops waiting immediately. Keep the stream alive until WebView2 finishes.
        using var png = new PreviewStream();
        try { await core.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, png); }
        catch (Exception) when (png.Overflow) { throw TooLarge(); }
        ct.ThrowIfCancellationRequested();
        return await Task.Run(() => Decode(png), ct);
    }

    private static InvalidDataException TooLarge() =>
        new("Снимок слишком большой. Уменьшите окно или размер панели.");

    private sealed class PreviewStream : MemoryStream
    {
        internal bool Overflow { get; private set; }
        private void Check(long end)
        {
            if (end <= MaxBytes) return;
            Overflow = true;
            throw TooLarge();
        }
        public override void SetLength(long value) { Check(value); base.SetLength(value); }
        public override void Write(byte[] buffer, int offset, int count)
        {
            Check(Position + count);
            base.Write(buffer, offset, count);
        }
        public override void Write(ReadOnlySpan<byte> buffer)
        {
            Check(Position + buffer.Length);
            base.Write(buffer);
        }
    }

    private static BitmapSource Decode(PreviewStream png)
    {
        if (png.Overflow) throw TooLarge();
        var data = png.GetBuffer().AsSpan(0, (int)png.Length);
        if (data.Length < 33 || data[0] != 0x89 || !data[1..8].SequenceEqual("PNG\r\n\x1a\n"u8) ||
            !data[12..16].SequenceEqual("IHDR"u8))
            throw new InvalidDataException("Снимок не получен. Дождитесь загрузки страницы.");
        int width = BinaryPrimitives.ReadInt32BigEndian(data[16..]);
        int height = BinaryPrimitives.ReadInt32BigEndian(data[20..]);
        if (width is <= 0 or > 16384 || height is <= 0 or > 16384 || (long)width * height > MaxPixels)
            throw TooLarge();

        png.Position = 0;
        var frame = new PngBitmapDecoder(png, BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.OnLoad).Frames[0];
        var source = new FormatConvertedBitmap(frame, PixelFormats.Bgra32, null, 0);
        var pixels = new byte[width * height * 4];
        source.CopyPixels(pixels, width * 4, 0);
        var result = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, pixels, width * 4);
        result.Freeze();
        return result;
    }
}
