namespace L1Browser;

internal sealed partial class WebSpelling
{
    // Attach to plain fields only. An isolated world keeps getters and methods
    // independent of site code; never send a form value out of the renderer.
    private const string Observer = """
        (() => {
          const fields = new AbortController();
          let current, pending, waiter, serial = 0;
          function send(message) {
            if (waiter) { const resolve = waiter; waiter = null; resolve(message); }
            else pending = message;
          }
          function dismiss() {
            if (!current) return;
            current.events.abort();
            current = null;
            send(false);
          }
          function allowed(f) {
            return (f instanceof HTMLTextAreaElement || f instanceof HTMLInputElement && f.type === 'text') &&
              f.isConnected && !f.matches(':disabled,:read-only') && f.spellcheck &&
              !f.closest('[spellcheck="false" i],[inert],[hidden],[aria-hidden="true" i]') &&
              !/password|one-time-code|credit|cc-|username/i.test(f.autocomplete) &&
              (!f.inputMode || f.inputMode === 'text') && typeof f.createValueRange === 'function';
          }
          function locate(f, x, y) {
            if (document.visibilityState !== 'visible' || !document.hasFocus() ||
                f !== document.activeElement || !allowed(f) || document.elementFromPoint(x,y) !== f ||
                getComputedStyle(f).webkitTextSecurity !== 'none') return;
            const caret = f.selectionStart;
            if (caret === null || caret !== f.selectionEnd) return;
            const offset = Math.max(0, caret - 65), length = f.value.length;
            const fragment = f.value.slice(offset, caret + 65);
            for (const match of fragment.matchAll(/[\p{L}\p{M}\p{N}_'’]+/gu)) {
              const start = offset + match.index, word = match[0], end = start + word.length;
              if (caret < start || caret > end || !/^(?:[А-Яа-яЁё]{2,64}|[A-Za-z'’]{2,64})$/.test(word)) continue;
              const range = f.createValueRange(start,end);
              try {
                for (const r of range.getClientRects()) {
                  if (r.left <= x && x < r.right && r.top <= y && y < r.bottom)
                    return { word, start, end, caret, length, x:(r.left+r.right)/2, y:r.top };
                }
              } finally { range.disconnect(); }
            }
          }
          function click(e) {
            if (!e.isTrusted || e.detail !== 1 || e.button !== 0 || e.pointerType !== 'mouse' ||
                e.ctrlKey || e.shiftKey || e.altKey || e.metaKey || e.defaultPrevented ||
                e.currentTarget !== e.target) return;
            dismiss();
            const f = e.target, x = e.clientX, y = e.clientY;
            const hit = locate(f,x,y);
            if (!hit) return;
            const events = new AbortController();
            for (const event of ['pointerdown','blur','keydown','compositionstart','input','select','wheel','scroll'])
              f.addEventListener(event, dismiss, { passive:true, capture:true, signal:events.signal });
            current = { f, x, y, hit, events, serial:++serial };
            send({ word:hit.word, x:hit.x, y:hit.y, serial });
          }
          let count = 0;
          for (const f of document.querySelectorAll('textarea,input:not([type]),input[type="text" i]')) {
            if (!allowed(f)) continue;
            f.addEventListener('click',click,{ passive:true, signal:fields.signal });
            if (++count === 256) break;
          }
          if (!count) return;
          return {
            next() {
              if (pending !== undefined) { const result = pending; pending = undefined; return result; }
              return new Promise(resolve => waiter = resolve);
            },
            stop() { fields.abort(); dismiss(); send(null); },
            apply(n, text) {
              if (current?.serial !== n) return;
              const {f,x,y,hit} = current;
              dismiss();
              const check = locate(f,x,y);
              if (!check || Object.keys(hit).some(k => hit[k] !== check[k]) ||
                  (f.maxLength >= 0 && hit.length - hit.word.length + text.length > f.maxLength) ||
                  !document.queryCommandSupported('insertText')) return;
              // The native editing command participates in Chromium's undo stack.
              f.setSelectionRange(hit.start, hit.end);
              if (!document.execCommand('insertText', false, text) && f === document.activeElement &&
                  f.selectionStart === hit.start && f.selectionEnd === hit.end)
                f.setSelectionRange(hit.caret,hit.caret);
            }
          };
        })()
        """;
}
