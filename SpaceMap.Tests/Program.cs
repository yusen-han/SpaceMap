using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using SpaceMap.Controls;
using SpaceMap.Models;
using SpaceMap.Services;

namespace SpaceMap.Tests;

internal static class Program
{
    private static int _passed;
    private static int _failed;

    [STAThread]
    private static int Main()
    {
        Run("SizeFormatter", TestSizeFormatter);
        Run("DiskScanner.Allocate", TestAllocate);
        Run("FileClassifier", TestClassifier);
        Run("Squarify invariants", TestSquarify);
        Run("Squarify aspect ratios", TestSquarifyAspect);
        Run("Scanner totals and stats", TestScanner);
        Run("FileNode.Detach", TestDetach);
        Run("TreeStats", TestTreeStats);
        Run("TreemapView layout and render", TestTreemapView);

        Console.WriteLine();
        Console.WriteLine($"passed: {_passed}, failed: {_failed}");
        return _failed == 0 ? 0 : 1;
    }

    private static void Run(string name, Action test)
    {
        try
        {
            test();
            _passed++;
            Console.WriteLine($"PASS  {name}");
        }
        catch (Exception ex)
        {
            _failed++;
            Console.WriteLine($"FAIL  {name}: {ex.Message}");
        }
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }

    private static void AssertEqual<T>(T expected, T actual, string what)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
            throw new Exception($"{what}: expected {expected}, got {actual}");
    }

    private static void TestSizeFormatter()
    {
        AssertEqual("0 B", SizeFormatter.Format(0), "zero");
        AssertEqual("1,023 B", SizeFormatter.Format(1023), "bytes");
        AssertEqual("1.00 KB", SizeFormatter.Format(1024), "kb");
        AssertEqual("1.50 MB", SizeFormatter.Format(1024L * 1024 + 512 * 1024), "mb");
        AssertEqual("2.00 GB", SizeFormatter.Format(2L * 1024 * 1024 * 1024), "gb");
        AssertEqual("1000 GB", SizeFormatter.Format(1000L * 1024 * 1024 * 1024), "large");
        AssertEqual("50.0%", SizeFormatter.FormatPercent(0.5), "percent");
        AssertEqual("<0.01%", SizeFormatter.FormatPercent(0.00001), "tiny percent");
    }

    private static void TestAllocate()
    {
        AssertEqual(0L, DiskScanner.Allocate(0, 4096), "empty");
        AssertEqual(4096L, DiskScanner.Allocate(1, 4096), "one byte");
        AssertEqual(4096L, DiskScanner.Allocate(4096, 4096), "exact cluster");
        AssertEqual(8192L, DiskScanner.Allocate(4097, 4096), "cluster + 1");
        AssertEqual(1024L, DiskScanner.Allocate(1000, 1024), "custom cluster");
    }

    private static void TestClassifier()
    {
        AssertEqual(FileCategory.Video, FileClassifier.Classify("movie.MP4", false), "mp4");
        AssertEqual(FileCategory.Image, FileClassifier.Classify("photo.jpg", false), "jpg");
        AssertEqual(FileCategory.Document, FileClassifier.Classify("report.pdf", false), "pdf");
        AssertEqual(FileCategory.Archive, FileClassifier.Classify("backup.7z", false), "7z");
        AssertEqual(FileCategory.Program, FileClassifier.Classify("app.exe", false), "exe");
        AssertEqual(FileCategory.System, FileClassifier.Classify("pagefile.sys", false), "pagefile");
        AssertEqual(FileCategory.Code, FileClassifier.Classify("main.cs", false), "cs");
        AssertEqual(FileCategory.Other, FileClassifier.Classify("unknown.zzz", false), "unknown");
        AssertEqual(FileCategory.Other, FileClassifier.Classify("noext", false), "no extension");
        AssertEqual(".mp4", FileClassifier.NormalizeExtension("movie.MP4"), "normalize ext");

        var a = FileClassifier.GetTileColor(FileCategory.Video, ".mp4");
        var b = FileClassifier.GetTileColor(FileCategory.Video, ".mp4");
        AssertEqual(a, b, "tile color deterministic");
        var c = FileClassifier.GetTileColor(FileCategory.Video, ".mkv");
        Assert(a != c, "different extensions should produce some variation");

        // 颜色变化必须限制在基色 ±8% 以内，不能因无符号下溢而变白。
        foreach (var ext in new[] { ".mkv", ".exe", ".msi", ".flac", ".pdf", ".zip", ".cs", ".sys", ".png", ".mp4", ".7z", ".json", ".psd", ".mov" })
        {
            var category = FileClassifier.Classify("sample" + ext, false);
            var baseColor = FileCategories.Get(category).Color;
            var tile = FileClassifier.GetTileColor(category, ext);
            var diff = Math.Max(Math.Abs(tile.R - baseColor.R), Math.Max(Math.Abs(tile.G - baseColor.G), Math.Abs(tile.B - baseColor.B)));
            Assert(diff <= 22, $"tile color for {ext} drifted too far from base color (diff {diff})");
        }
    }

    private static List<WeightedItem> MakeItems(int count, int seed)
    {
        var random = new Random(seed);
        var nodes = new List<WeightedItem>();
        for (var i = 0; i < count; i++)
        {
            var weight = random.NextDouble() * 1000 + 1;
            var node = new FileNode { Name = $"f{i}", IsDirectory = false, Length = (long)weight, TotalLength = (long)weight };
            nodes.Add(new WeightedItem(node, weight));
        }
        nodes.Sort((x, y) => y.Weight.CompareTo(x.Weight));
        return nodes;
    }

    private static void TestSquarify()
    {
        var bounds = new Rect(0, 0, 1000, 600);
        var area = bounds.Width * bounds.Height;

        foreach (var count in new[] { 1, 2, 5, 40, 300 })
        {
            var items = MakeItems(count, 100 + count);
            var output = new List<WeightedRect>();
            Squarify.Layout(items, bounds, output);

            AssertEqual(count, output.Count, $"count for {count}");
            var totalWeight = items.Sum(i => i.Weight);

            foreach (var entry in output)
            {
                Assert(entry.Rect.Width > -1e-6 && entry.Rect.Height > -1e-6, "non-negative rect");
                Assert(entry.Rect.Left >= bounds.Left - 1e-6 && entry.Rect.Right <= bounds.Right + 1e-6, "within X bounds");
                Assert(entry.Rect.Top >= bounds.Top - 1e-6 && entry.Rect.Bottom <= bounds.Bottom + 1e-6, "within Y bounds");
            }

            var sumArea = output.Sum(o => o.Rect.Width * o.Rect.Height);
            Assert(Math.Abs(sumArea - area) / area < 1e-6, $"area sum for {count}: {sumArea} vs {area}");

            for (var i = 0; i < count; i++)
            {
                var expected = items[i].Weight / totalWeight * area;
                var actual = output[i].Rect.Width * output[i].Rect.Height;
                Assert(Math.Abs(actual - expected) <= Math.Max(1e-3, expected * 1e-6), $"area proportional for item {i} (n={count})");
            }

            // 两两检查不重叠（用缩小后的矩形避免浮点边界误差）。
            for (var i = 0; i < output.Count; i++)
            {
                var a = Shrink(output[i].Rect, 1e-4);
                for (var j = i + 1; j < output.Count; j++)
                {
                    var b = Shrink(output[j].Rect, 1e-4);
                    var overlap = Rect.Intersect(a, b);
                    Assert(overlap.IsEmpty || overlap.Width <= 0 || overlap.Height <= 0, $"overlap between {i} and {j} (n={count})");
                }
            }
        }
    }

    private static Rect Shrink(Rect r, double d) =>
        new(r.X + d, r.Y + d, Math.Max(0, r.Width - 2 * d), Math.Max(0, r.Height - 2 * d));

    private static void TestSquarifyAspect()
    {
        var items = MakeItems(60, 7);
        var output = new List<WeightedRect>();
        Squarify.Layout(items, new Rect(0, 0, 900, 500), output);
        var worst = output.Max(o => Math.Max(o.Rect.Width / o.Rect.Height, o.Rect.Height / Math.Max(o.Rect.Width, 1e-9)));
        Assert(worst < 8.0, $"worst aspect ratio too high: {worst:0.00}");
        Console.WriteLine($"      worst aspect ratio for 60 items: {worst:0.00}");
    }

    private static string CreateSampleTree()
    {
        var root = Path.Combine(Path.GetTempPath(), "SpaceMapTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(root, "docs", "nested"));
        Directory.CreateDirectory(Path.Combine(root, "media"));
        Directory.CreateDirectory(Path.Combine(root, "empty"));

        File.WriteAllBytes(Path.Combine(root, "readme.txt"), new byte[100]);
        File.WriteAllBytes(Path.Combine(root, "docs", "a.pdf"), new byte[5000]);
        File.WriteAllBytes(Path.Combine(root, "docs", "nested", "b.pdf"), new byte[2500]);
        File.WriteAllBytes(Path.Combine(root, "media", "clip.mp4"), new byte[20000]);
        File.WriteAllBytes(Path.Combine(root, "media", "zero.bin"), Array.Empty<byte>());
        return root;
    }

    private static void TestScanner()
    {
        var root = CreateSampleTree();
        try
        {
            var result = DiskScanner.Scan(root, null, CancellationToken.None);
            var node = result.Root;

            Assert(!result.IsPartial, "complete scan");
            Assert(node.IsDirectory, "root is dir");
            AssertEqual(5, node.FileCount, "file count");
            AssertEqual(4, node.DirCount, "dir count");
            AssertEqual(27600L, node.TotalLength, "total logical");
            AssertEqual(4, node.Children!.Count, "root children count");

            var cluster = DiskScanner.GetClusterSize(root);
            Assert(cluster >= 512, "cluster size sane");
            var expectedAllocated = new[] { 100, 5000, 2500, 20000, 0 }.Sum(n => DiskScanner.Allocate(n, cluster));
            AssertEqual(expectedAllocated, node.TotalAllocated, "total allocated");

            var readme = node.Children.First(c => c.Name == "readme.txt");
            AssertEqual(root + "\\readme.txt", readme.FullPath, "file path");
            AssertEqual(FileCategory.Document, readme.Category, "file category");

            var docs = node.Children.First(c => c.Name == "docs");
            AssertEqual(2, docs.FileCount, "docs files");
            AssertEqual(1, docs.DirCount, "docs subdirs");
            AssertEqual(7500L, docs.TotalLength, "docs total");
            AssertEqual(Path.Combine(root, "docs", "nested", "b.pdf"),
                docs.Children!.First(c => c.Name == "nested").Children![0].FullPath, "nested path");

            var empty = node.Children.First(c => c.Name == "empty");
            AssertEqual(0, empty.FileCount, "empty dir files");
            AssertEqual(0L, empty.TotalLength, "empty dir size");
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    private static void TestDetach()
    {
        var root = CreateSampleTree();
        try
        {
            var node = DiskScanner.Scan(root, null, CancellationToken.None).Root;
            var cluster = DiskScanner.GetClusterSize(root);
            var media = node.Children!.First(c => c.Name == "media");
            var clip = media.Children!.First(c => c.Name == "clip.mp4");
            var docs = node.Children!.First(c => c.Name == "docs");

            var beforeLength = node.TotalLength;
            var beforeAllocated = node.TotalAllocated;
            var clipAllocated = clip.Allocated;

            FileNode.Detach(clip);
            AssertEqual(beforeLength - 20000, node.TotalLength, "logical after file detach");
            AssertEqual(beforeAllocated - clipAllocated, node.TotalAllocated, "allocated after file detach");
            AssertEqual(4, node.FileCount, "files after file detach");
            AssertEqual(0L, media.TotalLength, "media total after file detach");
            Assert(media.Children!.All(c => c.Name != "clip.mp4"), "clip removed from media");
            Assert(clip.Parent is null, "clip detached");

            FileNode.Detach(docs);
            AssertEqual(2, node.FileCount, "files after dir detach");
            AssertEqual(2, node.DirCount, "dirs after dir detach");
            AssertEqual(100L, node.TotalLength, "logical after dir detach");
            AssertEqual(DiskScanner.Allocate(100, cluster), node.TotalAllocated, "allocated after dir detach");
            Assert(node.Children!.All(c => c.Name != "docs"), "docs removed");

            // 已摘除的节点自身数据保持完整。
            AssertEqual(7500L, docs.TotalLength, "detached subtree intact");
            AssertEqual(2, docs.FileCount, "detached subtree file count");
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    private static void TestTreeStats()
    {
        var root = CreateSampleTree();
        try
        {
            var node = DiskScanner.Scan(root, null, CancellationToken.None).Root;
            var stats = TreeStats.Compute(node, SizeBasis.Logical, 2);

            AssertEqual(node.TotalLength, stats.Total, "total");
            AssertEqual(node.TotalLength, stats.ByCategory.Values.Sum(), "category sum");
            AssertEqual(20000L, stats.ByCategory[FileCategory.Video], "video bytes");
            AssertEqual(7600L, stats.ByCategory[FileCategory.Document], "document bytes");
            AssertEqual(2, stats.TopFiles.Count, "top N");
            AssertEqual("clip.mp4", stats.TopFiles[0].Name, "largest first");
            AssertEqual("a.pdf", stats.TopFiles[1].Name, "second largest");

            var allocated = TreeStats.Compute(node, SizeBasis.Allocated, 10);
            AssertEqual(node.TotalAllocated, allocated.Total, "allocated total");
            AssertEqual(node.TotalAllocated, allocated.ByCategory.Values.Sum(), "allocated category sum");
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    private static FileNode BuildStressTree()
    {
        var random = new Random(3);
        var root = new FileNode { Name = "root", IsDirectory = true, Children = new List<FileNode>() };

        for (var d = 0; d < 80; d++)
        {
            var dir = new FileNode { Name = "dir" + d, IsDirectory = true, Parent = root, Children = new List<FileNode>() };
            var fileCount = random.Next(1, 45);
            for (var f = 0; f < fileCount; f++)
            {
                var length = random.Next(1, 2_000_000);
                var file = new FileNode
                {
                    Name = $"file{f}.dat",
                    Parent = dir,
                    IsDirectory = false,
                    Length = length,
                    TotalLength = length,
                    Allocated = DiskScanner.Allocate(length, 4096),
                    FileCount = 1,
                };
                file.TotalAllocated = file.Allocated;
                dir.Children.Add(file);
                dir.TotalLength += length;
                dir.TotalAllocated += file.Allocated;
                dir.FileCount++;
            }

            // 一些嵌套子文件夹，其中一部分体积很小，专门用来覆盖“极小文件夹”分支。
            if (d % 3 == 0)
            {
                var nested = new FileNode
                {
                    Name = "nested_" + d,
                    IsDirectory = true,
                    Parent = dir,
                    Children = new List<FileNode>(),
                };
                var nestedLength = d % 2 == 0 ? 10 : 50_000;
                var nestedFile = new FileNode
                {
                    Name = "tiny.txt",
                    Parent = nested,
                    IsDirectory = false,
                    Length = nestedLength,
                    TotalLength = nestedLength,
                    Allocated = DiskScanner.Allocate(nestedLength, 4096),
                    FileCount = 1,
                };
                nestedFile.TotalAllocated = nestedFile.Allocated;
                nested.Children.Add(nestedFile);
                nested.TotalLength = nestedLength;
                nested.TotalAllocated = nestedFile.Allocated;
                nested.FileCount = 1;
                dir.Children.Add(nested);
                dir.TotalLength += nestedLength;
                dir.TotalAllocated += nested.TotalAllocated;
                dir.FileCount += 1;
                dir.DirCount += 1;
            }

            root.Children.Add(dir);
            root.TotalLength += dir.TotalLength;
            root.TotalAllocated += dir.TotalAllocated;
            root.FileCount += dir.FileCount;
            root.DirCount += 1 + dir.DirCount;
        }

        return root;
    }

    private static void TestTreemapView()
    {
        var view = new TreemapView();
        view.Measure(new Size(800, 600));
        view.Arrange(new Rect(0, 0, 800, 600));
        view.SetRoot(BuildStressTree(), null, SizeBasis.Allocated);
        Assert(view.HasContent, "treemap should have content");

        // 真正渲染一次，确保所有图块（包括极小文件夹）的绘制路径都不会抛异常。
        var bitmap = new RenderTargetBitmap(800, 600, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(view);

        // 换一个尺寸并切换到逻辑大小口径。
        view.Measure(new Size(320, 200));
        view.Arrange(new Rect(0, 0, 320, 200));
        view.SetRoot(view.Root, null, SizeBasis.Logical);
        Assert(view.HasContent, "treemap should still have content after resize");
    }
}
