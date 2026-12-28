using System.Windows.Input;

namespace L1Browser;

internal sealed record Hotkey(string Id, string Title, Key Key, ModifierKeys Modifiers = ModifierKeys.None)
{
    private const ModifierKeys C = ModifierKeys.Control;
    private const ModifierKeys S = ModifierKeys.Shift;
    private const ModifierKeys A = ModifierKeys.Alt;
    internal static readonly Hotkey[] Defaults =
    [
        new("inner", "Новая вкладка в панели", Key.T, C | A),
        new("closeInner", "Закрыть вкладку в панели", Key.W, C | A),
        new("prevInner", "Предыдущая в панели", Key.Left, C | A),
        new("nextInner", "Следующая в панели", Key.Right, C | A),
        new("expand", "Развернуть панель", Key.Enter, C),
        new("address", "Адрес страницы", Key.L, C),
        new("pin", "Закрепить при запуске", Key.P, C | S),
        new("mute", "Звук панели", Key.M, C | S),
        new("reload", "Обновить страницу", Key.R, C),
        new("shot", "Снимок всей страницы", Key.S, C | S),
        new("analysis", "Открыть или закрыть ИИ", Key.I, C | A),
        new("region", "Выбрать область для ИИ", Key.S, C | A),
        new("bookmark", "Добавить в закладки", Key.D, C),
        new("bookmarks", "Закладки", Key.O, C | S),
        new("history", "История", Key.H, C),
        new("downloads", "Загрузки", Key.J, C),
        new("new", "Новая рабочая вкладка", Key.T, C),
        new("close", "Закрыть рабочую вкладку", Key.W, C),
        new("restore", "Вернуть рабочую вкладку", Key.T, C | S),
        new("next", "Следующая рабочая вкладка", Key.Tab, C),
        new("prev", "Предыдущая рабочая вкладка", Key.Tab, C | S),
        new("hide", "Автоскрытие", Key.A, C | S),
        new("bars", "Показать или скрыть адреса", Key.L, C | S),
        new("full", "Во весь экран", Key.F11),
        new("settings", "Настройки", Key.OemComma, C)
    ];

    internal static string Name(Key key, ModifierKeys modifiers)
    {
        string value = key switch
        {
            Key.Enter => "Enter", Key.OemComma => ",", >= Key.D0 and <= Key.D9 => (key - Key.D0).ToString(),
            _ => key.ToString()
        };
        return (modifiers.HasFlag(C) ? "Ctrl+" : "") + (modifiers.HasFlag(A) ? "Alt+" : "") +
            (modifiers.HasFlag(S) ? "Shift+" : "") + value;
    }

    internal string Default => Name(Key, Modifiers);
    internal string Display(BrowserSession session) => session.Keys.GetValueOrDefault(Id, Default);

    internal static bool Assignable(Key key, ModifierKeys mods)
    {
        if ((mods & ModifierKeys.Windows) != 0 || key is Key.LeftAlt or Key.LeftCtrl or Key.LeftShift or
            Key.RightAlt or Key.RightCtrl or Key.RightShift or Key.LWin or Key.RWin or Key.Escape or Key.None or
            Key.ImeProcessed or Key.DeadCharProcessed or Key.System or Key.F5) return false;
        if (mods == A && key is Key.F4 or Key.F or Key.Tab or >= Key.D1 and <= Key.D6) return false;
        if (mods == C && key is Key.OemPlus or Key.OemMinus or Key.D0 or Key.Add or Key.Subtract or Key.NumPad0 or
            Key.A or Key.C or Key.V or Key.X or Key.Z or Key.Y) return false;
        return (mods & (C | A)) != 0 || key is >= Key.F1 and <= Key.F24;
    }

    internal static void Normalize(BrowserSession session)
    {
        if (session.Keys.Count == 0) return;
        var valid = (from key in Enum.GetValues<Key>()
                     from mods in new[] { ModifierKeys.None, C, A, S, C | S, C | A, A | S, C | A | S }
                     where Assignable(key, mods)
                     select Name(key, mods)).ToHashSet();
        session.Keys = Defaults.Where(k => session.Keys.TryGetValue(k.Id, out var value) && valid.Contains(value))
            .ToDictionary(k => k.Id, k => session.Keys[k.Id]);
        // A restored default can in turn invalidate another custom binding.
        while (Defaults.GroupBy(k => k.Display(session)).FirstOrDefault(g => g.Count() > 1) is { } conflict)
            foreach (var binding in conflict) session.Keys.Remove(binding.Id);
    }

    internal static string? Match(BrowserSession session, Key key, ModifierKeys mods)
    {
        if (!Assignable(key, mods)) return null;
        string gesture = Name(key, mods);
        // Existing custom shortcuts take priority over the notebook accelerator.
        return Defaults.FirstOrDefault(k => k.Display(session) == gesture)?.Id ??
            (key == Key.N && mods == (C | A) ? "notebook" : null);
    }
}
