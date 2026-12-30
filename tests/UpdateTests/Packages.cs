using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using L1Browser;
using static L1Browser.ReleaseUpdater;

internal static partial class Program
{
    private static byte[] Hash(string path)
    {
        using var stream = File.OpenRead(path);
        return SHA256.HashData(stream);
    }

    // The opt-in running test can launch only a pinned, isolated old Portable build. Never execute the new package.
    private static async Task Packages(string oldExe, string? dist, bool running = false)
    {
        var old = FileVersionInfo.GetVersionInfo(oldExe);
        var installed = new Version(old.FileMajorPart, old.FileMinorPart, old.FileBuildPart);
        using var local = new HttpClient(new Mock { Respond = dist == null ? null! : LocalRelease(dist) });
        var client = dist == null ? Client : local;
        string current = Path.Combine(Root, ExeName);
        File.Copy(oldExe, current);
        var oldHash = Hash(current);
        string profile = Path.Combine(App.DataFolder, "session.json");
        var session = new BrowserSession { AutoUpdate = true, DividerSize = 12, HideAddresses = true };
        var tab = session.Tabs[0];
        tab.Name = "Сессия перед обновлением";
        tab.Count = 4;
        tab.LeftFraction = .375;
        tab.Options[1].Profile = 3;
        session.Layouts.Add(new LayoutPreset { Name = "Сетка", Count = 2, LeftFraction = .625 });
        Check(session.Save(profile), "Profile fixture");
        var saved = Hash(profile);
        var book = new Notebook();
        var folder = book.Add(Guid.Empty, true);
        var note = book.Add(folder.Id, false);
        note.Text = "Черновик\r\nТестовая строка";
        book.Selected = note.Id;
        Check(new NotebookStore(App.DataFolder).Save(book), "Notebook fixture");
        var notebook = Path.Combine(App.DataFolder, "notebook.json");
        var savedBook = Hash(notebook);
        void CheckProfile()
        {
            var restored = BrowserSession.Load(profile);
            Check(Hash(profile).SequenceEqual(saved) && restored.HideAddresses && restored.DividerSize == 12 &&
                  restored.Tabs[0].Name == tab.Name && restored.Tabs[0].Count == 4 &&
                  restored.Tabs[0].LeftFraction == .375 && restored.Tabs[0].Options[1].Profile == 3 &&
                  restored.Layouts.Single() is { Count: 2, LeftFraction: .625 }, "Session, layout and profile");
            var notes = new NotebookStore(App.DataFolder).Load();
            Check(Hash(notebook).SequenceEqual(savedBook) && notes.Selected == note.Id &&
                  notes.Find(note.Id)?.Parent == folder.Id && notes.Find(note.Id)?.Text == note.Text, "Notebook draft");
        }
        foreach (var kind in new[] { PackageKind.Exe, PackageKind.Portable, PackageKind.Msi })
        {
            string flag = Path.Combine(Root, "portable.flag");
            if (kind == PackageKind.Portable) File.WriteAllText(flag, installed.ToString());
            using var updates = new UpdateSession(client, kind, current, installed);
            await updates.CheckAsync();
            Check(updates.Available && !updates.Release!.Authenticated, updates.Message);
            var release = updates.Release!;
            Console.WriteLine($"{kind} {installed} -> {release.Version}, {release.Published:u}, notes {release.Notes.Length} chars");
            long max = 0;
            updates.Changed += () => max = Math.Max(max, updates.Received);
            await updates.DownloadAsync();
            Check(updates.Ready && max == release.Package.Size, updates.Message);
            Console.WriteLine($"Verified {max} bytes, SHA-256 {Convert.ToHexString(release.Package.Hash)}");
            Check(!await updates.InstallAsync(() => false, _ => throw new Exception()) && updates.Ready &&
                  Hash(current).SequenceEqual(oldHash), "Abort on session save failure");
            using var live = running && kind == PackageKind.Portable ? new RunningPortable(current) : null;
            ProcessStartInfo? installer = null;
            Check(await updates.InstallAsync(() => true, start => installer = start), updates.Message);
            CheckProfile();
            if (kind == PackageKind.Msi)
            {
                Check(installer != null && !installer.UseShellExecute &&
                      installer.FileName == Path.Combine(Environment.SystemDirectory, "msiexec.exe") &&
                      installer.ArgumentList is ["/i", _, "/norestart"], "MSI launch contract");
                string path = installer!.ArgumentList[1];
                Check(Hash(path).SequenceEqual(release.Package.Hash), "MSI identity");
                await Reject(() => Task.Run(() => UpdatePackage.CheckMsi(path, installed)), "MSI version");
                File.Delete(path);
            }
            else
            {
                Check(installer == null && updates.CanRestore && Hash(current).SequenceEqual(release.Executable.Hash), "Apply");
                string backup = Directory.GetFiles(Root, "*.bak").Single();
                foreach (var target in new[] { current, backup })
                {
                    // Simulate another profile updating the executable, then a damaged backup.
                    string preserved = target + ".preserved";
                    File.Move(target, preserved);
                    try
                    {
                        File.WriteAllText(target, "unexpected");
                        await updates.RestoreAsync();
                        Check(updates.CanRestore && updates.Failed && updates.Applied && File.ReadAllText(target) == "unexpected" &&
                              File.Exists(backup) && File.Exists(current), "Refuse rollback after file changes");
                    }
                    finally
                    {
                        File.Delete(target);
                        File.Move(preserved, target);
                    }
                }
                await updates.RestoreAsync();
                Check(!updates.CanRestore && !updates.Applied, "Rollback: " + updates.Message);
                if (kind == PackageKind.Portable)
                {
                    Check(File.ReadAllText(flag) == installed.ToString(), "Portable marker untouched");
                    File.Delete(flag);
                }
            }
            Check(Hash(current).SequenceEqual(oldHash), "Restored EXE");
            CheckProfile();
            Console.WriteLine($"{kind}: session, layout, profile and notebook draft preserved.");
        }
        File.Delete(current);
        Console.WriteLine("Passed EXE/Portable apply/restore, changed binary and corrupt backup refusal, MSI read-only database and launch contract. No installer ran.");
    }

    private sealed class RunningPortable : IDisposable
    {
        private readonly Process _process;
        private readonly string _profile = Path.Combine(Root, "Data", "smoke");
        private readonly nint _window;

        private delegate bool Visit(nint hwnd, nint state);
        [DllImport("user32.dll")] private static extern bool EnumWindows(Visit callback, nint state);
        [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint hwnd);
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint hwnd, out int pid);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetClassName(nint hwnd, StringBuilder name, int capacity);
        [DllImport("user32.dll")] private static extern bool PostMessageW(nint hwnd, uint msg, nint w, nint l);
        [DllImport("user32.dll")]
        private static extern nint SendMessageTimeoutW(nint hwnd, uint msg, nint w, nint l, uint flags, uint ms, out nint result);

        // Process.MainWindowHandle can select the input indicator overlay on multilingual desktops.
        // Match only the test process's visible WPF window, independent of the page title.
        private bool IsBrowserWindow(nint hwnd)
        {
            GetWindowThreadProcessId(hwnd, out int pid);
            if (pid != _process.Id || !IsWindowVisible(hwnd)) return false;
            var name = new StringBuilder(256);
            GetClassName(hwnd, name, name.Capacity);
            return name.ToString().StartsWith("HwndWrapper[L1Browser;", StringComparison.Ordinal);
        }

        internal RunningPortable(string current)
        {
            Check(current == Path.Combine(Root, ExeName) && File.Exists(Path.Combine(Root, "portable.flag")) &&
                Convert.ToHexString(Hash(current)) is "052B5A8671253C338F8DBB0C0808BB6313B6392D301480497698853DC4DA9EBE"
                    or "E23153C535EA5BABCCB60B2EAE373886817EBA78C5C70C3E7D8959604311EF3F"
                    or "BDA6941748166D1EB232925722BAC2A87EAC712EEE960D19A5E650CC8A2494B7", "Unapproved test executable");
            Directory.CreateDirectory(_profile);
            var start = new ProcessStartInfo(current)
            {
                UseShellExecute = false, WorkingDirectory = Root, WindowStyle = ProcessWindowStyle.Hidden,
                Environment = { ["L1BROWSER_DATA"] = _profile, ["DOTNET_BUNDLE_EXTRACT_BASE_DIR"] = Path.Combine(Root, "bundle") }
            };
            _process = Process.Start(start)!;
            try
            {
                // The first input idle can precede WPF's initial layout and lazy loading of WebView2.
                nint found = 0;
                Check(SpinWait.SpinUntil(() =>
                {
                    if (_process.HasExited) return true;
                    EnumWindows((hwnd, _) =>
                    {
                        if (!IsBrowserWindow(hwnd)) return true;
                        found = hwnd;
                        return false;
                    }, 0);
                    return found != 0;
                }, 30000) && !_process.HasExited && _process.WaitForInputIdle(10000), "Portable did not finish starting");
                _window = found;
                Thread.Sleep(1500);
                Check(!_process.HasExited && IsBrowserWindow(_window) &&
                      SendMessageTimeoutW(_window, 0, 0, 0, 2, 5000, out _) != 0, "Portable is unresponsive");
                Console.WriteLine($"Running isolated Portable process {_process.Id}");
            }
            catch
            {
                if (!_process.HasExited) _process.Kill();
                _process.Dispose();
                throw;
            }
        }

        public void Dispose()
        {
            using (_process)
            {
                Check(!_process.HasExited, "Portable exited during update");
                if (!IsBrowserWindow(_window) || !PostMessageW(_window, 0x10, 0, 0) || !_process.WaitForExit(15000))
                {
                    if (!_process.HasExited) _process.Kill();
                    throw new Exception("Test Portable window did not close normally.");
                }
                Check(_process.ExitCode == 0 && File.Exists(Path.Combine(_profile, "session.json")), "Portable profile was not saved");
                Console.WriteLine("Running Portable replaced and restored, closed normally and saved the isolated session.");
            }
        }
    }

    private static Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> LocalRelease(string folder)
    {
        var files = new[] { ExeName, PortableName, MsiName }.Select(name => new FileInfo(Path.Combine(folder, name))).ToArray();
        var info = FileVersionInfo.GetVersionInfo(files[0].FullName);
        var json = Json($"v{info.FileMajorPart}.{info.FileMinorPart}.{info.FileBuildPart}",
            files.Select((file, i) => Asset(file.Name, i + 1, file.Length, Hash(file.FullName))).ToArray());
        return (request, _) => Task.FromResult(request.RequestUri!.AbsoluteUri == Latest ? Reply(json)
            : new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StreamContent(files[int.Parse(request.RequestUri.Segments.Last()) - 1].OpenRead())
            });
    }
}
