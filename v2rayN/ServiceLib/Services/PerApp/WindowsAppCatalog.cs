namespace ServiceLib.Services.PerApp;

// SaeidN: clean-room app catalog for the Per-App picker. Collects installed
// apps from Start Menu / Desktop shortcuts and running processes so the user
// ticks programs instead of typing exe names into guiNConfig.json.
public sealed class AppCatalogEntry
{
    public string Label { get; init; } = string.Empty;
    public string ExePath { get; init; } = string.Empty;
    public bool IsSystem { get; init; }
    public string Source { get; init; } = string.Empty;

    public string ExeName => WindowsAppCatalog.FileNameOf(ExePath);
}

public static class WindowsAppCatalog
{
    private static readonly Regex UninstallerPattern = new(
        @"unins|uninstall", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly ConcurrentDictionary<string, byte[]?> IconCache = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>File name of a Windows path, on any OS (Path.GetFileName
    /// does not split on backslash off Windows).</summary>
    public static string FileNameOf(string? path)
        => path.IsNullOrEmpty() ? string.Empty : path.Split('\\', '/').LastOrDefault() ?? string.Empty;

    public static string LabelOf(string? path)
    {
        var name = FileNameOf(path);
        var dot = name.LastIndexOf('.');
        return dot > 0 ? name[..dot] : name;
    }

    public static bool IsUninstaller(string? labelOrPath)
        => labelOrPath.IsNotEmpty() && UninstallerPattern.IsMatch(labelOrPath);

    public static bool IsSystemPath(string? exePath, string? windowsDir)
    {
        if (exePath.IsNullOrEmpty() || windowsDir.IsNullOrEmpty())
        {
            return false;
        }
        var dir = windowsDir.TrimEnd('\\', '/') + "\\";
        return exePath.Replace('/', '\\').StartsWith(dir, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Dedupe by lowercased exe path (first label wins), drop
    /// uninstallers and non-exe entries, sort by label.</summary>
    public static List<AppCatalogEntry> Merge(IEnumerable<AppCatalogEntry> entries)
    {
        var byPath = new Dictionary<string, AppCatalogEntry>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in entries)
        {
            if (entry.ExePath.IsNullOrEmpty()
                || !entry.ExePath.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
                || IsUninstaller(entry.Label)
                || IsUninstaller(LabelOf(entry.ExePath)))
            {
                continue;
            }
            byPath.TryAdd(entry.ExePath, entry);
        }
        return byPath.Values
            .OrderBy(t => t.Label, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(t => t.ExePath, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>A legacy bare-name entry ("firefox.exe") matches a catalog row
    /// with that exe name; a full path matches only itself.</summary>
    public static bool MatchesSelection(AppCatalogEntry entry, string? selected)
    {
        if (selected.IsNullOrEmpty())
        {
            return false;
        }
        if (selected.Contains('\\') || selected.Contains('/'))
        {
            return string.Equals(entry.ExePath, selected, StringComparison.OrdinalIgnoreCase);
        }
        return string.Equals(entry.ExeName, selected, StringComparison.OrdinalIgnoreCase);
    }

    public static bool IsBareName(string? selected)
        => selected.IsNotEmpty() && !selected.Contains('\\') && !selected.Contains('/');

    /// <summary>Load the catalog; empty on non-Windows. Runs off the UI
    /// thread at the call site (shortcut resolution + process scan).</summary>
    public static List<AppCatalogEntry> Load()
    {
        if (!Utils.IsWindows())
        {
            return [];
        }
        var windowsDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        var entries = new List<AppCatalogEntry>();

        foreach (var (folder, source) in new[]
                 {
                     (Environment.SpecialFolder.CommonPrograms, "Start Menu"),
                     (Environment.SpecialFolder.Programs, "Start Menu"),
                     (Environment.SpecialFolder.CommonDesktopDirectory, "Desktop"),
                     (Environment.SpecialFolder.DesktopDirectory, "Desktop"),
                 })
        {
            var dir = Environment.GetFolderPath(folder);
            if (dir.IsNullOrEmpty() || !Directory.Exists(dir))
            {
                continue;
            }
            IEnumerable<string> shortcuts;
            try
            {
                shortcuts = Directory.EnumerateFiles(dir, "*.lnk", SearchOption.AllDirectories);
            }
            catch
            {
                continue;
            }
            foreach (var shortcut in shortcuts)
            {
                try
                {
                    var target = ResolveShortcut(shortcut);
                    if (target.IsNullOrEmpty()
                        || !target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
                        || !File.Exists(target))
                    {
                        continue;
                    }
                    entries.Add(new AppCatalogEntry
                    {
                        Label = Path.GetFileNameWithoutExtension(shortcut),
                        ExePath = target,
                        IsSystem = IsSystemPath(target, windowsDir),
                        Source = source,
                    });
                }
                catch
                {
                    // one broken shortcut must not sink the catalog
                }
            }
        }

        foreach (var process in Process.GetProcesses())
        {
            try
            {
                var path = process.MainModule?.FileName;
                if (path.IsNullOrEmpty()
                    || !path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                entries.Add(new AppCatalogEntry
                {
                    Label = Path.GetFileNameWithoutExtension(path),
                    ExePath = path,
                    IsSystem = IsSystemPath(path, windowsDir),
                    Source = "Running",
                });
            }
            catch
            {
                // elevated/system processes refuse MainModule; skip them
            }
            finally
            {
                process.Dispose();
            }
        }

        return Merge(entries);
    }

    // IShellLinkW shortcut resolution (clean-room COM interop).
    private static string? ResolveShortcut(string shortcutPath)
    {
        var link = (IShellLinkW)new ShellLink();
        try
        {
            ((IPersistFile)link).Load(shortcutPath, 0);
            var buffer = new StringBuilder(1024);
            link.GetPath(buffer, buffer.Capacity, IntPtr.Zero, 0);
            var target = buffer.ToString();
            return target.IsNullOrEmpty() ? null : target;
        }
        finally
        {
            Marshal.ReleaseComObject(link);
        }
    }

    [ComImport]
    [Guid("00021401-0000-0000-C000-000000000046")]
    private class ShellLink
    {
    }

    [ComImport]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    [Guid("000214F9-0000-0000-C000-000000000046")]
    private interface IShellLinkW
    {
        void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszFile, int cchMaxPath, IntPtr pfd, uint fFlags);
        void GetIDList(out IntPtr ppidl);
        void SetIDList(IntPtr pidl);
        void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszName, int cchMaxName);
        void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string pszName);
        void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszDir, int cchMaxPath);
        void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string pszDir);
        void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszArgs, int cchMaxPath);
        void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string pszArgs);
        void GetHotkey(out short pwHotkey);
        void SetHotkey(short wHotkey);
        void GetShowCmd(out int piShowCmd);
        void SetShowCmd(int iShowCmd);
        void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszIconPath, int cchIconPath, out int piIcon);
        void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string pszIconPath, int iIcon);
        void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string pszPathRel, uint dwReserved);
        void Resolve(IntPtr hwnd, uint fFlags);
        void SetPath([MarshalAs(UnmanagedType.LPWStr)] string pszFile);
    }

    [ComImport]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    [Guid("0000010B-0000-0000-C000-000000000046")]
    private interface IPersistFile
    {
        void GetClassID(out Guid pClassID);
        void IsDirty();
        void Load([MarshalAs(UnmanagedType.LPWStr)] string pszFileName, uint dwMode);
        void Save([MarshalAs(UnmanagedType.LPWStr)] string? pszFileName, bool fRemember);
        void SaveCompleted([MarshalAs(UnmanagedType.LPWStr)] string? pszFileName);
        void GetCurFile([MarshalAs(UnmanagedType.LPWStr)] out string ppszFileName);
    }

    /// <summary>32px icon of an exe as PNG bytes, cached; null when the
    /// shell has none or off Windows. Lazy: called per visible row.</summary>
    public static byte[]? GetIconPng(string? exePath)
    {
        if (exePath.IsNullOrEmpty() || !Utils.IsWindows())
        {
            return null;
        }
        return IconCache.GetOrAdd(exePath, static path =>
        {
            try
            {
                return ExtractIconPng(path);
            }
            catch
            {
                return null;
            }
        });
    }

    private static byte[]? ExtractIconPng(string exePath)
    {
        var info = new ShFileInfo();
        var result = SHGetFileInfo(exePath, 0, ref info, (uint)Marshal.SizeOf<ShFileInfo>(),
            ShgfiIcon | ShgfiLargeIcon);
        if (result == IntPtr.Zero || info.hIcon == IntPtr.Zero)
        {
            return null;
        }
        try
        {
            return IconToPng(info.hIcon);
        }
        finally
        {
            DestroyIcon(info.hIcon);
        }
    }

    // HICON -> PNG via GDI: draw into a 32bpp DIB and encode with a minimal
    // PNG writer (no System.Drawing dependency in ServiceLib).
    private static byte[]? IconToPng(IntPtr hIcon)
    {
        const int size = 32;
        var screenDc = GetDC(IntPtr.Zero);
        if (screenDc == IntPtr.Zero)
        {
            return null;
        }
        var memDc = CreateCompatibleDC(screenDc);
        var header = new BitmapInfoHeader
        {
            biSize = (uint)Marshal.SizeOf<BitmapInfoHeader>(),
            biWidth = size,
            biHeight = -size, // top-down
            biPlanes = 1,
            biBitCount = 32,
            biCompression = 0, // BI_RGB
        };
        var dib = CreateDIBSection(memDc, ref header, 0, out var bits, IntPtr.Zero, 0);
        try
        {
            if (memDc == IntPtr.Zero || dib == IntPtr.Zero || bits == IntPtr.Zero)
            {
                return null;
            }
            var old = SelectObject(memDc, dib);
            try
            {
                if (!DrawIconEx(memDc, 0, 0, hIcon, size, size, 0, IntPtr.Zero, DiNormal))
                {
                    return null;
                }
                var bgra = new byte[size * size * 4];
                Marshal.Copy(bits, bgra, 0, bgra.Length);
                // BGRA -> RGBA; a fully transparent icon keeps its RGB with
                // alpha forced opaque so it stays visible.
                var anyAlpha = false;
                for (var i = 0; i < bgra.Length; i += 4)
                {
                    (bgra[i], bgra[i + 2]) = (bgra[i + 2], bgra[i]);
                    anyAlpha |= bgra[i + 3] != 0;
                }
                if (!anyAlpha)
                {
                    for (var i = 3; i < bgra.Length; i += 4)
                    {
                        bgra[i] = 255;
                    }
                }
                return PngEncoder.EncodeRgba(size, size, bgra);
            }
            finally
            {
                SelectObject(memDc, old);
            }
        }
        finally
        {
            if (dib != IntPtr.Zero)
            {
                DeleteObject(dib);
            }
            if (memDc != IntPtr.Zero)
            {
                DeleteDC(memDc);
            }
            ReleaseDC(IntPtr.Zero, screenDc);
        }
    }

    private const uint ShgfiIcon = 0x000000100;
    private const uint ShgfiLargeIcon = 0x000000000;
    private const uint DiNormal = 0x0003;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ShFileInfo
    {
        public IntPtr hIcon;
        public int iIcon;
        public uint dwAttributes;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string szDisplayName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)]
        public string szTypeName;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapInfoHeader
    {
        public uint biSize;
        public int biWidth;
        public int biHeight;
        public ushort biPlanes;
        public ushort biBitCount;
        public uint biCompression;
        public uint biSizeImage;
        public int biXPelsPerMeter;
        public int biYPelsPerMeter;
        public uint biClrUsed;
        public uint biClrImportant;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr SHGetFileInfo(string pszPath, uint dwFileAttributes, ref ShFileInfo psfi, uint cbFileInfo, uint uFlags);

    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr hIcon);

    [DllImport("user32.dll")]
    private static extern IntPtr GetDC(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern int ReleaseDC(IntPtr hWnd, IntPtr hDc);

    [DllImport("user32.dll")]
    private static extern bool DrawIconEx(IntPtr hDc, int xLeft, int yTop, IntPtr hIcon, int cxWidth, int cyWidth, uint istepIfAniCur, IntPtr hbrFlickerFreeDraw, uint diFlags);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateCompatibleDC(IntPtr hDc);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteDC(IntPtr hDc);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateDIBSection(IntPtr hDc, ref BitmapInfoHeader pbmi, uint usage, out IntPtr ppvBits, IntPtr hSection, uint offset);

    [DllImport("gdi32.dll")]
    private static extern IntPtr SelectObject(IntPtr hDc, IntPtr hObject);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(IntPtr hObject);
}

// Minimal PNG encoder (RGBA8, stored-deflate via ZLibStream) for app icons.
internal static class PngEncoder
{
    public static byte[] EncodeRgba(int width, int height, byte[] rgba)
    {
        using var stream = new MemoryStream();
        stream.Write([137, 80, 78, 71, 13, 10, 26, 10]);

        var ihdr = new byte[13];
        WriteBigEndian(ihdr, 0, width);
        WriteBigEndian(ihdr, 4, height);
        ihdr[8] = 8; // bit depth
        ihdr[9] = 6; // RGBA
        WriteChunk(stream, "IHDR", ihdr);

        using var raw = new MemoryStream();
        for (var y = 0; y < height; y++)
        {
            raw.WriteByte(0); // filter: none
            raw.Write(rgba, y * width * 4, width * 4);
        }
        using var compressed = new MemoryStream();
        using (var zlib = new System.IO.Compression.ZLibStream(
                   compressed, System.IO.Compression.CompressionLevel.Fastest, leaveOpen: true))
        {
            raw.Position = 0;
            raw.CopyTo(zlib);
        }
        WriteChunk(stream, "IDAT", compressed.ToArray());
        WriteChunk(stream, "IEND", []);
        return stream.ToArray();
    }

    private static void WriteChunk(Stream stream, string type, byte[] data)
    {
        var length = new byte[4];
        WriteBigEndian(length, 0, data.Length);
        stream.Write(length);
        var typeBytes = Encoding.ASCII.GetBytes(type);
        stream.Write(typeBytes);
        stream.Write(data);
        var crcData = new byte[typeBytes.Length + data.Length];
        typeBytes.CopyTo(crcData, 0);
        data.CopyTo(crcData, typeBytes.Length);
        var crc = new byte[4];
        WriteBigEndian(crc, 0, (int)Crc32(crcData));
        stream.Write(crc);
    }

    private static void WriteBigEndian(byte[] buffer, int offset, int value)
    {
        buffer[offset] = (byte)(value >> 24);
        buffer[offset + 1] = (byte)(value >> 16);
        buffer[offset + 2] = (byte)(value >> 8);
        buffer[offset + 3] = (byte)value;
    }

    private static uint Crc32(byte[] data)
    {
        var crc = 0xFFFFFFFFu;
        foreach (var b in data)
        {
            crc ^= b;
            for (var i = 0; i < 8; i++)
            {
                crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xEDB88320u : crc >> 1;
            }
        }
        return crc ^ 0xFFFFFFFFu;
    }
}
