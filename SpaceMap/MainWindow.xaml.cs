using System.Collections.ObjectModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using SpaceMap.Controls;
using SpaceMap.Dialogs;
using SpaceMap.Models;
using SpaceMap.Services;

namespace SpaceMap;

public partial class MainWindow : Window
{
    private const string AppTitle = "SpaceMap";

    private List<DriveItem> _drives = new();
    private FileNode? _scanRoot;
    private FileNode? _viewRoot;
    private FileNode? _selectedNode;
    private SizeBasis _basis = SizeBasis.Allocated;
    private bool _isScanning;
    private bool _isPartial;
    private bool _syncing;
    private bool _loaded;
    private CancellationTokenSource? _cts;
    private string _completionStatus = "就绪";

    private readonly ObservableCollection<CategorySlice> _slices = new();
    private readonly ObservableCollection<TopFileItem> _topFiles = new();

    public MainWindow()
    {
        InitializeComponent();

        TypeLegend.ItemsSource = _slices;
        TopFilesList.ItemsSource = _topFiles;
        LegendItems.ItemsSource = FileCategories.All
            .Select(c => new CategoryLegendItem { Label = c.Label, Brush = FrozenBrush(c.Color) })
            .ToList();

        Treemap.NodeSelected += Treemap_NodeSelected;
        Treemap.NodeActivated += Treemap_NodeActivated;
        Treemap.ContextRequested += Treemap_ContextRequested;
        Treemap.HoverChanged += Treemap_HoverChanged;
    }

    // ==================== 窗口生命周期 ====================

    [DllImport("dwmapi.dll", PreserveSig = true)]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    private void Window_SourceInitialized(object? sender, EventArgs e)
    {
        try
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd == IntPtr.Zero) return;

            var enabled = 1;
            if (DwmSetWindowAttribute(hwnd, 20, ref enabled, sizeof(int)) != 0)
                DwmSetWindowAttribute(hwnd, 19, ref enabled, sizeof(int)); // 旧版 Windows 10

            // Windows 11：让标题栏与顶部工具栏同色。
            var caption = 0x0022150E; // COLORREF #0E1522
            DwmSetWindowAttribute(hwnd, 35, ref caption, sizeof(int));
            var text = 0x00F9EEE8; // COLORREF #E8EEF9
            DwmSetWindowAttribute(hwnd, 36, ref text, sizeof(int));
        }
        catch
        {
            // 仅影响标题栏配色，失败可以忽略。
        }
    }

    private void Window_Loaded(object sender, RoutedEventArgs e)
    {
        LoadDrives(null);
        _loaded = true;

        // 支持命令行参数：SpaceMap.exe "D:\SomeFolder" 启动后直接扫描。
        var args = Environment.GetCommandLineArgs();
        if (args.Length > 1 && Directory.Exists(args[1]))
            _ = StartScanAsync(args[1]);
    }

    private void Window_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        _cts?.Cancel();
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control)
        {
            if (SearchBox.IsEnabled)
            {
                SearchBox.Focus();
                SearchBox.SelectAll();
                e.Handled = true;
            }
            return;
        }

        if (e.Key == Key.F5)
        {
            if (!_isScanning && _scanRoot is not null)
                _ = StartScanAsync(_scanRoot.FullPath, _viewRoot?.FullPath, _selectedNode?.FullPath);
            e.Handled = true;
            return;
        }

        if (Keyboard.FocusedElement is TextBox) return;
        if (_isScanning) return;

        switch (e.Key)
        {
            case Key.Back:
                NavigateUp();
                e.Handled = true;
                break;
            case Key.Enter:
                if (_selectedNode is { IsDirectory: true })
                {
                    ZoomTo(_selectedNode);
                    e.Handled = true;
                }
                break;
            case Key.Escape:
                if (_selectedNode is not null)
                {
                    _selectedNode = null;
                    Treemap.SelectNode(null, raiseEvent: false);
                    UpdateDetails();
                    e.Handled = true;
                }
                break;
        }
    }

    // ==================== 驱动器 ====================

    private void LoadDrives(string? preferredPath)
    {
        _drives = DriveItem.LoadDrives();
        _syncing = true;
        try
        {
            DriveCombo.ItemsSource = null;
            DriveCombo.ItemsSource = _drives;
            DriveCards.ItemsSource = _drives;

            if (_drives.Count > 0)
            {
                var preferredRoot = string.IsNullOrEmpty(preferredPath) ? null : Path.GetPathRoot(preferredPath);
                var chosen = _drives.FirstOrDefault(d => string.Equals(d.Path, preferredPath, StringComparison.OrdinalIgnoreCase))
                    ?? _drives.FirstOrDefault(d => preferredRoot is not null && string.Equals(d.Path, preferredRoot, StringComparison.OrdinalIgnoreCase))
                    ?? _drives.FirstOrDefault(d => d.IsSystem)
                    ?? _drives[0];
                DriveCombo.SelectedItem = chosen;
            }
        }
        finally
        {
            _syncing = false;
        }
    }

    private void DriveCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncing || !_loaded || _isScanning) return;
        if (DriveCombo.SelectedItem is DriveItem drive && _scanRoot is not null)
            StatusText.Text = $"已选择 {drive.Path}，点击“扫描”开始分析";
    }

    private void DriveCard_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string path } || _isScanning) return;
        _syncing = true;
        var match = _drives.FirstOrDefault(d => string.Equals(d.Path, path, StringComparison.OrdinalIgnoreCase));
        if (match is not null) DriveCombo.SelectedItem = match;
        _syncing = false;
        _ = StartScanAsync(path);
    }

    // ==================== 工具栏操作 ====================

    private void ScanButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isScanning) return;
        if (DriveCombo.SelectedItem is DriveItem drive)
        {
            _ = StartScanAsync(drive.Path);
        }
        else
        {
            MessageBox.Show(this, "没有找到可扫描的本地磁盘。请点击“选择文件夹”选择要分析的目录。", AppTitle, MessageBoxButton.OK, MessageBoxImage.Information);
        }
    }

    private void StopButton_Click(object sender, RoutedEventArgs e)
    {
        if (_cts is null || _cts.IsCancellationRequested) return;
        _cts.Cancel();
        StopButton.IsEnabled = false;
        ScanTitle.Text = "正在停止…";
    }

    private void FolderButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isScanning) return;
        var dialog = new OpenFolderDialog
        {
            Title = "选择要扫描的文件夹",
            Multiselect = false,
            InitialDirectory = _viewRoot is { IsDirectory: true } && Directory.Exists(_viewRoot.FullPath)
                ? _viewRoot.FullPath
                : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        };
        if (dialog.ShowDialog(this) == true && !string.IsNullOrWhiteSpace(dialog.FolderName))
            _ = StartScanAsync(dialog.FolderName);
    }

    private void RefreshButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isScanning || _scanRoot is null) return;
        _ = StartScanAsync(_scanRoot.FullPath, _viewRoot?.FullPath, _selectedNode?.FullPath);
    }

    private void UpButton_Click(object sender, RoutedEventArgs e) => NavigateUp();

    private void Basis_Checked(object sender, RoutedEventArgs e)
    {
        if (!_loaded || _syncing) return;
        var basis = BasisLogical.IsChecked == true ? SizeBasis.Logical : SizeBasis.Allocated;
        if (_basis == basis) return;
        _basis = basis;
        if (_scanRoot is null || _viewRoot is null) return;

        HideHoverTip();
        HoverStatus.Text = "";
        SetView(_viewRoot, _selectedNode);
    }

    private void UpdateCommandStates()
    {
        var hasTree = _scanRoot is not null && !_isScanning;
        UpButton.IsEnabled = hasTree && _viewRoot?.Parent is not null;
        RefreshButton.IsEnabled = hasTree;
        SearchBox.IsEnabled = hasTree;
        FolderButton.IsEnabled = !_isScanning;
        DriveCombo.IsEnabled = !_isScanning;
        BasisAllocated.IsEnabled = !_isScanning;
        BasisLogical.IsEnabled = !_isScanning;
        NoContentUpButton.Visibility = _viewRoot?.Parent is not null ? Visibility.Visible : Visibility.Collapsed;
    }

    // ==================== 扫描流程 ====================

    private async Task StartScanAsync(string path, string? preserveViewPath = null, string? preserveSelectPath = null)
    {
        if (_isScanning) return;

        string fullPath;
        try
        {
            fullPath = Path.GetFullPath(path);
        }
        catch
        {
            return;
        }

        if (!Directory.Exists(fullPath))
        {
            MessageBox.Show(this, $"找不到要扫描的文件夹：\n{fullPath}", AppTitle, MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        var oldScan = _scanRoot;
        var oldView = _viewRoot;
        var oldSelected = _selectedNode;
        var oldPartial = _isPartial;
        var oldStatus = _completionStatus;

        _isScanning = true;
        _cts = new CancellationTokenSource();
        var token = _cts.Token;

        BeginScanningUi(fullPath);
        var progress = new Progress<ScanProgress>(OnScanProgress);

        try
        {
            // 注意：不把 token 传给 Task.Run，这样取消时扫描器会返回已扫描的部分结果。
            var result = await Task.Run(() => DiskScanner.Scan(fullPath, progress, token));

            _scanRoot = result.Root;
            _isPartial = result.IsPartial;

            var view = _scanRoot;
            FileNode? select = null;

            if (preserveViewPath is not null)
            {
                var node = FindByPath(_scanRoot, preserveViewPath);
                if (node is not null)
                {
                    if (node.IsDirectory) view = node;
                    else
                    {
                        view = node.Parent ?? _scanRoot;
                        select = node;
                    }
                }
            }

            if (preserveSelectPath is not null)
            {
                var node = FindByPath(_scanRoot, preserveSelectPath);
                if (node is not null && node.Parent is not null)
                {
                    if (preserveViewPath is null) view = node.Parent;
                    select = node;
                }
            }

            _viewRoot = view;
            _selectedNode = select;
            _completionStatus = BuildCompletionStatus(result);

            _isScanning = false;
            EndScanningUi();
            LoadDrives(fullPath);
            UpdateAll();
        }
        catch (Exception ex)
        {
            _scanRoot = oldScan;
            _viewRoot = oldView;
            _selectedNode = oldSelected;
            _isPartial = oldPartial;
            _completionStatus = oldStatus;
            _isScanning = false;

            EndScanningUi();
            if (_scanRoot is not null)
            {
                DetailsCard.Visibility = Visibility.Visible;
                UpdateAll();
            }
            else
            {
                ShowEmptyState();
            }

            MessageBox.Show(this, "扫描过程中出现错误：\n\n" + ex.Message, AppTitle, MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            _isScanning = false;
            _cts?.Dispose();
            _cts = null;
            UpdateCommandStates();
        }
    }

    private void BeginScanningUi(string path)
    {
        _selectedNode = null;
        _scanRoot = null;
        _viewRoot = null;
        _isPartial = false;
        _completionStatus = "正在扫描…";

        DetailsCard.Visibility = Visibility.Collapsed;
        EmptyPanel.Visibility = Visibility.Collapsed;
        NoContentView.Visibility = Visibility.Collapsed;
        ScanningPanel.Visibility = Visibility.Visible;
        HoverTip.Visibility = Visibility.Collapsed;
        HoverStatus.Text = "";
        ViewStatus.Text = "";
        BreadcrumbPanel.Children.Clear();

        ClearDetailsPanel();
        ClearCompositionAndTop();
        Treemap.SetRoot(null, null, _basis);

        ScanTitle.Text = $"正在扫描 {path}";
        ScanPath.Text = TrimMiddle(path, 78);
        ScanFiles.Text = "0 个文件";
        ScanBytes.Text = "0 B";
        ScanErrors.Text = "";
        StopButton.IsEnabled = true;
        ScanButton.Visibility = Visibility.Collapsed;
        StopButton.Visibility = Visibility.Visible;
        StartScanPulse();

        StatusText.Text = "正在扫描…";
        UpdateCommandStates();
    }

    private void EndScanningUi()
    {
        StopScanPulse();
        ScanningPanel.Visibility = Visibility.Collapsed;
        StopButton.Visibility = Visibility.Collapsed;
        ScanButton.Visibility = Visibility.Visible;
        StopButton.IsEnabled = true;
    }

    private void OnScanProgress(ScanProgress progress)
    {
        if (!_isScanning) return;
        ScanPath.Text = TrimMiddle(progress.CurrentPath, 78);
        ScanFiles.Text = $"{progress.Files:N0} 个文件";
        ScanBytes.Text = SizeFormatter.Format(progress.Bytes);
        ScanErrors.Text = progress.Errors > 0 ? $"已跳过 {progress.Errors:N0} 个无法访问的项目" : "";
    }

    private void StartScanPulse()
    {
        var animation = new System.Windows.Media.Animation.DoubleAnimation(-180, 440, TimeSpan.FromSeconds(1.35))
        {
            RepeatBehavior = System.Windows.Media.Animation.RepeatBehavior.Forever,
            EasingFunction = new System.Windows.Media.Animation.SineEase
            {
                EasingMode = System.Windows.Media.Animation.EasingMode.EaseInOut,
            },
        };
        ScanBarTransform.BeginAnimation(TranslateTransform.XProperty, animation);
    }

    private void StopScanPulse()
    {
        ScanBarTransform.BeginAnimation(TranslateTransform.XProperty, null);
        ScanBarTransform.X = -180;
    }

    private static string BuildCompletionStatus(ScanResult result)
    {
        var builder = new StringBuilder();
        builder.Append(result.IsPartial ? "已停止扫描（部分结果）" : "扫描完成");
        builder.Append(" · 用时 ").Append(FormatDuration(result.Elapsed));
        builder.Append($" · {result.Root.FileCount:N0} 个文件 · {result.Root.DirCount:N0} 个文件夹");
        if (result.Errors > 0) builder.Append($" · 跳过 {result.Errors:N0} 个无法访问项");
        return builder.ToString();
    }

    private static string FormatDuration(TimeSpan elapsed)
    {
        if (elapsed.TotalSeconds < 1) return $"{elapsed.TotalMilliseconds:0} 毫秒";
        if (elapsed.TotalSeconds < 60) return $"{elapsed.TotalSeconds:0.0} 秒";
        return $"{(int)elapsed.TotalMinutes} 分 {elapsed.Seconds} 秒";
    }

    private void ShowEmptyState()
    {
        _selectedNode = null;
        _completionStatus = "就绪";
        _isPartial = false;
        DetailsCard.Visibility = Visibility.Collapsed;
        NoContentView.Visibility = Visibility.Collapsed;
        ScanningPanel.Visibility = Visibility.Collapsed;
        EmptyPanel.Visibility = Visibility.Visible;
        Treemap.SetRoot(null, null, _basis);
        HoverTip.Visibility = Visibility.Collapsed;
        HoverStatus.Text = "";
        ViewStatus.Text = "";
        BreadcrumbPanel.Children.Clear();
        ClearDetailsPanel();
        ClearCompositionAndTop();
        StatusText.Text = "就绪";
        UpdateCommandStates();
    }

    private void UpdateAll()
    {
        if (_scanRoot is null)
        {
            ShowEmptyState();
            return;
        }

        DetailsCard.Visibility = Visibility.Visible;
        EmptyPanel.Visibility = Visibility.Collapsed;
        ScanningPanel.Visibility = Visibility.Collapsed;
        SetView(_viewRoot ?? _scanRoot, _selectedNode);
    }

    // ==================== 视图切换 ====================

    private void SetView(FileNode directory, FileNode? select)
    {
        if (_isScanning || _scanRoot is null) return;

        _viewRoot = directory;
        _selectedNode = select;

        Treemap.SetRoot(directory, select, _basis);

        HideHoverTip();
        HoverStatus.Text = "";
        UpdateBreadcrumb();
        UpdateDetails();
        UpdateCompositionAndTop();
        UpdateStatus();
        UpdateCommandStates();

        NoContentView.Visibility = Treemap.HasContent ? Visibility.Collapsed : Visibility.Visible;
        EmptyPanel.Visibility = Visibility.Collapsed;
        ScanningPanel.Visibility = Visibility.Collapsed;
    }

    private void ZoomTo(FileNode directory)
    {
        if (_isScanning || _viewRoot is null || !directory.IsDirectory) return;
        if (ReferenceEquals(directory, _viewRoot)) return;
        if (!_scanRoot!.IsAncestorOf(directory)) return;
        SetView(directory, null);
    }

    private void NavigateUp()
    {
        if (_isScanning || _viewRoot?.Parent is null) return;
        SetView(_viewRoot.Parent, null);
    }

    private void RevealNode(FileNode node)
    {
        if (_isScanning || _scanRoot is null) return;
        var parent = node.Parent ?? _scanRoot;
        if (!_scanRoot.IsAncestorOf(parent)) parent = _scanRoot;
        SetView(parent, node);
    }

    private void UpdateStatus()
    {
        if (_viewRoot is null)
        {
            ViewStatus.Text = "";
            return;
        }

        var files = _viewRoot.FileCount.ToString("N0");
        ViewStatus.Text = $"当前视图 {SizeFormatter.Format(_viewRoot.GetSize(_basis))} · {files} 个文件" + (_isPartial ? " · 部分结果" : "");
        if (!_isScanning) StatusText.Text = _completionStatus;
    }

    private void UpdateBreadcrumb()
    {
        BreadcrumbPanel.Children.Clear();
        if (_viewRoot is null) return;

        var chain = new List<FileNode>();
        for (var node = _viewRoot; node is not null; node = node.Parent) chain.Add(node);
        chain.Reverse();

        var display = new List<FileNode?>();
        if (chain.Count > 5)
        {
            display.Add(chain[0]);
            display.Add(null); // 省略号
            display.AddRange(chain.Skip(chain.Count - 3));
        }
        else
        {
            display.AddRange(chain);
        }

        var chevronBrush = (Brush)FindResource("MutedBrush");
        for (var i = 0; i < display.Count; i++)
        {
            if (i > 0)
            {
                BreadcrumbPanel.Children.Add(new TextBlock
                {
                    Text = "\uE76C",
                    FontFamily = new FontFamily("Segoe MDL2 Assets"),
                    FontSize = 9,
                    Foreground = chevronBrush,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(2, 1, 2, 0),
                });
            }

            var segment = display[i];
            if (segment is null)
            {
                BreadcrumbPanel.Children.Add(new TextBlock
                {
                    Text = "…",
                    FontSize = 12.5,
                    Foreground = chevronBrush,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(6, 0, 6, 0),
                });
                continue;
            }

            var isCurrent = ReferenceEquals(segment, _viewRoot);
            var button = new Button
            {
                Style = (Style)FindResource("LinkButton"),
                IsEnabled = !isCurrent,
                Tag = segment,
                Content = new TextBlock
                {
                    Text = segment.Name,
                    FontSize = 12.5,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    MaxWidth = 190,
                },
            };
            button.Click += Breadcrumb_Click;
            BreadcrumbPanel.Children.Add(button);
        }

        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() => BreadcrumbScroll.ScrollToRightEnd()));
    }

    private void Breadcrumb_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: FileNode node } && node.IsDirectory) ZoomTo(node);
    }

    // ==================== 右侧详情 ====================

    private void ClearDetailsPanel()
    {
        SelName.Text = "";
        SelKind.Text = "";
        SelPath.Text = "";
        SelSize.Text = "";
        SelShare.Text = "";
        SelBoth.Text = "";
        SelCounts.Text = "";
        SelModified.Text = "";
    }

    private void ClearCompositionAndTop()
    {
        _slices.Clear();
        _topFiles.Clear();
        TypeBar.Children.Clear();
        TypeBar.ColumnDefinitions.Clear();
        TopFilesEmpty.Visibility = Visibility.Collapsed;
    }

    private void UpdateDetails()
    {
        var target = _selectedNode ?? _viewRoot;
        if (target is null) return;

        var viewTotal = _viewRoot?.GetSize(_basis) ?? 0;
        var size = target.GetSize(_basis);
        var share = viewTotal > 0 ? Math.Clamp((double)size / viewTotal, 0, 1) : 0;

        SelName.Text = target.Name;
        SelName.ToolTip = target.Name;
        SelPath.Text = target.FullPath;

        if (target.IsDirectory)
        {
            SelKind.Text = "文件夹";
            SelBadge.Background = FrozenBrush(Color.FromRgb(0x23, 0x36, 0x54));
            SelBadgeText.FontFamily = new FontFamily("Segoe MDL2 Assets");
            SelBadgeText.FontSize = 18;
            SelBadgeText.FontWeight = FontWeights.Normal;
            SelBadgeText.Foreground = FrozenBrush(Color.FromRgb(0xA9, 0xC4, 0xFF));
            SelBadgeText.Text = "\uE8B7";
            SelCounts.Text = $"{target.FileCount:N0} 个文件 · {target.DirCount:N0} 个子文件夹";
        }
        else
        {
            var info = FileCategories.Get(target.Category);
            SelKind.Text = string.IsNullOrEmpty(target.Extension)
                ? $"{info.Label}文件"
                : $"{info.Label}文件 · {target.Extension.TrimStart('.').ToUpperInvariant()}";
            SelBadge.Background = FrozenBrush(FileClassifier.GetTileColor(target.Category, target.Extension));
            SelBadgeText.FontFamily = new FontFamily("Microsoft YaHei UI, Segoe UI");
            SelBadgeText.FontSize = 17;
            SelBadgeText.FontWeight = FontWeights.Bold;
            SelBadgeText.Foreground = Brushes.White;
            SelBadgeText.Text = info.Badge;
            SelCounts.Text = $"文件大小 {target.Length:N0} 字节";
        }

        SelSize.Text = SizeFormatter.Format(size);
        SelShare.Text = ReferenceEquals(target, _viewRoot)
            ? $"占当前视图 100% · 共 {target.FileCount:N0} 个文件"
            : $"占当前视图 {SizeFormatter.FormatPercent(share)} · 当前视图 {SizeFormatter.Format(viewTotal)}";

        var columns = SelShareTrack.ColumnDefinitions;
        if (share <= 0)
        {
            columns[0].Width = new GridLength(0);
            columns[1].Width = new GridLength(1, GridUnitType.Star);
        }
        else if (share >= 1)
        {
            columns[0].Width = new GridLength(1, GridUnitType.Star);
            columns[1].Width = new GridLength(0);
        }
        else
        {
            columns[0].Width = new GridLength(share, GridUnitType.Star);
            columns[1].Width = new GridLength(1 - share, GridUnitType.Star);
        }

        var allocated = target.IsDirectory ? target.TotalAllocated : target.Allocated;
        var logical = target.IsDirectory ? target.TotalLength : target.Length;
        SelBoth.Text = $"实际占用 {SizeFormatter.Format(allocated)} · 逻辑大小 {SizeFormatter.Format(logical)}";
        SelModified.Text = target.LastWriteTime == default
            ? ""
            : $"修改时间 {target.LastWriteTime:yyyy-MM-dd HH:mm}";
    }

    private void UpdateCompositionAndTop()
    {
        if (_viewRoot is null) return;

        var total = _viewRoot.GetSize(_basis);
        var stats = TreeStats.Compute(_viewRoot, _basis, 8);

        _slices.Clear();
        TypeBar.Children.Clear();
        TypeBar.ColumnDefinitions.Clear();

        var column = 0;
        foreach (var info in FileCategories.All)
        {
            if (!stats.ByCategory.TryGetValue(info.Category, out var size) || size <= 0) continue;

            var percent = total > 0 ? (double)size / total : 0;
            var brush = FrozenBrush(info.Color);
            _slices.Add(new CategorySlice
            {
                Category = info.Category,
                Label = info.Label,
                Brush = brush,
                Size = size,
                Percent = percent,
                SizeText = SizeFormatter.Format(size),
                PercentText = SizeFormatter.FormatPercent(percent),
            });

            TypeBar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(size, 1), GridUnitType.Star) });
            var segment = new Border { Background = brush, Margin = new Thickness(0, 0, 1.5, 0) };
            Grid.SetColumn(segment, column);
            TypeBar.Children.Add(segment);
            column++;
        }

        _topFiles.Clear();
        for (var i = 0; i < stats.TopFiles.Count; i++)
        {
            var file = stats.TopFiles[i];
            _topFiles.Add(new TopFileItem
            {
                Rank = i + 1,
                Node = file,
                SizeText = SizeFormatter.Format(file.GetSize(_basis)),
                Brush = FrozenBrush(FileClassifier.GetTileColor(file.Category, file.Extension)),
            });
        }
        TopFilesEmpty.Visibility = _topFiles.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void TopFile_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: FileNode node }) RevealNode(node);
    }

    // ==================== 树图交互 ====================

    private void Treemap_NodeSelected(object? sender, TreemapNodeEventArgs e)
    {
        if (_isScanning) return;
        _selectedNode = e.Node;
        UpdateDetails();
    }

    private void Treemap_NodeActivated(object? sender, TreemapNodeEventArgs e)
    {
        if (_isScanning || e.Node is null) return;
        if (e.Node.IsDirectory)
        {
            ZoomTo(e.Node);
        }
        else
        {
            ShellService.RevealInExplorer(e.Node.FullPath, false);
        }
    }

    private void Treemap_HoverChanged(object? sender, TreemapHoverEventArgs e)
    {
        if (_isScanning || e.Node is null || _viewRoot is null)
        {
            HideHoverTip();
            HoverStatus.Text = "";
            return;
        }

        var node = e.Node;
        var viewTotal = _viewRoot.GetSize(_basis);
        var size = node.GetSize(_basis);
        var share = viewTotal > 0 ? (double)size / viewTotal : 0;
        var kind = node.IsDirectory ? "文件夹" : FileCategories.Get(node.Category).Label;
        var shareText = SizeFormatter.FormatPercent(share);

        HoverStatus.Text = $"{node.Name} · {kind} · {SizeFormatter.Format(size)} · 占当前视图 {shareText}";

        TipTitle.Text = node.Name;
        TipLine1.Text = $"{kind} · {SizeFormatter.Format(size)} · 占当前视图 {shareText}";
        TipLine2.Text = node.FullPath;
        HoverTip.Visibility = Visibility.Visible;

        HoverTip.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var desired = HoverTip.DesiredSize;
        var position = Treemap.TranslatePoint(e.Position, TipLayer);

        var layerWidth = TipLayer.ActualWidth;
        var layerHeight = TipLayer.ActualHeight;
        var left = position.X + 16;
        var top = position.Y + 18;

        if (left + desired.Width > layerWidth - 6) left = position.X - desired.Width - 14;
        if (left < 6) left = 6;
        if (top + desired.Height > layerHeight - 6) top = position.Y - desired.Height - 12;
        if (top < 6) top = 6;

        Canvas.SetLeft(HoverTip, left);
        Canvas.SetTop(HoverTip, top);
    }

    private void HideHoverTip()
    {
        HoverTip.Visibility = Visibility.Collapsed;
    }

    // ==================== 右键菜单与删除 ====================

    private void Treemap_ContextRequested(object? sender, TreemapNodeEventArgs e)
    {
        if (_isScanning || e.Node is null) return;
        ShowNodeContextMenu(e.Node);
    }

    private void ShowNodeContextMenu(FileNode node)
    {
        var menu = new ContextMenu
        {
            PlacementTarget = Treemap,
            Placement = PlacementMode.MousePoint,
        };

        if (!node.IsDirectory)
        {
            menu.Items.Add(CreateMenuItem("打开文件", "\uE8A7", (_, _) => ShellService.OpenFile(node.FullPath)));
        }

        menu.Items.Add(CreateMenuItem(
            node.IsDirectory ? "在资源管理器中打开" : "打开所在位置",
            "\uE838",
            (_, _) => ShellService.RevealInExplorer(node.FullPath, node.IsDirectory)));

        menu.Items.Add(CreateMenuItem("复制路径", "\uE8C8", (_, _) => CopyPath(node.FullPath)));
        menu.Items.Add(new Separator());

        var deleteItem = CreateMenuItem("移到回收站", "\uE74D", (_, _) => _ = DeleteNodeAsync(node));
        deleteItem.Foreground = FrozenBrush(Color.FromRgb(0xF8, 0x71, 0x71));
        menu.Items.Add(deleteItem);

        menu.IsOpen = true;
    }

    private MenuItem CreateMenuItem(string header, string glyph, RoutedEventHandler handler)
    {
        var item = new MenuItem
        {
            Header = header,
            Icon = new TextBlock
            {
                Text = glyph,
                FontFamily = new FontFamily("Segoe MDL2 Assets"),
                FontSize = 12,
                Foreground = (Brush)FindResource("SubTextBrush"),
                VerticalAlignment = VerticalAlignment.Center,
            },
        };
        item.Click += handler;
        return item;
    }

    private void CopyPath(string path)
    {
        try
        {
            Clipboard.SetText(path);
            StatusText.Text = "已复制路径到剪贴板";
        }
        catch
        {
            StatusText.Text = "复制失败，剪贴板暂时不可用";
        }
    }

    private async Task DeleteNodeAsync(FileNode node)
    {
        if (_isScanning || _scanRoot is null || node.Parent is null) return;

        var size = node.GetSize(_basis);
        var parent = node.Parent;
        string message;
        string detail;

        if (node.IsDirectory)
        {
            message = $"确定把文件夹“{node.Name}”及其中的 {node.FileCount:N0} 个文件移到回收站吗？";
            detail = $"将释放约 {SizeFormatter.Format(size)} 空间。文件会进入回收站，之后仍可还原。";
        }
        else
        {
            message = $"确定把文件“{node.Name}”移到回收站吗？";
            detail = $"将释放约 {SizeFormatter.Format(size)} 空间。文件会进入回收站，之后仍可还原。";
        }

        var confirm = new ConfirmWindow("移到回收站", message, detail) { Owner = this };
        if (confirm.ShowDialog() != true) return;

        var path = node.FullPath;
        var viewInsideDeleted = node.IsAncestorOf(_viewRoot);

        // 让确认框先完成关闭，再执行外壳操作。
        await Task.Yield();

        if (!ShellService.MoveToRecycleBin(path))
        {
            MessageBox.Show(
                this,
                "无法移到回收站。\n\n可能的原因：文件正在被占用、权限不足，或项目超出了回收站容量。",
                "操作未完成",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            return;
        }

        FileNode.Detach(node);
        _completionStatus = $"已移到回收站：{node.Name} · 释放 {SizeFormatter.Format(size)}";

        FileNode newView;
        FileNode? newSelect = null;
        if (viewInsideDeleted || _viewRoot is null)
        {
            newView = parent;
        }
        else
        {
            newView = _viewRoot;
            if (_selectedNode is not null && !ReferenceEquals(_selectedNode, node) && newView.IsAncestorOf(_selectedNode))
                newSelect = _selectedNode;
        }

        _selectedNode = newSelect;
        SetView(newView, newSelect);
        LoadDrives(_scanRoot.FullPath);
    }

    // ==================== 搜索 ====================

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        SearchHint.Visibility = string.IsNullOrEmpty(SearchBox.Text) ? Visibility.Visible : Visibility.Collapsed;
    }

    private void SearchBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            PerformSearch(SearchBox.Text);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            SearchBox.Text = "";
            e.Handled = true;
        }
    }

    private void PerformSearch(string query)
    {
        query = query.Trim();
        if (_isScanning) return;
        if (_scanRoot is null)
        {
            StatusText.Text = "请先扫描一个磁盘或文件夹";
            return;
        }
        if (query.Length == 0) return;

        FileNode? best = null;
        long bestSize = -1;

        var stack = new Stack<FileNode>();
        stack.Push(_scanRoot);
        while (stack.Count > 0)
        {
            var node = stack.Pop();
            if (!ReferenceEquals(node, _scanRoot) && node.Name.Contains(query, StringComparison.OrdinalIgnoreCase))
            {
                var size = node.GetSize(_basis);
                if (size > bestSize)
                {
                    best = node;
                    bestSize = size;
                }
            }
            if (node.Children is null) continue;
            for (var i = 0; i < node.Children.Count; i++) stack.Push(node.Children[i]);
        }

        if (best is null)
        {
            StatusText.Text = $"未找到名称包含“{query}”的项目";
            return;
        }

        if (best.IsDirectory)
            SetView(best, best);
        else
            SetView(best.Parent ?? _scanRoot, best);

        StatusText.Text = $"已定位到“{best.Name}”";
        Treemap.Focus();
    }

    // ==================== 工具方法 ====================

    private static FileNode? FindByPath(FileNode root, string fullPath)
    {
        var rootPath = root.FullPath;
        if (string.Equals(fullPath, rootPath, StringComparison.OrdinalIgnoreCase)) return root;

        var prefix = rootPath.EndsWith('\\') ? rootPath : rootPath + "\\";
        if (!fullPath.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return null;

        var parts = fullPath.Substring(prefix.Length).Split('\\', StringSplitOptions.RemoveEmptyEntries);
        var current = root;
        foreach (var part in parts)
        {
            if (current.Children is null) return null;
            FileNode? next = null;
            for (var i = 0; i < current.Children.Count; i++)
            {
                var child = current.Children[i];
                if (string.Equals(child.Name, part, StringComparison.OrdinalIgnoreCase))
                {
                    next = child;
                    break;
                }
            }
            if (next is null) return null;
            current = next;
        }
        return current;
    }

    private static string TrimMiddle(string text, int maxLength)
    {
        if (string.IsNullOrEmpty(text) || text.Length <= maxLength) return text;
        var head = (int)(maxLength * 0.38);
        var tail = maxLength - head - 1;
        return string.Concat(text.AsSpan(0, head), "…", text.AsSpan(text.Length - tail));
    }

    private static Brush FrozenBrush(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }
}
