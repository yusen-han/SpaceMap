using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using SpaceMap.Models;
using SpaceMap.Services;

namespace SpaceMap.Controls;

public sealed class TreemapNodeEventArgs : EventArgs
{
    public TreemapNodeEventArgs(FileNode? node, Point position)
    {
        Node = node;
        Position = position;
    }

    public FileNode? Node { get; }
    public Point Position { get; }
}

public sealed class TreemapHoverEventArgs : EventArgs
{
    public TreemapHoverEventArgs(FileNode? node, Point position)
    {
        Node = node;
        Position = position;
    }

    public FileNode? Node { get; }
    public Point Position { get; }
}

/// <summary>
/// 矩形树图控件：嵌套绘制文件夹，叶子图块面积与文件大小成正比。
/// 交互：单击选中、双击激活、右键请求菜单、悬停高亮并上报位置。
/// </summary>
public sealed class TreemapView : FrameworkElement
{
    private const double LeafInset = 0.7;
    private const double DirInset = 0.5;
    private const double MinLeafArea = 3.0;
    private const int MaxDepth = 14;
    private const double HeaderHeight = 24;
    private const double HeaderMinWidth = 64;
    private const double HeaderMinHeight = 46;

    private sealed class Tile
    {
        public FileNode Node = null!;
        public Rect Rect;
        public Rect HitRect;
        public int Depth;
        public bool HasHeader;
        public bool HasChildren;
    }

    private readonly List<Tile> _leaves = new();
    private readonly List<Tile> _dirs = new();
    private readonly Dictionary<FileNode, Tile> _leafByNode = new();
    private readonly Dictionary<FileNode, Tile> _dirByNode = new();
    private readonly DispatcherTimer _resizeTimer;

    private FileNode? _root;
    private FileNode? _selectedNode;
    private SizeBasis _basis = SizeBasis.Allocated;
    private long _rootTotal;
    private DrawingGroup? _content;
    private Tile? _hoverTile;
    private Tile? _selectedTile;

    public TreemapView()
    {
        Focusable = true;
        FocusVisualStyle = null;
        ClipToBounds = true;
        SnapsToDevicePixels = false;
        _resizeTimer = new DispatcherTimer(DispatcherPriority.Render)
        {
            Interval = TimeSpan.FromMilliseconds(35),
        };
        _resizeTimer.Tick += (_, _) =>
        {
            _resizeTimer.Stop();
            if (_root is not null) RebuildLayout();
        };
        Loaded += (_, _) =>
        {
            if (_root is not null && _content is null) RebuildLayout();
        };
        Unloaded += (_, _) => _resizeTimer.Stop();
    }

    public event EventHandler<TreemapNodeEventArgs>? NodeSelected;
    public event EventHandler<TreemapNodeEventArgs>? NodeActivated;
    public event EventHandler<TreemapNodeEventArgs>? ContextRequested;
    public event EventHandler<TreemapHoverEventArgs>? HoverChanged;

    public FileNode? Root => _root;
    public FileNode? SelectedNode => _selectedNode;
    public bool HasContent => _leaves.Count > 0 || _dirs.Count > 0;

    public SizeBasis Basis
    {
        get => _basis;
        set
        {
            if (_basis == value) return;
            _basis = value;
            if (_root is not null) RebuildLayout();
        }
    }

    public void SetRoot(FileNode? root, FileNode? selected = null)
    {
        _root = root;
        _selectedNode = selected;
        _hoverTile = null;
        _selectedTile = null;
        _resizeTimer.Stop();
        RebuildLayout();
    }

    /// <summary>同时切换根节点与面积口径，只触发一次重新布局。</summary>
    public void SetRoot(FileNode? root, FileNode? selected, SizeBasis basis)
    {
        _basis = basis;
        SetRoot(root, selected);
    }

    public void SelectNode(FileNode? node, bool raiseEvent = true)
    {
        _selectedNode = node;
        _selectedTile = null;
        if (node is not null)
        {
            if (!_leafByNode.TryGetValue(node, out _selectedTile))
                _dirByNode.TryGetValue(node, out _selectedTile);
        }
        InvalidateVisual();
        if (raiseEvent) NodeSelected?.Invoke(this, new TreemapNodeEventArgs(node, default));
    }

    // ---------- 布局 ----------

    private void RebuildLayout()
    {
        var hoveredNode = _hoverTile?.Node;

        _leaves.Clear();
        _dirs.Clear();
        _leafByNode.Clear();
        _dirByNode.Clear();
        _hoverTile = null;
        _selectedTile = null;

        if (_root is null || ActualWidth < 8 || ActualHeight < 8)
        {
            _content = null;
            InvalidateVisual();
            return;
        }

        _rootTotal = _root.GetSize(_basis);
        LayoutContainer(_root, new Rect(0, 0, ActualWidth, ActualHeight), 0);

        if (_selectedNode is not null)
        {
            if (!_leafByNode.TryGetValue(_selectedNode, out _selectedTile))
                _dirByNode.TryGetValue(_selectedNode, out _selectedTile);
        }
        if (hoveredNode is not null)
        {
            if (!_leafByNode.TryGetValue(hoveredNode, out _hoverTile))
                _dirByNode.TryGetValue(hoveredNode, out _hoverTile);
        }

        _content = BuildContent();
        InvalidateVisual();
    }

    private void LayoutContainer(FileNode directory, Rect contentRect, int depth)
    {
        if (depth >= MaxDepth || directory.Children is not { Count: > 0 } children) return;

        // 注意：不能用共享缓冲区——放置子文件夹时会递归调用本方法，共享列表会被覆盖。
        var weighted = new List<WeightedItem>(children.Count);
        for (var i = 0; i < children.Count; i++)
        {
            var child = children[i];
            var weight = child.GetSize(_basis);
            if (weight > 0) weighted.Add(new WeightedItem(child, weight));
        }
        if (weighted.Count == 0) return;

        weighted.Sort(static (a, b) => b.Weight.CompareTo(a.Weight));
        var layout = new List<WeightedRect>(weighted.Count);
        Squarify.Layout(weighted, contentRect, layout);

        for (var i = 0; i < layout.Count; i++)
        {
            var entry = layout[i];
            PlaceNode(entry.Node, entry.Rect, depth + 1);
        }
    }

    private void PlaceNode(FileNode node, Rect rect, int depth)
    {
        if (rect.Width <= 0.4 || rect.Height <= 0.4) return;

        if (!node.IsDirectory)
        {
            if (rect.Width * rect.Height < MinLeafArea) return;
            var leaf = new Tile
            {
                Node = node,
                Rect = rect,
                HitRect = Deflate(rect, LeafInset),
                Depth = depth,
            };
            _leaves.Add(leaf);
            _leafByNode[node] = leaf;
            return;
        }

        if (rect.Width < 1.2 || rect.Height < 1.2) return;

        var tile = new Tile { Node = node, Rect = rect, HitRect = rect, Depth = depth };
        _dirs.Add(tile);
        _dirByNode[node] = tile;

        if (depth >= MaxDepth) return;

        Rect inner;
        if (rect.Width >= HeaderMinWidth && rect.Height >= HeaderMinHeight)
        {
            tile.HasHeader = true;
            inner = new Rect(rect.X + 5, rect.Y + HeaderHeight, rect.Width - 10, rect.Height - HeaderHeight - 5);
        }
        else
        {
            // 没有标题栏的文件夹：内边距 3px。太小的直接作为纯色文件夹图块，不再递归。
            var innerWidth = rect.Width - 6;
            var innerHeight = rect.Height - 6;
            if (innerWidth < 5 || innerHeight < 5) return;
            inner = new Rect(rect.X + 3, rect.Y + 3, innerWidth, innerHeight);
        }

        var before = _leaves.Count + _dirs.Count;
        LayoutContainer(node, inner, depth + 1);
        tile.HasChildren = _leaves.Count + _dirs.Count > before;
    }

    // ---------- 绘制 ----------

    private DrawingGroup BuildContent()
    {
        var group = new DrawingGroup();
        var brushes = new Dictionary<Color, Brush>();

        using (var dc = group.Open())
        {
            dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, ActualWidth, ActualHeight));

            // 先画所有文件夹（外层在前），再画所有叶子图块，保证子图块覆盖在容器之上。
            for (var i = 0; i < _dirs.Count; i++) DrawDirectory(dc, _dirs[i], brushes);
            for (var i = 0; i < _leaves.Count; i++) DrawLeaf(dc, _leaves[i], brushes);
        }

        group.Freeze();
        return group;
    }

    private void DrawDirectory(DrawingContext dc, Tile tile, Dictionary<Color, Brush> brushes)
    {
        var outer = Deflate(tile.Rect, DirInset);
        if (outer.Width <= 0.3 || outer.Height <= 0.3) return;

        if (tile.HasChildren)
        {
            var radius = Math.Min(5.0, Math.Min(outer.Width, outer.Height) / 2);
            dc.DrawRoundedRectangle(DirFill, DirBorderPen, outer, radius, radius);
            if (tile.HasHeader) DrawDirectoryHeader(dc, tile, outer);
        }
        else
        {
            var r = Deflate(tile.Rect, 0.6);
            if (r.Width <= 0.3 || r.Height <= 0.3) return;
            var radius = Math.Min(3.0, Math.Min(r.Width, r.Height) / 2);
            dc.DrawRoundedRectangle(FolderFill, FolderBorderPen, r, radius, radius);

            if (r.Width >= 56 && r.Height >= 24)
            {
                var label = CreateText(tile.Node.Name, UiSemiBold, 11.5, White88, r.Width - 12, trim: true);
                dc.DrawText(label, new Point(r.X + 6, r.Y + 4));
            }
        }
    }

    private void DrawDirectoryHeader(DrawingContext dc, Tile tile, Rect outer)
    {
        // 标题栏与内容区之间的细分隔线
        var lineY = Math.Round(outer.Y + HeaderHeight - 1.5) + 0.5;
        dc.DrawLine(HeaderLinePen, new Point(outer.X + 8, lineY), new Point(outer.Right - 8, lineY));

        var glyph = CreateText("\uE8B7", IconTypeface, 11, DirGlyph);
        dc.DrawText(glyph, new Point(outer.X + 9, outer.Y + 5.5));

        var nameX = outer.X + 26;
        var rightEdge = outer.Right - 9;
        var available = rightEdge - nameX;

        var size = tile.Node.GetSize(_basis);
        var sizeText = CreateText(SizeFormatter.Format(size), UiRegular, 11, DirMeta);
        var sizeWidth = sizeText.WidthIncludingTrailingWhitespace;

        double nameMaxWidth;
        if (available - sizeWidth - 14 >= 36)
        {
            nameMaxWidth = available - sizeWidth - 14;
            dc.DrawText(sizeText, new Point(rightEdge - sizeWidth, outer.Y + 5.5));
        }
        else
        {
            nameMaxWidth = available;
        }

        if (nameMaxWidth >= 22)
        {
            var nameText = CreateText(tile.Node.Name, UiSemiBold, 12, DirName, nameMaxWidth, trim: true);
            dc.DrawText(nameText, new Point(nameX, outer.Y + 4.5));
        }
    }

    private void DrawLeaf(DrawingContext dc, Tile tile, Dictionary<Color, Brush> brushes)
    {
        var r = Deflate(tile.Rect, LeafInset);
        if (r.Width <= 0.5 || r.Height <= 0.5) return;

        var node = tile.Node;
        var color = FileClassifier.GetTileColor(node.Category, node.Extension);
        if (!brushes.TryGetValue(color, out var brush))
        {
            var solid = new SolidColorBrush(color);
            solid.Freeze();
            brushes[color] = brush = solid;
        }

        var radius = Math.Min(2.5, Math.Min(r.Width, r.Height) / 2);
        dc.DrawRoundedRectangle(brush, null, r, radius, radius);

        // 较大的图块加一层很淡的顶部高光，增加一点层次。
        if (r.Width >= 88 && r.Height >= 46)
            dc.DrawRoundedRectangle(LeafGlossBrush, null, r, radius, radius);

        if (r.Width >= 62 && r.Height >= 30)
        {
            var nameText = CreateText(node.Name, UiSemiBold, 12, White96, r.Width - 14, trim: true);
            dc.DrawText(nameText, new Point(r.X + 7, r.Y + 5));

            if (r.Height >= 50 && r.Width >= 80)
            {
                var size = node.GetSize(_basis);
                var meta = SizeFormatter.Format(size);
                if (r.Width >= 128 && _rootTotal > 0)
                    meta += "  ·  " + SizeFormatter.FormatPercent((double)size / _rootTotal);
                var metaText = CreateText(meta, UiRegular, 10.5, White72, r.Width - 14, trim: true);
                dc.DrawText(metaText, new Point(r.X + 7, r.Y + 23));
            }
        }
    }

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);

        if (_content is not null) dc.DrawDrawing(_content);

        if (_hoverTile is not null && !ReferenceEquals(_hoverTile, _selectedTile))
            DrawOutline(dc, _hoverTile, selected: false);

        if (_selectedTile is not null)
            DrawOutline(dc, _selectedTile, selected: true);
    }

    private static void DrawOutline(DrawingContext dc, Tile tile, bool selected)
    {
        Rect rect;
        double radius;
        Pen pen;

        if (tile.Node.IsDirectory)
        {
            rect = Deflate(tile.Rect, DirInset);
            radius = Math.Min(tile.HasChildren ? 5.0 : 3.0, Math.Min(rect.Width, rect.Height) / 2);
            pen = selected ? DirSelectedPen : DirHoverPen;
        }
        else
        {
            rect = Deflate(tile.Rect, LeafInset);
            radius = Math.Min(2.5, Math.Min(rect.Width, rect.Height) / 2);
            pen = selected ? LeafSelectedPen : LeafHoverPen;
        }

        if (rect.Width <= 0.5 || rect.Height <= 0.5) return;

        dc.DrawRoundedRectangle(null, selected ? OutlineBackPen : OutlineBackSoftPen, rect, radius, radius);
        dc.DrawRoundedRectangle(null, pen, rect, radius, radius);
    }

    // ---------- 命中测试与交互 ----------

    private Tile? HitTest(Point point)
    {
        // 叶子优先；同类按逆序检查，保证最内层 / 后绘制的图块先命中。
        for (var i = _leaves.Count - 1; i >= 0; i--)
        {
            var tile = _leaves[i];
            if (tile.HitRect.Contains(point)) return tile;
        }
        for (var i = _dirs.Count - 1; i >= 0; i--)
        {
            var tile = _dirs[i];
            if (tile.Rect.Contains(point)) return tile;
        }
        return null;
    }

    protected override HitTestResult HitTestCore(PointHitTestParameters hitTestParameters) =>
        new PointHitTestResult(this, hitTestParameters.HitPoint);

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var position = e.GetPosition(this);
        var hit = HitTest(position);

        if (!ReferenceEquals(hit, _hoverTile))
        {
            _hoverTile = hit;
            Cursor = hit is not null ? Cursors.Hand : Cursors.Arrow;
            InvalidateVisual();
        }

        HoverChanged?.Invoke(this, new TreemapHoverEventArgs(hit?.Node, position));
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        if (_hoverTile is not null)
        {
            _hoverTile = null;
            Cursor = Cursors.Arrow;
            InvalidateVisual();
        }
        HoverChanged?.Invoke(this, new TreemapHoverEventArgs(null, default));
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        var position = e.GetPosition(this);
        var hit = HitTest(position);
        if (hit is null) return;

        Focus();
        SelectNode(hit.Node);
        if (e.ClickCount == 2)
            NodeActivated?.Invoke(this, new TreemapNodeEventArgs(hit.Node, position));
        e.Handled = true;
    }

    protected override void OnMouseRightButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseRightButtonDown(e);
        var position = e.GetPosition(this);
        var hit = HitTest(position);
        if (hit is null) return;

        Focus();
        SelectNode(hit.Node);
        ContextRequested?.Invoke(this, new TreemapNodeEventArgs(hit.Node, position));
        e.Handled = true;
    }

    protected override void OnRenderSizeChanged(SizeChangedInfo sizeInfo)
    {
        base.OnRenderSizeChanged(sizeInfo);
        if (_root is null) return;

        if (_content is null)
        {
            RebuildLayout();
            return;
        }

        _resizeTimer.Stop();
        _resizeTimer.Start();
    }

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        if (_root is not null) RebuildLayout();
    }

    // ---------- 辅助 ----------

    private static Rect Deflate(Rect r, double amount)
    {
        var w = r.Width - amount * 2;
        var h = r.Height - amount * 2;
        return new Rect(r.X + amount, r.Y + amount, w > 0 ? w : 0, h > 0 ? h : 0);
    }

    private FormattedText CreateText(
        string text,
        Typeface typeface,
        double fontSize,
        Brush brush,
        double maxWidth = double.PositiveInfinity,
        bool trim = false)
    {
        var pixelsPerDip = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        if (pixelsPerDip <= 0) pixelsPerDip = 1.0;

        var formatted = new FormattedText(
            text,
            CultureInfo.CurrentUICulture,
            FlowDirection.LeftToRight,
            typeface,
            fontSize,
            brush,
            pixelsPerDip);

        if (trim && !double.IsInfinity(maxWidth) && maxWidth > 0)
        {
            formatted.MaxTextWidth = maxWidth;
            formatted.MaxLineCount = 1;
            formatted.Trimming = TextTrimming.CharacterEllipsis;
        }
        return formatted;
    }

    // ---------- 静态画刷 / 画笔 ----------

    private static readonly FontFamily UiFontFamily = new("Microsoft YaHei UI, Segoe UI");
    private static readonly Typeface UiRegular = new(UiFontFamily, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
    private static readonly Typeface UiSemiBold = new(UiFontFamily, FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
    private static readonly Typeface IconTypeface = new(new FontFamily("Segoe MDL2 Assets"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);

    private static SolidColorBrush FrozenBrush(byte a, byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromArgb(a, r, g, b));
        brush.Freeze();
        return brush;
    }

    private static readonly Brush White96 = FrozenBrush(0xF2, 0xFF, 0xFF, 0xFF);
    private static readonly Brush White88 = FrozenBrush(0xE0, 0xFF, 0xFF, 0xFF);
    private static readonly Brush White72 = FrozenBrush(0xB8, 0xFF, 0xFF, 0xFF);
    private static readonly Brush DirName = FrozenBrush(0xFF, 0xC9, 0xD5, 0xE8);
    private static readonly Brush DirMeta = FrozenBrush(0xFF, 0x82, 0x97, 0xB6);
    private static readonly Brush DirGlyph = FrozenBrush(0xFF, 0x7E, 0x93, 0xB4);

    private static readonly Brush DirFill = FrozenBrush(0xFF, 0x12, 0x1A, 0x29);
    private static readonly Brush FolderFill = FrozenBrush(0xFF, 0x3A, 0x4B, 0x69);

    private static readonly Brush LeafGlossBrush = CreateLeafGloss();

    private static Brush CreateLeafGloss()
    {
        var gradient = new LinearGradientBrush
        {
            StartPoint = new Point(0, 0),
            EndPoint = new Point(0, 1),
        };
        gradient.GradientStops.Add(new GradientStop(Color.FromArgb(0x22, 0xFF, 0xFF, 0xFF), 0));
        gradient.GradientStops.Add(new GradientStop(Color.FromArgb(0x00, 0xFF, 0xFF, 0xFF), 0.55));
        gradient.Freeze();
        return gradient;
    }

    private static Pen FrozenPen(byte a, byte r, byte g, byte b, double thickness)
    {
        var brush = FrozenBrush(a, r, g, b);
        var pen = new Pen(brush, thickness) { LineJoin = PenLineJoin.Round };
        pen.Freeze();
        return pen;
    }

    private static readonly Pen DirBorderPen = FrozenPen(0xFF, 0x28, 0x37, 0x50, 1);
    private static readonly Pen FolderBorderPen = FrozenPen(0xFF, 0x53, 0x68, 0x8D, 1);
    private static readonly Pen HeaderLinePen = FrozenPen(0x99, 0x26, 0x36, 0x4F, 1);

    private static readonly Pen OutlineBackPen = FrozenPen(0xB0, 0x04, 0x08, 0x10, 4.6);
    private static readonly Pen OutlineBackSoftPen = FrozenPen(0x80, 0x04, 0x08, 0x10, 3.8);
    private static readonly Pen LeafSelectedPen = FrozenPen(0xFF, 0xFF, 0xFF, 0xFF, 2.2);
    private static readonly Pen LeafHoverPen = FrozenPen(0xF0, 0xFF, 0xFF, 0xFF, 1.6);
    private static readonly Pen DirSelectedPen = FrozenPen(0xFF, 0x7F, 0xB2, 0xFF, 2.2);
    private static readonly Pen DirHoverPen = FrozenPen(0xFF, 0x7F, 0xB2, 0xFF, 1.6);
}
