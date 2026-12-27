using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using SpaceMap.Models;

namespace SpaceMap.Services;

public sealed record ScanProgress(int Files, int Dirs, long Bytes, string CurrentPath, int Errors);

public sealed class ScanResult
{
    public required FileNode Root { get; init; }
    public bool IsPartial { get; init; }
    public int Errors { get; init; }
    public TimeSpan Elapsed { get; init; }
}

/// <summary>
/// 后台扫描目录树。跳过重解析点（符号链接 / 联接点）以避免循环与重复统计；
/// 无法访问的目录会被跳过并计入错误数，不会中断扫描。
/// </summary>
public static class DiskScanner
{
    private static readonly EnumerationOptions Options = new()
    {
        RecurseSubdirectories = false,
        IgnoreInaccessible = true,
        AttributesToSkip = 0,
        ReturnSpecialDirectories = false,
        MatchType = MatchType.Simple,
    };

    private const int ReportIntervalMs = 90;

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetDiskFreeSpaceW(
        string lpRootPathName,
        out uint lpSectorsPerCluster,
        out uint lpBytesPerSector,
        out uint lpNumberOfFreeClusters,
        out uint lpTotalNumberOfClusters);

    /// <summary>获取路径所在卷的簇大小（字节），失败时回退到 4096。</summary>
    public static long GetClusterSize(string path)
    {
        try
        {
            var root = Path.GetPathRoot(Path.GetFullPath(path));
            if (!string.IsNullOrEmpty(root) &&
                GetDiskFreeSpaceW(root, out var sectorsPerCluster, out var bytesPerSector, out _, out _))
            {
                var cluster = (long)sectorsPerCluster * bytesPerSector;
                if (cluster >= 512 && cluster <= 2 * 1024 * 1024) return cluster;
            }
        }
        catch
        {
            // 忽略，使用默认值。
        }
        return 4096;
    }

    public static long Allocate(long length, long clusterSize)
    {
        if (length <= 0) return 0;
        if (clusterSize <= 1) return length;
        // 避免 length + clusterSize - 1 在极大文件上溢出。
        return ((length - 1) / clusterSize + 1) * clusterSize;
    }

    public static ScanResult Scan(string path, IProgress<ScanProgress>? progress, CancellationToken token)
    {
        var fullPath = Path.GetFullPath(path);
        if (fullPath.Length > 3) fullPath = fullPath.TrimEnd('\\');
        var rootInfo = new DirectoryInfo(fullPath);

        var clusterSize = GetClusterSize(fullPath);
        var rootName = rootInfo.Parent is null ? rootInfo.FullName : rootInfo.Name;

        var root = new FileNode
        {
            Name = rootName,
            IsDirectory = true,
            Category = FileCategory.Other,
        };
        root.SetRootPath(fullPath);
        try
        {
            root.LastWriteTime = rootInfo.LastWriteTime;
        }
        catch
        {
            // 忽略时间读取失败。
        }

        var context = new ScanContext(clusterSize, token, progress);
        var partial = false;

        try
        {
            context.Stopwatch.Start();
            FillDirectory(root, rootInfo, context);
        }
        catch (OperationCanceledException)
        {
            partial = true;
        }
        finally
        {
            context.Stopwatch.Stop();
            context.Report(fullPath, force: true);
        }

        return new ScanResult
        {
            Root = root,
            IsPartial = partial,
            Errors = context.Errors,
            Elapsed = context.Stopwatch.Elapsed,
        };
    }

    private static void FillDirectory(FileNode node, DirectoryInfo dir, ScanContext ctx)
    {
        ctx.Token.ThrowIfCancellationRequested();

        IEnumerable<FileSystemInfo> entries;
        try
        {
            entries = dir.EnumerateFileSystemInfos("*", Options);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            ctx.Errors++;
            return;
        }

        using var enumerator = entries.GetEnumerator();
        while (true)
        {
            ctx.Token.ThrowIfCancellationRequested();

            FileSystemInfo info;
            try
            {
                if (!enumerator.MoveNext()) break;
                info = enumerator.Current;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                ctx.Errors++;
                break;
            }

            FileAttributes attributes;
            try
            {
                attributes = info.Attributes;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                ctx.Errors++;
                continue;
            }

            // 符号链接、目录联接等重解析点：跳过，避免循环与重复计数。
            if ((attributes & FileAttributes.ReparsePoint) != 0) continue;

            if ((attributes & FileAttributes.Directory) != 0)
            {
                var sub = new FileNode
                {
                    Name = info.Name,
                    Parent = node,
                    IsDirectory = true,
                    Category = FileCategory.Other,
                };
                try
                {
                    sub.LastWriteTime = info.LastWriteTime;
                }
                catch
                {
                    // 忽略。
                }

                node.Children ??= new List<FileNode>();
                node.Children.Add(sub);
                ctx.Dirs++;

                try
                {
                    FillDirectory(sub, (DirectoryInfo)info, ctx);
                }
                finally
                {
                    // 放在 finally 中，取消时已扫描到的部分也能保持汇总一致。
                    node.TotalLength += sub.TotalLength;
                    node.TotalAllocated += sub.TotalAllocated;
                    node.FileCount += sub.FileCount;
                    node.DirCount += 1 + sub.DirCount;
                }
            }
            else
            {
                long length = 0;
                try
                {
                    length = ((FileInfo)info).Length;
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    ctx.Errors++;
                }

                var extension = FileClassifier.NormalizeExtension(info.Name);
                var file = new FileNode
                {
                    Name = info.Name,
                    Parent = node,
                    IsDirectory = false,
                    Length = length,
                    Allocated = Allocate(length, ctx.ClusterSize),
                    TotalLength = length,
                    Extension = extension,
                    Category = FileClassifier.Classify(info.Name, false),
                    FileCount = 1,
                };
                file.TotalAllocated = file.Allocated;
                try
                {
                    file.LastWriteTime = info.LastWriteTime;
                }
                catch
                {
                    // 忽略。
                }

                node.Children ??= new List<FileNode>();
                node.Children.Add(file);
                node.TotalLength += length;
                node.TotalAllocated += file.Allocated;
                node.FileCount += 1;

                ctx.Files++;
                ctx.Bytes += length;
            }

            ctx.Report(info.FullName);
        }
    }

    private sealed class ScanContext
    {
        private readonly CancellationToken _token;
        private readonly IProgress<ScanProgress>? _progress;
        private long _lastReportTicks;

        public ScanContext(long clusterSize, CancellationToken token, IProgress<ScanProgress>? progress)
        {
            ClusterSize = clusterSize;
            _token = token;
            _progress = progress;
        }

        public CancellationToken Token => _token;
        public long ClusterSize { get; }
        public Stopwatch Stopwatch { get; } = new();
        public int Files { get; set; }
        public int Dirs { get; set; }
        public long Bytes { get; set; }
        public int Errors { get; set; }

        public void Report(string currentPath, bool force = false)
        {
            if (_progress is null) return;
            var now = Stopwatch.GetTimestamp();
            if (!force)
            {
                var elapsedMs = (now - _lastReportTicks) * 1000.0 / Stopwatch.Frequency;
                if (elapsedMs < ReportIntervalMs) return;
            }
            _lastReportTicks = now;
            _progress.Report(new ScanProgress(Files, Dirs, Bytes, currentPath, Errors));
        }
    }
}
