using System.IO;
using System.Windows.Media;

namespace SpaceMap.Models;

/// <summary>磁盘选择器 / 欢迎页磁盘卡片使用的驱动器信息。</summary>
public sealed class DriveItem
{
    public string Path { get; init; } = string.Empty;
    public string Letter { get; init; } = string.Empty;
    public string Label { get; init; } = string.Empty;
    public string TotalText { get; init; } = string.Empty;
    public string FreeText { get; init; } = string.Empty;
    public string UsedSummary { get; init; } = string.Empty;
    public string FreeSummary { get; init; } = string.Empty;
    public double UsagePercent { get; init; }
    public Brush UsageBrush { get; init; } = Brushes.DodgerBlue;
    public bool IsSystem { get; init; }

    public string Display =>
        $"{Letter}\\  ·  {Label}  ·  可用 {FreeText} / {TotalText}";

    public override string ToString() => Display;

    public static List<DriveItem> LoadDrives()
    {
        var result = new List<DriveItem>();
        DriveInfo[] drives;
        try
        {
            drives = DriveInfo.GetDrives();
        }
        catch
        {
            return result;
        }

        var systemRoot = System.IO.Path.GetPathRoot(Environment.SystemDirectory) ?? "C:\\";

        foreach (var drive in drives)
        {
            try
            {
                if (!drive.IsReady) continue;
                if (drive.DriveType != DriveType.Fixed && drive.DriveType != DriveType.Removable) continue;

                var total = drive.TotalSize;
                if (total <= 0) continue;
                var free = drive.AvailableFreeSpace;
                var used = Math.Max(0, total - free);
                var percent = Math.Clamp(used * 100.0 / total, 0, 100);

                var letter = drive.Name.TrimEnd('\\');
                var label = string.IsNullOrWhiteSpace(drive.VolumeLabel)
                    ? (drive.DriveType == DriveType.Removable ? "可移动磁盘" : "本地磁盘")
                    : drive.VolumeLabel.Trim();
                var isSystem = string.Equals(drive.Name, systemRoot, StringComparison.OrdinalIgnoreCase);

                var brushColor = percent >= 90
                    ? Color.FromRgb(0xEF, 0x44, 0x44)
                    : percent >= 75
                        ? Color.FromRgb(0xF5, 0x9E, 0x0B)
                        : Color.FromRgb(0x4C, 0x8D, 0xFF);
                var brush = new SolidColorBrush(brushColor);
                brush.Freeze();

                result.Add(new DriveItem
                {
                    Path = drive.Name,
                    Letter = letter,
                    Label = label,
                    TotalText = Services.SizeFormatter.Format(total),
                    FreeText = Services.SizeFormatter.Format(free),
                    UsedSummary = $"已用 {Services.SizeFormatter.Format(used)} ({percent:0}%)",
                    FreeSummary = $"可用 {Services.SizeFormatter.Format(free)}",
                    UsagePercent = percent,
                    UsageBrush = brush,
                    IsSystem = isSystem,
                });
            }
            catch
            {
                // 某个驱动器不可访问时跳过即可。
            }
        }

        return result
            .OrderBy(d => d.Path, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }
}
