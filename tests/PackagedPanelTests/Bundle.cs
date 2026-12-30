using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;

internal static class Bundle
{
    // .NET single-file v6 header. Only materialize the app and its managed WebView2 references.
    internal static void Extract(string exe, string output)
    {
        byte[] image = File.ReadAllBytes(exe);
        Console.WriteLine($"EXE {Convert.ToHexString(SHA256.HashData(image))}");
        int marker = image.AsSpan().IndexOf(Convert.FromHexString(
            "8B1202B96A612038727B930214D7A03213F5B9E6EFAE3318EE3B2DCE24B36AAE"));
        if (marker < 8) throw new InvalidDataException("Missing bundle marker");
        using var stream = new MemoryStream(image);
        using var reader = new BinaryReader(stream);
        stream.Position = BitConverter.ToInt64(image, marker - 8);
        if (reader.ReadInt32() != 6 || reader.ReadInt32() != 0) throw new InvalidDataException("Expected .NET bundle v6");
        int count = reader.ReadInt32();
        Console.WriteLine($"Bundle {reader.ReadString()}, {count} files");
        stream.Position += 40; // deps.json, runtimeconfig.json, flags
        Directory.CreateDirectory(output);
        for (int i = 0; i < count; i++)
        {
            long offset = reader.ReadInt64(), size = reader.ReadInt64(), compressed = reader.ReadInt64();
            byte type = reader.ReadByte();
            string name = reader.ReadString();
            if (type != 1 || name is not ("L1Browser.dll" or "Microsoft.Web.WebView2.Core.dll" or
                "Microsoft.Web.WebView2.Wpf.dll" or "Microsoft.Web.WebView2.WinForms.dll")) continue;
            if (size is <= 0 or > 64 * 1024 * 1024 || compressed < 0) throw new InvalidDataException(name);
            using var raw = new MemoryStream(image, checked((int)offset), checked((int)(compressed == 0 ? size : compressed)), false);
            using Stream contents = compressed == 0 ? raw : new DeflateStream(raw, CompressionMode.Decompress);
            byte[] data = new byte[size];
            contents.ReadExactly(data);
            if (contents.ReadByte() != -1) throw new InvalidDataException(name);
            File.WriteAllBytes(Path.Combine(output, name), data);
            Console.WriteLine($"{name} {data.Length} SHA256={Convert.ToHexString(SHA256.HashData(data))}");
        }
        if (!File.Exists(Path.Combine(output, "L1Browser.dll"))) throw new InvalidDataException("Missing L1Browser.dll");
    }
}
