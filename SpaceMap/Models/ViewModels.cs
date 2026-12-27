using System.Windows.Media;
using SpaceMap.Services;

namespace SpaceMap.Models;

/// <summary>图例条目。</summary>
public sealed class CategoryLegendItem
{
    public string Label { get; init; } = string.Empty;
    public Brush Brush { get; init; } = Brushes.Gray;
}

/// <summary>右侧面板“类型构成”的一行。</summary>
public sealed class CategorySlice
{
    public FileCategory Category { get; init; }
    public string Label { get; init; } = string.Empty;
    public Brush Brush { get; init; } = Brushes.Gray;
    public long Size { get; init; }
    public double Percent { get; init; }
    public string SizeText { get; init; } = string.Empty;
    public string PercentText { get; init; } = string.Empty;
}

/// <summary>右侧面板“最大的文件”的一行。</summary>
public sealed class TopFileItem
{
    public int Rank { get; init; }
    public FileNode Node { get; init; } = null!;
    public string Name => Node.Name;
    public string Path => Node.FullPath;
    public string SizeText { get; init; } = string.Empty;
    public Brush Brush { get; init; } = Brushes.Gray;
}

public sealed class ViewStats
{
    public Dictionary<FileCategory, long> ByCategory { get; } = new();
    public List<FileNode> TopFiles { get; } = new();
    public long Total { get; set; }
}

/// <summary>一次遍历同时得到当前视图的分类构成和最大的 N 个文件。</summary>
public static class TreeStats
{
    public static ViewStats Compute(FileNode root, SizeBasis basis, int topN)
    {
        var stats = new ViewStats { Total = root.GetSize(basis) };
        var heap = new PriorityQueue<FileNode, long>();
        var stack = new Stack<FileNode>();
        stack.Push(root);

        while (stack.Count > 0)
        {
            var node = stack.Pop();
            if (node.IsDirectory)
            {
                if (node.Children is null) continue;
                for (var i = 0; i < node.Children.Count; i++) stack.Push(node.Children[i]);
                continue;
            }

            var size = node.GetSize(basis);
            if (size <= 0) continue;

            stats.ByCategory.TryGetValue(node.Category, out var current);
            stats.ByCategory[node.Category] = current + size;

            if (topN > 0)
            {
                if (heap.Count < topN)
                {
                    heap.Enqueue(node, size);
                }
                else if (heap.TryPeek(out _, out var smallest) && size > smallest)
                {
                    heap.Dequeue();
                    heap.Enqueue(node, size);
                }
            }
        }

        while (heap.Count > 0) stats.TopFiles.Add(heap.Dequeue());
        stats.TopFiles.Sort((a, b) => b.GetSize(basis).CompareTo(a.GetSize(basis)));
        return stats;
    }
}
