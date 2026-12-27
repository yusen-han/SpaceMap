using System.IO;
using System.Windows.Media;
using SpaceMap.Models;

namespace SpaceMap.Services;

/// <summary>
/// 按扩展名把文件归类，并为图块生成稳定的颜色（同类文件按扩展名做轻微明暗变化）。
/// </summary>
public static class FileClassifier
{
    private static readonly Dictionary<string, FileCategory> ExtensionMap = BuildMap();

    private static readonly HashSet<string> SystemNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "pagefile.sys", "hiberfil.sys", "swapfile.sys", "desktop.ini", "ntuser.dat",
        "usrclass.dat", "ntuser.ini", "$mft", "$logfile", "$bitmap", "$boot", "$volume",
        "$attrdef", "$upcase", "$extend", "$secure", "$badclus", "$objid", "$quota",
        "$reparse", "$usnjrnl", "$efs", "bootmgr", "bootnxt", "bcd", "winload.exe",
        "winload.efi", "ntoskrnl.exe", "hal.dll", "system32", "syswow64",
    };

    private static readonly Dictionary<string, Color> ColorCache = new();
    private static readonly object ColorLock = new();

    private static Dictionary<string, FileCategory> BuildMap()
    {
        var map = new Dictionary<string, FileCategory>(StringComparer.OrdinalIgnoreCase);

        void Add(FileCategory category, params string[] extensions)
        {
            foreach (var ext in extensions)
                map[ext] = category;
        }

        Add(FileCategory.Video,
            ".mp4", ".mkv", ".avi", ".mov", ".wmv", ".flv", ".webm", ".m4v", ".mpg", ".mpeg",
            ".ts", ".rmvb", ".rm", ".3gp", ".vob", ".m2ts", ".mts", ".asf", ".f4v", ".ogv");

        Add(FileCategory.Image,
            ".jpg", ".jpeg", ".png", ".gif", ".bmp", ".webp", ".tif", ".tiff", ".svg", ".ico",
            ".psd", ".ai", ".raw", ".cr2", ".cr3", ".nef", ".arw", ".heic", ".avif", ".emf",
            ".wmf", ".jfif", ".psb", ".xcf", ".dng");

        Add(FileCategory.Audio,
            ".mp3", ".wav", ".flac", ".aac", ".ogg", ".wma", ".m4a", ".ape", ".opus", ".mid",
            ".midi", ".aiff", ".amr", ".dsf", ".mka", ".ac3", ".m4b");

        Add(FileCategory.Document,
            ".doc", ".docx", ".xls", ".xlsx", ".xlsm", ".ppt", ".pptx", ".pdf", ".txt", ".rtf",
            ".md", ".csv", ".odt", ".ods", ".odp", ".epub", ".mobi", ".pages", ".numbers",
            ".key", ".wps", ".et", ".dps", ".xps", ".chm", ".tex", ".tsv", ".one", ".vsd",
            ".vsdx", ".pub", ".ofd", ".caj");

        Add(FileCategory.Archive,
            ".zip", ".rar", ".7z", ".tar", ".gz", ".bz2", ".xz", ".iso", ".cab", ".tgz",
            ".zst", ".lz4", ".lzma", ".img", ".wim", ".vhd", ".vhdx", ".vmdk", ".dmg",
            ".arj", ".lzh", ".zipx", ".001", ".part1");

        Add(FileCategory.Program,
            ".exe", ".dll", ".msi", ".com", ".scr", ".ocx", ".drv", ".appx", ".msix", ".apk",
            ".deb", ".rpm", ".so", ".dylib", ".jar", ".war", ".node", ".pdb", ".lib", ".a",
            ".obj", ".o", ".class", ".swf", ".xll", ".cpl", ".tlb", ".winmd");

        Add(FileCategory.Code,
            ".cs", ".js", ".mjs", ".cjs", ".ts", ".tsx", ".jsx", ".py", ".java", ".c", ".cpp",
            ".cc", ".cxx", ".h", ".hpp", ".go", ".rs", ".rb", ".php", ".html", ".htm", ".css",
            ".scss", ".sass", ".less", ".json", ".xml", ".yaml", ".yml", ".toml", ".sql",
            ".sh", ".bat", ".cmd", ".ps1", ".psm1", ".vue", ".svelte", ".kt", ".kts", ".swift",
            ".m", ".mm", ".r", ".lua", ".dart", ".gradle", ".props", ".targets", ".csproj",
            ".vbproj", ".fsproj", ".sln", ".xaml", ".razor", ".cshtml", ".ipynb", ".cmake",
            ".makefile", ".dockerfile", ".proto", ".graphql", ".ini", ".cfg", ".conf", ".editorconfig");

        Add(FileCategory.System,
            ".sys", ".mui", ".cat", ".inf", ".reg", ".manifest", ".mum", ".policy", ".default",
            ".template", ".theme", ".themepack", ".fon", ".ttc");

        return map;
    }

    public static string NormalizeExtension(string fileName)
    {
        var ext = Path.GetExtension(fileName);
        return string.IsNullOrEmpty(ext) ? string.Empty : ext.ToLowerInvariant();
    }

    public static FileCategory Classify(string fileName, bool isDirectory)
    {
        if (isDirectory) return FileCategory.Other;
        if (SystemNames.Contains(fileName)) return FileCategory.System;
        var ext = NormalizeExtension(fileName);
        if (ext.Length == 0) return FileCategory.Other;
        return ExtensionMap.TryGetValue(ext, out var category) ? category : FileCategory.Other;
    }

    /// <summary>
    /// 图块颜色：类别基色 + 按扩展名产生的轻微明暗变化，让同类文件之间也有辨识度。
    /// </summary>
    public static Color GetTileColor(FileCategory category, string extension)
    {
        var key = ((int)category).ToString() + "|" + extension;
        lock (ColorLock)
        {
            if (ColorCache.TryGetValue(key, out var cached)) return cached;
        }

        var baseColor = FileCategories.Get(category).Color;
        var delta = 0.0;
        if (!string.IsNullOrEmpty(extension))
        {
            uint hash = 2166136261;
            foreach (var ch in extension)
            {
                hash ^= ch;
                hash *= 16777619;
            }
            delta = ((int)(hash % 17) - 8) / 100.0; // -8% .. +8%
        }

        var color = Blend(baseColor, delta);
        lock (ColorLock)
        {
            ColorCache[key] = color;
        }
        return color;
    }

    private static Color Blend(Color color, double delta)
    {
        if (Math.Abs(delta) < 0.0001) return color;
        var target = delta > 0 ? Colors.White : Colors.Black;
        var t = Math.Abs(delta);
        return Color.FromRgb(
            (byte)Math.Clamp(color.R + (target.R - color.R) * t, 0, 255),
            (byte)Math.Clamp(color.G + (target.G - color.G) * t, 0, 255),
            (byte)Math.Clamp(color.B + (target.B - color.B) * t, 0, 255));
    }
}
