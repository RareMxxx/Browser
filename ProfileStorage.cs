using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace L1Browser;

internal sealed class ProfileStorage : IDisposable
{
    private readonly Mutex _instance;
    private FileStream? _lock;

    private ProfileStorage(Mutex instance) => _instance = instance;

    internal static string Resolve(string? configured, bool portable, string package, string localData)
    {
        string path;
        if (!string.IsNullOrWhiteSpace(configured)) path = configured;
        else if (portable) path = Path.Combine(package, "Data");
        else
        {
            // Path.Combine("", "L1Browser") would silently put user data in the working directory.
            if (!Path.IsPathFullyQualified(localData)) throw new DirectoryNotFoundException();
            path = Path.Combine(localData, "L1Browser");
        }
        return Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
    }

    internal static string MutexName(string profile, string localData)
    {
        // Keep the 1.4.0 names so older packages still observe the same lock.
        var canonical = Path.TrimEndingDirectorySeparator(Path.GetFullPath(profile)).ToUpperInvariant();
        string suffix = Path.IsPathFullyQualified(localData) &&
            canonical.Equals(Path.Combine(localData, "L1Browser"), StringComparison.OrdinalIgnoreCase)
            ? "Main" : Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(canonical)));
        return @"Local\L1Browser." + suffix;
    }

    internal static ProfileStorage? Open(string profile, string localData)
    {
        var storage = new ProfileStorage(new Mutex(false, MutexName(profile, localData), out bool first));
        bool ready = false;
        try
        {
            if (!first) return null;
            Directory.CreateDirectory(profile);
            // Directory aliases and different Windows sessions can bypass a path-based local mutex.
            // Only the open handle matters. A leftover empty file never keeps a crashed profile locked.
            try
            {
                storage._lock = new FileStream(Path.Combine(profile, ".l1browser.lock"), FileMode.OpenOrCreate,
                    FileAccess.ReadWrite, FileShare.None);
            }
            catch (IOException ex) when ((ex.HResult & 0xffff) is 32 or 33) { return null; }

            CheckWritable(profile);
            var session = Path.Combine(profile, "session.json");
            try { using var file = File.Open(session, FileMode.Open, FileAccess.ReadWrite, FileShare.Read); }
            catch (FileNotFoundException) { }
            CheckWritable(Path.Combine(profile, "WebView2"));
            ready = true;
            return storage;
        }
        finally
        {
            if (!ready) storage.Dispose();
        }
    }

    private static void CheckWritable(string folder)
    {
        Directory.CreateDirectory(folder);
        using var probe = new FileStream(Path.Combine(folder, $".l1-{Guid.NewGuid():N}.tmp"),
            FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose);
    }

    public void Dispose()
    {
        _lock?.Dispose();
        _instance.Dispose();
    }
}
