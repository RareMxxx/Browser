using L1Browser;

static void Check(bool success, string scenario)
{
    if (!success) throw new InvalidOperationException(scenario);
}

foreach (var (input, expected) in new (string, string?)[]
{
    (" https://Example.com/foo bar?q=1#test ", "https://example.com/foo%20bar?q=1#test"),
    ("example.com", "https://example.com/"),
    ("пример.рф", "https://пример.рф/"),
    ("example.com:8443/path", "https://example.com:8443/path"),
    ("localhost:5000", "http://localhost:5000/"),
    ("127.0.0.1:8000/admin", "http://127.0.0.1:8000/admin"),
    ("[::1]:8000", "http://[::1]:8000/"),
    ("2026", "https://www.google.com/search?q=2026"),
    ("поиск & тест", "https://www.google.com/search?q=" + Uri.EscapeDataString("поиск & тест")),
    ("", null), ("http://", null), ("https://user:pass@example.com/", null),
    ("DaTa:text/html,test", null), ("javascript:alert(1)", null), ("file:///C:/test", null),
    ("ftp://example.com", null), ("about:blank", null)
})
{
    Check(Address.Resolve(input) == expected, $"Unexpected result for {input}: {Address.Resolve(input)}");
}

var directory = Directory.CreateTempSubdirectory("L1SessionTests-");
try
{
    string file = Path.Combine(directory.FullName, "nested", "session.json");
    var session = BrowserSession.Load(file);
    Check(session.Tabs.Count == 1 && session.Tabs[0].Urls.SequenceEqual(["", "", "", ""]), "First run");
    session.Tabs.Add(new()
    {
        Name = "Работа",
        Urls = ["https://example.org/", "", "http://localhost:1234/", "https://example.org/docs#title"],
        LeftFraction = 0.41, LeftTopFraction = 0.6, RightTopFraction = 0.7
    });
    Check(session.Save(file), "Create session");
    session.SelectedTab = 1;
    session.HideAddresses = true;
    Check(session.Save(file), "Replace session");
    var loaded = BrowserSession.Load(file);
    Check(loaded.Tabs.Count == 2 && loaded.SelectedTab == 1 && loaded.HideAddresses, "Tab selection and chrome");
    var tab = loaded.Tabs[1];
    Check(tab.Name == "Работа" && tab.Urls.SequenceEqual(session.Tabs[1].Urls), "Name and URLs");
    Check(tab.LeftFraction == 0.41 && tab.LeftTopFraction == 0.6 && tab.RightTopFraction == 0.7, "Split ratios");

    session.Tabs[0].LeftFraction = double.NaN;
    Check(!session.Save(file) && BrowserSession.Load(file).SelectedTab == 1, "Failed write preserves previous session");
    Check(!Directory.EnumerateFiles(directory.FullName, "*.tmp", SearchOption.AllDirectories).Any(), "No temporary files left");

    File.WriteAllText(file, """
        {"SelectedTab":8,"Tabs":[null,{"Name":null,"Urls":["javascript:0",null,"query","https://valid.org/","extra"],
          "LeftFraction":0,"LeftTopFraction":-1,"RightTopFraction":3}]}
        """);
    loaded = BrowserSession.Load(file);
    tab = loaded.Tabs[0];
    Check(loaded.SelectedTab == 0 && tab.Name == "", "Invalid tab and name");
    Check(tab.Urls.SequenceEqual(["", "", "", "https://valid.org/"]), "Validate saved URLs without searching");
    Check(tab.LeftFraction == 0.5 && tab.LeftTopFraction == 0.5 && tab.RightTopFraction == 0.5, "Invalid ratios");

    foreach (string damaged in new[] { "{", "null", """{"Tabs":null}""", """{"Tabs":[{"Urls":null}]}""", """{"Tabs":[]}""" })
    {
        File.WriteAllText(file, damaged);
        Check(BrowserSession.Load(file).Tabs[0].Urls.Length == 4, "Recover damaged session");
    }
}
finally
{
    directory.Delete(recursive: true);
}

Console.WriteLine("Session and address tests passed.");
