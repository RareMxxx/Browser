using L1Browser;
using System.Text;
using System.Text.Json;

static void Check(bool success, string scenario)
{
    if (!success) throw new InvalidOperationException(scenario);
}

static void Reject<TException>(Action read, string scenario) where TException : Exception
{
    try { read(); }
    catch (TException) { return; }
    throw new InvalidOperationException(scenario);
}

static void CheckBookmarks(string folder)
{
    string path = Path.Combine(folder, "bookmarks.html");
    File.WriteAllText(path, """
        <!DOCTYPE NETSCAPE-Bookmark-file-1>
        <DL><p>
        <DT><A ADD_DATE="123" HREF="https://EXAMPLE.org?a=1&amp;b=2"> Новости &amp; статьи </A>
        <DT><a href='https://example.org/?a=1&amp;b=2'>Duplicate</a>
        <DT><A href=http://localhost:5000/docs></A>
        <DT><A href="file:///C:/test">File</A>
        <DT><A href="javascript:alert(1)">Script</A>
        <DT><A href="https://user:pass@example.org/">Credentials</A>
        </DL>
        """, Encoding.UTF8);
    Check(BrowserImport.Read(path).SequenceEqual([
        ("https://example.org/?a=1&b=2", "Новости & статьи"),
        ("http://localhost:5000/docs", "localhost")]), "Decode HTML bookmarks and skip unsafe or duplicate URLs");

    path = Path.Combine(folder, "Bookmarks");
    File.WriteAllText(path, """
        {"roots":{
          "bookmark_bar":{"type":"folder","children":[null,{"type":"folder","children":[
            {"type":"url","url":"https://nested.example/path","name":"Работа"},
            {"type":"url","url":"data:text/plain,no"},
            {"type":"url","url":"https://bad.example/\n"},
            {"type":"url","url":123}]}]},
          "other":{"children":[{"type":"url","url":"https://nested.example/path","name":"Duplicate"},
                               {"type":"url","url":"https://other.example"}]}
        }}
        """);
    Check(BrowserImport.Read(path).SequenceEqual([
        ("https://nested.example/path", "Работа"),
        ("https://other.example/", "other.example")]), "Import nested bookmark folders from multiple JSON roots");
    foreach (string text in new[] { "https://not-a-bookmark-file.example/", """{"roots":[]}""" })
    {
        File.WriteAllText(path, text);
        Reject<InvalidDataException>(() => BrowserImport.Read(path), "Reject unsupported bookmark formats");
    }
}

static void CheckSettings()
{
    static BrowserSession Read(string json)
    {
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(json));
        return BrowserSession.Read(stream, startup: false);
    }

    foreach (string text in new[] { "{}", """{"Tabs":null}""", """{"Tabs":[]}""", """{"Tabs":[null,null]}""" })
        Reject<JsonException>(() => Read(text), "Reject imports without workspaces");
    Check(Read("""{"Tabs":[null,{"Name":"Работа"}]}""").Tabs.Single().Name == "Работа",
        "Keep usable workspaces in a partially malformed list");
    Check(new BrowserSession().DividerSize == 8, "Default divider size");
    Check(Read("""{"Tabs":[{"Name":"Сетка","Urls":["","","","https://four.example/"]}]}""").Tabs.Single()
        is { Count: 4, Header: "Сетка", SinglePage: false, Urls: [_, _, _, "https://four.example/", ..] },
        "Legacy sessions without Count keep their original four-pane layout");
    var single = WorkspaceState.NewTab("Работа");
    single.Options[0].InnerTabs.Add(new() { Url = "https://site.example/" });
    Check(single is { Count: 1, SinglePage: true, Header: "site.example" }, "New tab follows host until title arrives");
    single.Options[0].InnerTabs[0].Title = "Новости";
    Check(single.Snapshot().Header == "Новости", "Title survives restart");
    single.Options[0].InnerTabs.Add(new());
    Check(!single.SinglePage && single.Header == "Работа", "Inner tabs keep the workspace heading");
    single.Options[0].InnerTabs.RemoveAt(1);
    single.FollowPageTitle = false;
    single.Name = "Архив";
    Check(single.Snapshot().Header == "Архив", "Renamed single tab keeps its own title");
    foreach (var (size, expected) in new[] { (-1, 1), (1, 1), (7, 7), (16, 16), (90, 16) })
        Check(Read($$"""{"Tabs":[{}],"DividerSize":{{size}}}""").DividerSize == expected, "Clamp divider size");

    var session = Read("""
        {"Tabs":[{}],"Keys":null,"Worksets":[null,{"Name":" "},
          {"Name":"  Проверка  ","Count":5,"Options":[{"SelectedInner":10,"InnerTabs":[null,
            {"Url":"data:text/plain,test","Title":null,"ScrollX":-50,"ScrollY":200000000},
            {"Url":"https://safe.example","Title":"  Документы  "}]}]}]}
        """);
    var set = session.Worksets.Single();
    var options = set.Options[0];
    Check(session.Keys.Count == 0 && set is { Name: "Проверка", Count: 4 }, "Sanitize settings and worksets");
    Check(options.SelectedInner == 1 && set.Urls[0] == "https://safe.example/" && options.InnerTabs is
        [{ Url: "", Title: "", ScrollX: 0, ScrollY: 100000000 }, { Title: "Документы" }],
        "Validate inner selection, titles, URLs and scroll offsets");
}

static void CheckRecovery(string folder)
{
    string file = Path.Combine(folder, "recover.json");
    string export = Path.Combine(folder, "export.json");
    string[] Backups() => Directory.GetFiles(folder, "recover.json.*.bak");

    Check(BrowserSession.Load(file).Save(file) && Backups().Length == 0, "First run needs no backup");
    byte[] original = Encoding.UTF8.GetBytes("""{"Tabs":[{"Name":"Оборванный файл""");
    File.WriteAllBytes(file, original);
    var session = BrowserSession.Load(file);
    Check(session.Save(export) && Backups().Length == 0 && File.ReadAllBytes(file).SequenceEqual(original),
        "Export does not consume recovery protection");
    session.DividerSize = 12;
    Check(session.Save(file) && BrowserSession.Load(file).DividerSize == 12, "Recover session by autosaving");
    Check(session.Save(file) && File.ReadAllBytes(Backups().Single()).SequenceEqual(original),
        "Keep unreadable source byte-for-byte across successive saves");

    if (OperatingSystem.IsWindows())
    {
        var saved = File.ReadAllBytes(file);
        BrowserSession retry;
        using (File.Open(file, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            retry = BrowserSession.Load(file);
            Check(!retry.Save(file), "Refuse to replace an exclusively locked session");
        }
        Check(File.ReadAllBytes(file).SequenceEqual(saved), "Failed recovery leaves source untouched");
        Check(retry.Save(file) && Backups().Length == 2 && Backups().Any(p => File.ReadAllBytes(p).SequenceEqual(saved)),
            "Retry after unlock preserves the session that could not be read");
    }
}

static void CheckInnerTabs(string file)
{
    const string first = "https://work.example/docs";
    const string second = "https://work.example/chat";
    const string pin = "https://work.example/pinned";
    var session = new BrowserSession { SideButtons = true, AutoUpdate = true, DividerSize = 11 };
    session.Keys["inner"] = "Ctrl+Alt+Y";
    var tab = session.Tabs[0];
    tab.Count = 4;
    tab.Name = "Работа";
    tab.SyncScroll = true;
    tab.Urls[0] = second;
    tab.Options[0] = new PaneOptions
    {
        Profile = 3, Pin = first, SelectedInner = 1,
        InnerTabs = [new() { Url = first, ScrollY = 70 }, new() { Url = second, Title = "Чат", ScrollX = 12.5, ScrollY = 345 }]
    };
    var snapshot = tab.Snapshot();
    session.Worksets.Add(snapshot);
    tab.Swap(0, 3);
    Check(tab.Urls[3] == second && tab.Options[3] is { Profile: 3, SelectedInner: 1, InnerTabs.Count: 2 } &&
        tab.Urls[0] == "" && tab.Options[0].InnerTabs.Count == 0, "Swap complete pane with its inner tabs");
    tab.Options[3].Pin = pin;
    tab.Options[3].InnerTabs[1].Title = "Другое название";
    Check(snapshot.Urls[0] == second && snapshot.Options[0].Pin == first && snapshot.Options[0].InnerTabs[1].Title == "Чат",
        "Snapshot is a deep copy without applying the startup pin");
    tab.Options[1] = new PaneOptions
    {
        Pin = first, InnerTabs = [new() { Url = second }, new() { Url = first, ScrollY = 70 }]
    };
    tab.Urls[1] = second;
    Check(session.Save(file), "Save workset and nested tabs");

    using (var stream = File.OpenRead(file))
    {
        var imported = BrowserSession.Read(stream, startup: false);
        Check(imported.Tabs[0].Urls[1] == second && imported.Tabs[0].Options[3].SelectedInner == 1,
            "Import keeps original inner selection");
    }
    var reopened = BrowserSession.Load(file);
    var workset = reopened.Worksets.Single();
    Check(reopened is { SideButtons: true, AutoUpdate: true, DividerSize: 11 } && reopened.Keys["inner"] == "Ctrl+Alt+Y" &&
        reopened.Tabs[0].SyncScroll && workset.SyncScroll, "Persist new browser and workspace settings");
    Check(workset.Urls[0] == second && workset.Options[0].InnerTabs[1] is { Title: "Чат", ScrollX: 12.5, ScrollY: 345 },
        "Named workset preserves active tab and fractional scroll coordinates");
    var existing = reopened.Tabs[0].Options[1];
    Check(existing is { SelectedInner: 1, InnerTabs.Count: 2 } && existing.InnerTabs[1].ScrollY == 70 &&
        reopened.Tabs[0].Urls[1] == first, "Cold start selects existing pinned tab without duplicating it");
    var added = reopened.Tabs[0].Options[3];
    Check(added.InnerTabs.Count == 3 && added.InnerTabs[added.SelectedInner].Url == pin &&
        added.InnerTabs.Any(t => t.Url == first) && added.InnerTabs.Any(t => t.Url == second && t.ScrollY == 345),
        "Cold start adds a missing pin without losing other inner tabs");
    Check(reopened.Save(file) && BrowserSession.Load(file).Tabs[0].Options[3].InnerTabs.Count == 3,
        "Repeated startup does not accumulate duplicate pins");
    added.InnerTabs[added.SelectedInner].Url = "https://work.example/after-redirect";
    added.HideDetachedAddresses = true;
    reopened.KeepAddressesInFocus = true;
    Check(reopened.Save(file), "Save after a redirect");
    var afterRedirect = BrowserSession.Load(file);
    var restoredPin = afterRedirect.Tabs[0].Options[3];
    Check(afterRedirect.KeepAddressesInFocus && restoredPin.HideDetachedAddresses == true,
        "Detached address preference and compact mode survive restart");
    Check(restoredPin.InnerTabs.Count == 3 && restoredPin.InnerTabs.Count(t => t.StartupTab) == 1 &&
        restoredPin.InnerTabs[restoredPin.SelectedInner].Url == pin, "Redirect must not duplicate the startup tab");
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
    CheckBookmarks(directory.FullName);
    CheckSettings();
    CheckRecovery(directory.FullName);
    CheckInnerTabs(Path.Combine(directory.FullName, "inner.json"));
    var session = BrowserSession.Load(file);
    Check(session.Tabs.Count == 1 && session.Tabs[0] is { Count: 1, Header: "Новая вкладка", SinglePage: true } &&
        session.Tabs[0].Urls.Length == 6 && session.Tabs[0].Urls.All(string.IsNullOrEmpty), "First run");
    const string site = "https://work.example/app";
    const string ad = "https://a.b.doubleclick.net/banner";
    Check(!session.BlockAds && !AdRules.Matches(session, site, ad), "No filtering by default");
    session.BlockAds = true;
    Check(AdRules.Matches(session, site, ad), "Block ad host and descendants");
    Check(!AdRules.Matches(session, site, "https://notdoubleclick.net/banner") &&
        !AdRules.Matches(session, site, "https://doubleclick.net.good.example/") &&
        !AdRules.Matches(session, site, "https://work.example/?ref=doubleclick.net"), "No partial matches");
    session.AllowedSites.Add("work.example");
    Check(!AdRules.Matches(session, site, ad) && AdRules.Matches(session, "https://else.example/", ad), "Per-host exception");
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
    Check(tab.Name == "Работа" && tab.Urls.Take(4).SequenceEqual(session.Tabs[1].Urls), "Legacy URLs");
    Check(tab.LeftFraction == 0.41 && tab.LeftTopFraction == 0.6 && tab.RightTopFraction == 0.7, "Split ratios");

    session.Tabs[0].LeftFraction = double.NaN;
    Check(!session.Save(file) && BrowserSession.Load(file).SelectedTab == 1, "Failed write preserves previous session");
    Check(!Directory.EnumerateFiles(directory.FullName, "*.tmp", SearchOption.AllDirectories).Any(), "No temporary files left");

    Check(loaded.BlockAds && !AdRules.Matches(loaded, site, ad), "Persist filter settings");
    tab.Options[0] = new PaneOptions { Pin = site, Zoom = 1.25, Muted = true, Profile = 2, RefreshSeconds = 15 };
    tab.Swap(0, 5);
    Check(tab.Urls[5] == "https://example.org/" && tab.Options[5].Profile == 2, "Swap URL and options together");
    tab.Count = 6;
    tab.Locked = true;
    tab.MiddleTopFraction = .7;
    tab.ThirdFraction = .2;
    var preset = new LayoutPreset { Name = "Обзор" };
    preset.CopyLayout(tab);
    loaded.Layouts.Add(preset);
    tab.Count = 2;
    loaded.AutoHide = true;
    loaded.SleepInactive = false;
    loaded.BlockAds = false;
    Check(loaded.Save(file), "Save modern session");
    loaded = BrowserSession.Load(file);
    tab = loaded.Tabs[1];
    Check(loaded.AutoHide && !loaded.SleepInactive && !loaded.BlockAds && tab.Count == 2, "Options persisted");
    Check(tab.Urls[5] == site && tab.Options[5] is { Zoom: 1.25, Muted: true, Profile: 2, RefreshSeconds: 0,
        InnerTabs: [{ PrimaryUrl: site, RefreshSeconds: 15, RefreshMode: RefreshMode.Current }] },
        "Pinned address and settings restored in a hidden pane");
    tab.CopyLayout(loaded.Layouts.Single());
    Check(tab is { Count: 6, Name: "Работа", MiddleTopFraction: .7, ThirdFraction: .2, Locked: true }
        && tab.Urls[5] == site, "Layout leaves URLs and tab name intact");
    File.WriteAllText(file, """
        {"AllowedSites":null,"Layouts":[null,{}],"Tabs":[{"Count":5,"Options":[null,{"Pin":"data:x","Zoom":-1,"Profile":12,"RefreshSeconds":1}]}]}
        """);
    loaded = BrowserSession.Load(file);
    Check(loaded.Layouts.Count == 0 && loaded.Tabs[0].Count == 4 && loaded.Tabs[0].Options[1] is
        { Pin: "", Zoom: 1, Profile: 0, RefreshSeconds: 0 }, "Validate panel settings");

    File.WriteAllText(file, """
        {"SelectedTab":8,"Tabs":[null,{"Name":null,"Urls":["javascript:0",null,"query","https://valid.org/","extra"],
          "LeftFraction":0,"LeftTopFraction":-1,"RightTopFraction":3}]}
        """);
    loaded = BrowserSession.Load(file);
    tab = loaded.Tabs[0];
    Check(loaded.SelectedTab == 0 && tab.Name == "", "Invalid tab and name");
    Check(tab.Urls.SequenceEqual(["", "", "", "https://valid.org/", "", ""]), "Validate saved URLs without searching");
    Check(tab.LeftFraction == 0.5 && tab.LeftTopFraction == 0.5 && tab.RightTopFraction == 0.5, "Invalid ratios");

    foreach (string damaged in new[] { "{", "null", """{"Tabs":null}""", """{"Tabs":[{"Urls":null}]}""", """{"Tabs":[]}""" })
    {
        File.WriteAllText(file, damaged);
        Check(BrowserSession.Load(file).Tabs[0].Urls.Length == 6, "Recover damaged session");
    }
}
finally
{
    directory.Delete(recursive: true);
}

Console.WriteLine("Session, settings, bookmark import, address and ad filter tests passed.");
