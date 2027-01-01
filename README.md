# SpaceMap · 硬盘空间探查器

[![License](https://img.shields.io/badge/License-Apache%202.0-blue.svg)](LICENSE)

SpaceMap 是一个用 **C# / WPF** 编写的 Windows 磁盘空间分析工具：扫描磁盘或文件夹后，用嵌套矩形树图（Squarified Treemap）展示每个文件、文件夹占用的空间——**图块的面积与文件大小成正比**，一眼就能看出空间被谁“吃”掉了。

![界面截图](docs/screenshot.png)

## 功能特性

- **磁盘 / 文件夹扫描**：扫描本地磁盘、可移动磁盘或任意文件夹；后台线程执行，实时显示已发现文件数、累计大小和当前路径；可随时停止并查看已扫描的部分结果。
- **矩形树图**：Squarified 布局，文件夹嵌套显示（带标题栏与大小），叶子图块按文件类型着色，面积 = 大小；图块内直接标注文件名、大小与占比。
- **两种面积口径**：`实际占用`（按簇对齐估算）与 `逻辑大小` 可随时切换，图块、详情与统计同步更新。
- **交互**：悬停高亮并显示提示；单击选中；双击文件夹放大；双击文件打开所在位置；面包屑与“上一级”导航。
- **右键菜单**：打开文件、在资源管理器中打开 / 打开所在位置、复制路径、移到回收站（带确认对话框，可在回收站还原）。
- **详细信息面板**：选中项的大小、占当前视图比例、两种口径大小、文件 / 文件夹数量、修改时间；当前视图的类型构成条与最大的 8 个文件（点击可定位）。
- **搜索定位**：在当前扫描树中查找名称包含关键字的项目，自动定位到体积最大的一项并选中。
- **欢迎页**：展示各磁盘的容量、可用空间与占用条，点击磁盘卡片即可开始扫描。

### 快捷键

| 按键 | 作用 |
| --- | --- |
| `Backspace` | 返回上一级 |
| `F5` | 重新扫描当前磁盘 / 文件夹（保留当前视图与选中项） |
| `Ctrl + F` | 聚焦搜索框 |
| `Enter` | 放大选中的文件夹（在搜索框中为执行搜索） |
| `Esc` | 取消选中（在搜索框中为清空关键字） |

## 运行

### 直接下载（推荐）

前往 [Releases](https://github.com/yusen-han/SpaceMap/releases/latest) 下载单文件版 `SpaceMap-v1.0.0-win-x64.exe`（约 62 MB，自包含 .NET 运行时，无需另装环境）：

```powershell
# 双击运行，或带参数启动时直接扫描指定文件夹
.\SpaceMap-v1.0.0-win-x64.exe "D:\Downloads"
```

> 单文件版首次启动会把运行所需文件解压到 `%TEMP%\.net\SpaceMap`，需要几秒钟；之后启动会复用已解压的缓存。

### 从源码运行 / 发布

环境要求：Windows 10 / 11 x64，.NET 11 SDK（或 .NET 11 Desktop Runtime）。

```powershell
# 从源码运行
dotnet run --project SpaceMap -c Release

# 发布依赖框架的目录版
dotnet publish SpaceMap -c Release -o publish
.\publish\SpaceMap.exe "D:\Downloads"

# 发布自包含单文件 exe（WPF 需要 IncludeAllContentForSelfExtract 以正确加载混合模式程序集）
dotnet publish SpaceMap/SpaceMap.csproj -c Release -r win-x64 --self-contained true `
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
  -p:IncludeAllContentForSelfExtract=true -p:EnableCompressionInSingleFile=true `
  -p:DebugType=none -p:DebugSymbols=false -o publish-single/win-x64
```

也可以在 Visual Studio 中打开 `SpaceMap.sln` 后直接启动 `SpaceMap` 项目。

## 面积口径与统计说明

- **实际占用**：对每个文件按所在卷的簇大小向上取整（`GetDiskFreeSpace`，NTFS 通常为 4 KB），再逐级汇总；空文件记为 0。未考虑 NTFS 压缩、稀疏文件、硬链接、备用数据流以及 MFT / 目录元数据，因此是**估算值**（界面提示中也标注为“估算”）。
- **逻辑大小**：文件 `Length` 的直接求和。
- 扫描时跳过符号链接、目录联接等重解析点，避免循环与重复统计；无权限访问的目录会被跳过并计入“跳过项”。
- 文件夹本身不单独占用图块面积，面积全部来自其内部文件。

## 项目结构

```
SpaceMap/
  Models/       FileNode、FileCategory、DriveItem、视图模型
  Services/     DiskScanner（扫描）、FileClassifier（分类与配色）、ShellService（外壳操作）、SizeFormatter
  Controls/     TreemapView（布局、渲染与交互）、TreemapLayout（Squarified 算法）
  Themes/       Styles.xaml（深色主题控件样式）
  Dialogs/      ConfirmWindow（移到回收站确认框）
  MainWindow.xaml(.cs)
SpaceMap.Tests/ 无第三方依赖的控制台冒烟测试
docs/           截图
```

## 测试

```powershell
dotnet run --project SpaceMap.Tests
```

测试覆盖：Squarify 布局（面积比例、不重叠、长宽比）、扫描统计、簇对齐、文件分类与配色范围、摘除节点后的祖先汇总、TreeStats，以及 `TreemapView` 的布局 + 渲染冒烟测试（包含大量极小文件夹分支）。

## 实现要点

- **Squarified Treemap**：先把权重（字节数）归一化为面积，再按行贪心扩展并最小化当前行的最差长宽比；每个文件夹在分到的区域内递归布局，标题栏与内边距从区域中扣除。
- **渲染性能**：整棵树预先构建为冻结的 `DrawingGroup` 缓存；悬停 / 选中时只叠加高亮描边，不重画所有图块；窗口缩放经过 35 ms 防抖后重新布局；过小的图块会被跳过绘制或折叠为纯色文件夹块。
- **扫描与取消**：后台线程深度优先枚举，`IProgress` 按约 90 ms 节流上报；取消时返回部分结果树，并保证祖先汇总数据一致。
- **回收站**：通过 `SHFileOperation`（`FOF_ALLOWUNDO`）移入回收站，删除后立即更新树图、类型构成、最大文件与状态栏。

## 已知限制

- 仅支持 Windows x64；Releases 中的单文件版已自包含 .NET 运行时，`publish/` 目录版与源码运行需要 .NET 11 运行时。
- 不含文件系统元数据开销，实际占用为按簇对齐的估算值。
- 树图中最多嵌套 14 层文件夹，更深的层级请双击放大查看。
- 搜索仅匹配文件 / 文件夹名称（不区分大小写），不搜索文件内容。

## 许可证

本项目基于 [Apache License 2.0](LICENSE) 开源，Copyright 2026 yusen-han。
