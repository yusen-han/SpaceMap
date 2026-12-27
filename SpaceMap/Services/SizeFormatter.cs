using System.Globalization;

namespace SpaceMap.Services;

public static class SizeFormatter
{
    private static readonly string[] Units = { "B", "KB", "MB", "GB", "TB", "PB" };

    public static string Format(long bytes)
    {
        if (bytes < 0) bytes = 0;
        if (bytes < 1024) return bytes.ToString("N0", CultureInfo.InvariantCulture) + " B";

        double value = bytes;
        var unit = 0;
        while (value >= 1024 && unit < Units.Length - 1)
        {
            value /= 1024;
            unit++;
        }

        var text = value >= 100 ? value.ToString("0", CultureInfo.InvariantCulture)
            : value >= 10 ? value.ToString("0.0", CultureInfo.InvariantCulture)
            : value.ToString("0.00", CultureInfo.InvariantCulture);
        return text + " " + Units[unit];
    }

    public static string FormatExact(long bytes) =>
        bytes.ToString("N0", CultureInfo.InvariantCulture) + " 字节";

    public static string FormatPercent(double ratio)
    {
        if (ratio <= 0) return "0%";
        var percent = ratio * 100;
        if (percent >= 10) return percent.ToString("0.0", CultureInfo.InvariantCulture) + "%";
        if (percent >= 0.1) return percent.ToString("0.00", CultureInfo.InvariantCulture) + "%";
        return "<0.01%";
    }
}
