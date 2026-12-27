namespace SpaceMap.Models;

public enum SizeBasis
{
    /// <summary>按文件系统簇大小向上取整后的占用空间。</summary>
    Allocated,

    /// <summary>文件的实际字节数（Length）。</summary>
    Logical,
}

/// <summary>
/// 扫描结果树中的一个文件或文件夹节点。文件夹的 Total* / FileCount / DirCount 为整棵子树的汇总。
/// </summary>
public sealed class FileNode
{
    private string? _rootPath;

    public string Name { get; set; } = string.Empty;

    public FileNode? Parent { get; set; }

    public bool IsDirectory { get; set; }

    /// <summary>文件自身逻辑大小（文件夹为 0，汇总值见 TotalLength）。</summary>
    public long Length { get; set; }

    /// <summary>文件自身按簇对齐后的占用空间（文件夹为 0，汇总值见 TotalAllocated）。</summary>
    public long Allocated { get; set; }

    public long TotalLength { get; set; }

    public long TotalAllocated { get; set; }

    public int FileCount { get; set; }

    /// <summary>子树中的子文件夹数量（不含节点自身）。</summary>
    public int DirCount { get; set; }

    public DateTime LastWriteTime { get; set; }

    public string Extension { get; set; } = string.Empty;

    public FileCategory Category { get; set; }

    public List<FileNode>? Children { get; set; }

    public bool IsRoot => Parent is null;

    public string FullPath
    {
        get
        {
            if (Parent is null) return _rootPath ?? Name;
            var parentPath = Parent.FullPath;
            return parentPath.EndsWith('\\') ? parentPath + Name : parentPath + "\\" + Name;
        }
    }

    public void SetRootPath(string path) => _rootPath = path;

    public long GetSize(SizeBasis basis)
    {
        if (IsDirectory)
            return basis == SizeBasis.Allocated ? TotalAllocated : TotalLength;
        return basis == SizeBasis.Allocated ? Allocated : Length;
    }

    public bool IsAncestorOf(FileNode? node)
    {
        for (var current = node; current != null; current = current.Parent)
        {
            if (ReferenceEquals(current, this)) return true;
        }
        return false;
    }

    /// <summary>
    /// 把节点从树中摘除，并同步扣减所有祖先的汇总数据。根节点不能被摘除。
    /// </summary>
    public static void Detach(FileNode node)
    {
        var parent = node.Parent;
        if (parent is null) return;

        parent.Children?.Remove(node);

        var isDir = node.IsDirectory;
        for (var ancestor = parent; ancestor != null; ancestor = ancestor.Parent)
        {
            ancestor.TotalLength -= node.TotalLength;
            ancestor.TotalAllocated -= node.TotalAllocated;
            ancestor.FileCount -= node.FileCount;
            if (isDir) ancestor.DirCount -= node.DirCount + 1;
        }

        node.Parent = null;
    }
}
