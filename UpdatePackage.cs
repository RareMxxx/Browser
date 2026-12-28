using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using static L1Browser.ReleaseUpdater;

namespace L1Browser;

internal sealed record ExecutableBackup(string FileName, byte[] OriginalHash, byte[] InstalledHash);

internal sealed class UpdateConflictException : IOException;

// Only a single EXE or an MSI leaves staging. Never extract archive paths over the browser or its Data folder.
internal sealed class UpdatePackage : IDisposable
{
    private readonly string _current;
    private readonly BrowserRelease _release;
    private readonly string _path;
    private bool _transferred;

    private UpdatePackage(string current, BrowserRelease release)
    {
        _current = current;
        _release = release;
        bool msi = release.Kind == PackageKind.Msi;
        var folder = msi ? Path.Combine(App.DataFolder, "Updates") : Path.GetDirectoryName(current)!;
        Directory.CreateDirectory(folder);
        _path = Path.Combine(folder, $"L1Browser-{release.Version}-{Guid.NewGuid():N}" + (msi ? ".msi" : ".tmp"));
    }

    internal static async Task<UpdatePackage> StageAsync(HttpClient client, BrowserRelease release, string current,
        IProgress<long>? progress, CancellationToken ct)
    {
        var package = new UpdatePackage(current, release);
        try
        {
            await using (var file = new FileStream(package._path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, true))
            {
                if (release.Kind == PackageKind.Portable)
                {
                    await using var zip = new FileStream(package._path + ".zip", FileMode.CreateNew, FileAccess.ReadWrite,
                        FileShare.None, 81920, FileOptions.Asynchronous | FileOptions.DeleteOnClose);
                    await DownloadAsync(client, release, zip, progress, ct);
                    zip.Position = 0;
                    await ExtractAsync(zip, release, file, ct);
                }
                else await DownloadAsync(client, release, file, progress, ct);
                file.Flush(flushToDisk: true);
            }
            ct.ThrowIfCancellationRequested();
            if (release.Kind == PackageKind.Msi) CheckMsi(package._path, release.Version);
            else CheckExe(package._path, release.Version);
            return package;
        }
        catch
        {
            package.Dispose();
            throw;
        }
    }

    internal static async Task ExtractAsync(Stream zip, BrowserRelease release, Stream output, CancellationToken ct)
    {
        using var archive = new ZipArchive(zip, ZipArchiveMode.Read, leaveOpen: true);
        if (archive.Entries.Count != 2 || archive.GetEntry(ExeName) is not { } exe ||
            exe.Length != release.Executable.Size || archive.GetEntry("portable.flag") is not { } flag ||
            flag.Length is <= 0 or > 64) throw new InvalidDataException();
        await using (var marker = await flag.OpenAsync(ct))
        {
            var bytes = new byte[flag.Length];
            await marker.ReadExactlyAsync(bytes, ct);
            if (marker.ReadByte() != -1 || Encoding.ASCII.GetString(bytes).Trim() != release.Version.ToString())
                throw new InvalidDataException();
        }
        await using var input = await exe.OpenAsync(ct);
        await CopyVerifiedAsync(input, release.Executable, output, null, ct);
    }

    private static Version CheckExe(string path, Version? expected = null)
    {
        var info = FileVersionInfo.GetVersionInfo(path);
        var version = new Version(info.FileMajorPart, info.FileMinorPart, info.FileBuildPart);
        if (info.ProductName != "L1Browser" || info.FilePrivatePart != 0 || expected != null && version != expected)
            throw new InvalidDataException();
        return version;
    }

    private static void Verify(FileStream file, ReleaseAsset asset)
    {
        if (file.Length != asset.Size || !CryptographicOperations.FixedTimeEquals(SHA256.HashData(file), asset.Hash))
            throw new InvalidDataException();
    }

    // Different profiles can use one EXE. Serialize the final check and rename across those processes.
    private static T WithInstallLock<T>(string current, Func<T> work)
    {
        var key = SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(current).ToUpperInvariant()));
        using var mutex = new Mutex(false, @"Local\L1Browser.Update." + Convert.ToHexString(key));
        try { if (!mutex.WaitOne(0)) throw new UpdateConflictException(); }
        catch (AbandonedMutexException) { /* Revalidate all files while holding the acquired mutex. */ }
        try { return work(); }
        finally { mutex.ReleaseMutex(); }
    }

    internal ExecutableBackup? Apply(Action<ProcessStartInfo> launch) =>
        WithInstallLock(_current, () => ApplyLocked(launch));

    private ExecutableBackup? ApplyLocked(Action<ProcessStartInfo> launch)
    {
        if (_transferred || !Path.GetFileName(_current).Equals(ExeName, StringComparison.OrdinalIgnoreCase) ||
            CheckExe(_current) >= _release.Version) throw new InvalidDataException();

        if (_release.Kind == PackageKind.Msi)
        {
            using var locked = File.OpenRead(_path);
            Verify(locked, _release.Package);
            // The per-user WiX MajorUpgrade runs inside the Windows Installer rollback transaction.
            launch(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "msiexec.exe"))
            {
                UseShellExecute = false,
                ArgumentList = { "/i", _path, "/norestart" }
            });
            _transferred = true;
            return null;
        }

        using (var file = File.OpenRead(_path)) Verify(file, _release.Executable);
        using var original = OpenForRename(_current);
        var backup = new ExecutableBackup(_current + "." + Guid.NewGuid().ToString("N") + ".bak",
            SHA256.HashData(original), _release.Executable.Hash);
        try
        {
            File.Replace(_path, _current, backup.FileName);
            using var installed = File.OpenRead(_current);
            Verify(installed, _release.Executable);
            _transferred = true;
            return backup;
        }
        catch
        {
            // ReplaceFile can move the original to the backup even when the final rename fails.
            if (File.Exists(backup.FileName) && !File.Exists(_current))
            {
                using var saved = OpenForRename(backup.FileName);
                CheckHash(saved, backup.OriginalHash);
                File.Move(backup.FileName, _current);
            }
            throw;
        }
    }

    private static FileStream OpenForRename(string path) =>
        new(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);

    private static void CheckHash(FileStream stream, byte[] expected)
    {
        if (!CryptographicOperations.FixedTimeEquals(SHA256.HashData(stream), expected))
            throw new UpdateConflictException();
    }

    internal static void Restore(string current, ExecutableBackup backup) => WithInstallLock(current, () =>
    {
        using var saved = OpenForRename(backup.FileName);
        CheckHash(saved, backup.OriginalHash);
        // MoveFileEx cannot overwrite an open destination, even with FILE_SHARE_DELETE.
        // Keep the per-installation mutex and the backup handle through the rename.
        using (var installed = File.OpenRead(current)) CheckHash(installed, backup.InstalledHash);
        File.Move(backup.FileName, current, overwrite: true);
        return true;
    });

    public void Dispose()
    {
        if (!_transferred) Cleanup(_path);
        _transferred = true;
    }

    // Open the database read-only. This does not start installation or run custom actions.
    internal static void CheckMsi(string path, Version expected)
    {
        static void Check(uint code)
        {
            if (code != 0) throw new InvalidDataException();
        }
        Check(MsiOpenDatabaseW(path, IntPtr.Zero, out var database));
        try
        {
            string Property(string name)
            {
                Check(MsiDatabaseOpenViewW(database, $"SELECT `Value` FROM `Property` WHERE `Property` = '{name}'", out var view));
                try
                {
                    Check(MsiViewExecute(view, 0));
                    Check(MsiViewFetch(view, out var row));
                    try
                    {
                        var value = new StringBuilder(128);
                        uint length = (uint)value.Capacity;
                        Check(MsiRecordGetStringW(row, 1, value, ref length));
                        return value.ToString();
                    }
                    finally { MsiCloseHandle(row); }
                }
                finally { MsiCloseHandle(view); }
            }

            if (Property("ProductName") != "L1 Browser" || Property("ProductVersion") != expected.ToString() ||
                !Guid.TryParse(Property("UpgradeCode"), out var code) || code != new Guid("D406A999-CC9E-47DF-BD11-73952AE91F59"))
                throw new InvalidDataException();
        }
        finally { MsiCloseHandle(database); }
    }

    [DllImport("msi.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint MsiOpenDatabaseW(string file, IntPtr mode, out uint database);
    [DllImport("msi.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint MsiDatabaseOpenViewW(uint database, string query, out uint view);
    [DllImport("msi.dll", ExactSpelling = true)]
    private static extern uint MsiViewExecute(uint view, uint record);
    [DllImport("msi.dll", ExactSpelling = true)]
    private static extern uint MsiViewFetch(uint view, out uint record);
    [DllImport("msi.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint MsiRecordGetStringW(uint record, uint field, StringBuilder value, ref uint length);
    [DllImport("msi.dll", ExactSpelling = true)]
    private static extern uint MsiCloseHandle(uint handle);
}
