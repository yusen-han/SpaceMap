using System.Windows;
using SpaceMap.Models;

namespace SpaceMap.Controls;

internal readonly record struct WeightedItem(FileNode Node, double Weight);

internal readonly record struct WeightedRect(FileNode Node, Rect Rect);

/// <summary>
/// Squarified treemap 布局（Bruls, Huizing, van Wijk）：按面积比例切分矩形，并尽量让图块接近正方形。
/// 输入项必须按权重从大到小排序且权重为正。
/// </summary>
internal static class Squarify
{
    public static void Layout(List<WeightedItem> items, Rect bounds, List<WeightedRect> output)
    {
        output.Clear();
        if (items.Count == 0 || bounds.Width <= 0.01 || bounds.Height <= 0.01) return;

        // 权重可以是任意单位（这里是字节数）：先换算成面积，保证所有行铺满整个矩形。
        double totalWeight = 0;
        for (var i = 0; i < items.Count; i++) totalWeight += Math.Max(0, items[i].Weight);
        if (totalWeight <= 0) return;
        var scale = bounds.Width * bounds.Height / totalWeight;

        var rect = bounds;
        var start = 0;
        while (start < items.Count && rect.Width > 0.01 && rect.Height > 0.01)
        {
            var side = Math.Min(rect.Width, rect.Height);
            var end = start;
            double sum = 0, min = double.MaxValue, max = 0, bestWorst = double.MaxValue;

            while (end < items.Count)
            {
                var weight = items[end].Weight * scale;
                if (weight <= 0) { end++; continue; }

                var newSum = sum + weight;
                var newMin = Math.Min(min, weight);
                var newMax = Math.Max(max, weight);
                var worst = Worst(newSum, newMin, newMax, side);

                if (end > start && worst > bestWorst) break;

                sum = newSum;
                min = newMin;
                max = newMax;
                bestWorst = worst;
                end++;
            }

            if (end == start) break;

            if (rect.Width >= rect.Height)
            {
                // 沿左侧竖排一列，列宽 = 该行总面积 / 高度。
                var colWidth = Math.Min(rect.Width, sum / rect.Height);
                var y = rect.Y;
                for (var i = start; i < end; i++)
                {
                    var weight = items[i].Weight * scale;
                    if (weight <= 0) continue;
                    var h = weight / sum * rect.Height;
                    output.Add(new WeightedRect(items[i].Node, new Rect(rect.X, y, colWidth, h)));
                    y += h;
                }
                rect = new Rect(rect.X + colWidth, rect.Y, Math.Max(0, rect.Width - colWidth), rect.Height);
            }
            else
            {
                // 沿顶部横排一行，行高 = 该行总面积 / 宽度。
                var rowHeight = Math.Min(rect.Height, sum / rect.Width);
                var x = rect.X;
                for (var i = start; i < end; i++)
                {
                    var weight = items[i].Weight * scale;
                    if (weight <= 0) continue;
                    var w = weight / sum * rect.Width;
                    output.Add(new WeightedRect(items[i].Node, new Rect(x, rect.Y, w, rowHeight)));
                    x += w;
                }
                rect = new Rect(rect.X, rect.Y + rowHeight, rect.Width, Math.Max(0, rect.Height - rowHeight));
            }

            start = end;
        }
    }

    /// <summary>当前行最差长宽比（越小越接近正方形）。</summary>
    internal static double Worst(double sum, double min, double max, double side)
    {
        if (sum <= 0 || min <= 0 || side <= 0) return double.MaxValue;
        var s2 = side * side;
        var sum2 = sum * sum;
        return Math.Max(s2 * max / sum2, sum2 / (s2 * min));
    }
}
