using System.Windows.Media;

namespace SpaceMap.Models;

public enum FileCategory
{
    Video,
    Image,
    Audio,
    Document,
    Archive,
    Program,
    Code,
    System,
    Other,
}

public sealed record CategoryInfo(FileCategory Category, string Label, string Badge, Color Color);

public static class FileCategories
{
    public static readonly IReadOnlyList<CategoryInfo> All = new[]
    {
        new CategoryInfo(FileCategory.Video, "视频", "视", Color.FromRgb(0xD9, 0x4F, 0x3D)),
        new CategoryInfo(FileCategory.Image, "图片", "图", Color.FromRgb(0xC9, 0x8A, 0x26)),
        new CategoryInfo(FileCategory.Audio, "音频", "音", Color.FromRgb(0x7C, 0x5C, 0xD6)),
        new CategoryInfo(FileCategory.Document, "文档", "文", Color.FromRgb(0x34, 0x78, 0xE0)),
        new CategoryInfo(FileCategory.Archive, "压缩包", "压", Color.FromRgb(0x23, 0x93, 0x6B)),
        new CategoryInfo(FileCategory.Program, "程序", "程", Color.FromRgb(0xA8, 0x55, 0xC7)),
        new CategoryInfo(FileCategory.Code, "代码", "码", Color.FromRgb(0x1B, 0x93, 0xA0)),
        new CategoryInfo(FileCategory.System, "系统", "系", Color.FromRgb(0x56, 0x68, 0x86)),
        new CategoryInfo(FileCategory.Other, "其他", "他", Color.FromRgb(0x6B, 0x76, 0x85)),
    };

    private static readonly Dictionary<FileCategory, CategoryInfo> ByCategory =
        All.ToDictionary(c => c.Category);

    public static CategoryInfo Get(FileCategory category) => ByCategory[category];
}
