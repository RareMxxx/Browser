using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;

namespace L1Browser;

// Keep Windows spell checking on the thread pool (MTA). Only individual words
// reach Check/Suggest. Do not write to the user's dictionaries or log input.
internal static class LocalSpelling
{
    private static readonly Lock Gate = new();
    private static readonly Lazy<ISpellChecker?> Russian = new(() => Create("ru-RU"));
    private static readonly Lazy<ISpellChecker?> English = new(() => Create("en-US"));

    private static ISpellChecker? Create(string language)
    {
        try
        {
            var factory = (ISpellCheckerFactory)new SpellCheckerFactory();
            try { return factory.IsSupported(language) ? factory.CreateSpellChecker(language) : null; }
            finally { Marshal.ReleaseComObject(factory); }
        }
        catch (Exception ex) when (Unavailable(ex)) { return null; }
    }

    private static bool Unavailable(Exception ex) =>
        ex is ExternalException or InvalidCastException or ArgumentException or UnauthorizedAccessException or InvalidComObjectException;

    internal static Task<(bool Ru, bool En)> AvailabilityAsync() => Task.Run(() =>
    {
        lock (Gate) return (Russian.Value != null, English.Value != null);
    });

    private static ISpellChecker? DictionaryFor(string word)
    {
        if (word.Length is < 2 or > 64) return null;
        if (word.All(c => c is >= 'а' and <= 'я' or >= 'А' and <= 'Я' or 'ё' or 'Ё')) return Russian.Value;
        if (word.All(c => char.IsAsciiLetter(c) || c is '\'' or '’') &&
            char.IsAsciiLetter(word[0]) && char.IsAsciiLetter(word[^1])) return English.Value;
        return null;
    }

    private static bool IsError(ISpellChecker checker, string word)
    {
        var errors = checker.Check(word);
        try
        {
            object? error = errors.Next();
            if (error == null) return false;
            Marshal.ReleaseComObject(error);
            return true;
        }
        finally { Marshal.ReleaseComObject(errors); }
    }

    internal static Task<HashSet<string>> ErrorsAsync(IEnumerable<string> words, CancellationToken token = default) =>
        Task.Run(() =>
        {
            var result = new HashSet<string>(StringComparer.Ordinal);
            foreach (var word in words.Take(2048).Distinct(StringComparer.Ordinal))
            {
                token.ThrowIfCancellationRequested();
                try
                {
                    lock (Gate)
                        if (DictionaryFor(word) is { } checker && IsError(checker, word)) result.Add(word);
                }
                catch (Exception ex) when (Unavailable(ex)) { break; }
            }
            return result;
        }, token);

    internal static Task<string[]> SuggestAsync(string word, CancellationToken token = default) =>
        Task.Run<string[]>(() =>
        {
            lock (Gate)
            {
                token.ThrowIfCancellationRequested();
                try
                {
                    if (DictionaryFor(word) is not { } checker || !IsError(checker, word)) return [];
                    var suggestions = checker.Suggest(word);
                    try
                    {
                        var buffer = new string[1];
                        var choices = new List<string>(5);
                        for (int i = 0; i < 10 && choices.Count < 5 && suggestions.Next(1, buffer, 0) == 0; i++)
                        {
                            token.ThrowIfCancellationRequested();
                            var value = buffer[0];
                            if (value is { Length: > 0 and <= 80 } && value != word && !value.Any(char.IsControl) &&
                                !choices.Contains(value)) choices.Add(value);
                        }
                        return choices.ToArray();
                    }
                    finally { Marshal.ReleaseComObject(suggestions); }
                }
                catch (Exception ex) when (Unavailable(ex)) { return []; }
            }
        }, token);

    // spellcheck.h, only the leading vtable slots needed for read-only access.
    [ComImport, Guid("7AB36653-1796-484B-BDFA-E74F1DB7C1DC")]
    private class SpellCheckerFactory { }

    [ComImport, Guid("8E018A9D-2415-4677-BF08-794EA61F94BB"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ISpellCheckerFactory
    {
        IEnumString GetSupportedLanguages();
        [return: MarshalAs(UnmanagedType.Bool)] bool IsSupported([MarshalAs(UnmanagedType.LPWStr)] string language);
        ISpellChecker CreateSpellChecker([MarshalAs(UnmanagedType.LPWStr)] string language);
    }

    [ComImport, Guid("B6FD0B71-E2BC-4653-8D05-F197E412770B"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ISpellChecker
    {
        [return: MarshalAs(UnmanagedType.LPWStr)] string GetLanguageTag();
        IEnumSpellingError Check([MarshalAs(UnmanagedType.LPWStr)] string text);
        IEnumString Suggest([MarshalAs(UnmanagedType.LPWStr)] string word);
    }

    [ComImport, Guid("803E3BD4-2828-4410-8290-418D1D73C762"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IEnumSpellingError
    {
        [return: MarshalAs(UnmanagedType.IUnknown)] object? Next();
    }
}
