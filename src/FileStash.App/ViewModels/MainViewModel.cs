using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FileStash.App.Controls;
using FileStash.App.Resources;
using FileStash.App.Services;
using FileStash.App.Views;
using FileStash.Core.Abstractions;
using FileStash.Core.Models;
using FileStash.Core.Services;
using FileStash.Core.Utils;
using Serilog;

namespace FileStash.App.ViewModels;

/// <summary>主窗口的 ViewModel。</summary>
public sealed partial class MainViewModel : ObservableObject
{
    private readonly IStashService _stash;
    private readonly ShelfLifetimeService? _lifetime;
    private readonly IStashGroupRepository _groups;
    private readonly IStashItemRepository _items;
    private readonly IApplyPlanner _planner;
    private readonly IApplyExecutor _executor;
    private readonly IBlobStore _blobStore;
    private readonly ISettingsService _settings;
    private readonly IDragExportService _dragExport;
    private readonly IOperationRepository _operations;
    private readonly IOperationEntryRepository _operationEntries;
    private readonly IDialogService _dialogs;
    private readonly AppPaths _paths;
    private readonly PathMapper _mapper = new();

    /// <summary>当前正在跑的可中止长任务（加入暂存 / 写回），用来中止。</summary>
    private CancellationTokenSource? _currentOperation;
    private readonly SemaphoreSlim _addLock = new(1, 1);

    public MainViewModel(
        IStashService stash,
        IStashGroupRepository groups,
        IStashItemRepository items,
        IApplyPlanner planner,
        IApplyExecutor executor,
        IBlobStore blobStore,
        ISettingsService settings,
        IDragExportService dragExport,
        IOperationRepository operations,
        IOperationEntryRepository operationEntries,
        IDialogService dialogs,
        AppPaths paths,
        ShelfLifetimeService? lifetime = null)
    {
        _stash = stash;
        _lifetime = lifetime;
        _groups = groups;
        _items = items;
        _planner = planner;
        _executor = executor;
        _blobStore = blobStore;
        _settings = settings;
        _dragExport = dragExport;
        _operations = operations;
        _operationEntries = operationEntries;
        _dialogs = dialogs;
        _paths = paths;

        _workbenchViewMode = settings.Current.WorkbenchViewMode;
        _compactIconView = settings.Current.CompactIconView;
        // The workbench conflict policy starts from the saved default; this setting was write-only before.
        _conflictPolicy = settings.Current.DefaultConflictPolicy;
    }

    public ObservableCollection<GroupViewModel> Groups { get; } = [];

    public IReadOnlyList<ItemViewModel> Items { get; private set; } = [];

    /// <summary>
    /// 工作台档位。切换即刻写回设置：这是工具栏上的偏好，不该等用户去点"保存"。
    /// </summary>
    public WorkbenchViewMode WorkbenchViewMode
    {
        get => _workbenchViewMode;
        set
        {
            if (_workbenchViewMode == value)
            {
                return;
            }

            SetProperty(ref _workbenchViewMode, value);
            OnPropertyChanged(nameof(IsIconView));

            // 无头诊断（--smoke / --shots / --probe）也会设档位来拍各档的样子：
            // 那不该变成用户重启后看到的默认档。和"无头不许弹模态框"同一条规矩。
            if (!App.InSmoke)
            {
                _settings.Current.WorkbenchViewMode = value;
                _settings.Save(_settings.Current);
            }

            RebuildWorkbenchRows();
        }
    }

    private WorkbenchViewMode _workbenchViewMode;

    public bool IsIconView => WorkbenchViewMode == WorkbenchViewMode.Icons;

    public bool CompactIconView
    {
        get => _compactIconView;
        set
        {
            if (!SetProperty(ref _compactIconView, value))
            {
                return;
            }

            if (!App.InSmoke)
            {
                _settings.Current.CompactIconView = value;
                _settings.Save(_settings.Current);
            }
        }
    }

    private bool _compactIconView;

    /// <summary>
    /// 树视图真正渲染的行：树与列表档就是 <see cref="Items"/> 本身，
    /// "按来源"档换成目录节头 + 节内条目。
    /// </summary>
    /// <remarks>
    /// 每次重建都复用同一批 <see cref="ItemViewModel"/> 实例，选中态与展开态才不会在刷新时掉。
    /// </remarks>
    public IReadOnlyList<TreeRowViewModel> WorkbenchRows => _workbenchRows;

    public IReadOnlyList<ItemViewModel> FilteredItems => _filteredItems;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSearchQuery))]
    [NotifyPropertyChangedFor(nameof(HasSearchNoMatches))]
    private string _searchQuery = string.Empty;

    public bool HasSearchQuery => !string.IsNullOrWhiteSpace(SearchQuery);

    public bool HasSearchNoMatches => HasSearchQuery && !HasNoItems && _filteredItems.Count == 0;

    partial void OnSearchQueryChanged(string value) => RebuildWorkbenchRows();

    [RelayCommand]
    private void ClearSearch() => SearchQuery = string.Empty;

    private List<TreeRowViewModel> _workbenchRows = [];
    private List<ItemViewModel> _filteredItems = [];

    private void RebuildWorkbenchRows()
    {
        var query = SearchQuery.Trim();
        _filteredItems = string.IsNullOrEmpty(query)
            ? [.. Items]
            : [.. Items.Where(item => MatchesSearch(item, query))];

        _workbenchRows = _workbenchViewMode == WorkbenchViewMode.BySourceFolder
            ? BuildSourceFolderRows(_filteredItems)
            : [.. _filteredItems.Cast<TreeRowViewModel>()];

        OnPropertyChanged(nameof(FilteredItems));
        OnPropertyChanged(nameof(HasSearchNoMatches));
        OnPropertyChanged(nameof(WorkbenchRows));
    }

    private static bool MatchesSearch(ItemViewModel item, string query) =>
        item.DisplayName.Contains(query, StringComparison.OrdinalIgnoreCase)
        || item.RelativePath.Contains(query, StringComparison.OrdinalIgnoreCase)
        || item.SourcePath.Contains(query, StringComparison.OrdinalIgnoreCase)
        || item.Children.Any(child =>
            child.DisplayName.Contains(query, StringComparison.OrdinalIgnoreCase)
            || child.RelativePath.Contains(query, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// 按来源目录分节：节序按"第一次见到那个目录"，节内保持加入序。
    /// 目录键走大小写不敏感比较 —— Windows 上同一个目录的两种拼法不能分成两节。
    /// </summary>
    private static List<TreeRowViewModel> BuildSourceFolderRows(IEnumerable<ItemViewModel> items)
    {
        var sections = new List<SourceFolderRowViewModel>();
        var byDirectory = new Dictionary<string, SourceFolderRowViewModel>(StringComparer.OrdinalIgnoreCase);

        foreach (var item in items)
        {
            var directory = Path.GetDirectoryName(item.SourcePath) ?? string.Empty;
            var key = PathUtil.Normalize(directory);

            if (!byDirectory.TryGetValue(key, out var section))
            {
                // 节头念第一次出现的那种拼法，不做大小写归一显示
                section = new SourceFolderRowViewModel(directory);
                byDirectory[key] = section;
                sections.Add(section);
            }

            section.Children.Add(item);
        }

        return [.. sections.Cast<TreeRowViewModel>()];
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelectedGroup))]
    [NotifyPropertyChangedFor(nameof(CompactHeader))]
    [NotifyPropertyChangedFor(nameof(ShelfHeader))]
    [NotifyCanExecuteChangedFor(nameof(DeleteGroupCommand))]
    private GroupViewModel? _selectedGroup;

    /// <summary>紧凑抬头念当前是哪个箱：只写"暂存区"时，多个箱看不出在看哪一个。</summary>
    public string CompactHeader => SelectedGroup?.DisplayName ?? Strings.CompactTitle;
    public string ShelfHeader => SelectedGroup?.Group.Kind == StashGroupKind.Default
        ? Strings.CompactTitle : CompactHeader;

    /// <summary>
    /// 紧凑模式：窗口缩成一个小小的"暂存区"，只管一件事 —— 把东西拖出去存到别处。
    /// 展开之后才是完整的工作台（各种规则转移：原位置 / 其他根目录 / 指定路径，结构与冲突策略）。
    /// </summary>
    /// <remarks>
    /// 默认是紧凑的：多数时候用户只想"把这个拖走"，不该先面对一屏规则。
    /// 需要改写回规则时再展开。
    /// </remarks>
    [ObservableProperty]
    private bool _isCompact = true;

    /// <summary>展开成完整工作台。</summary>
    [RelayCommand]
    private void Expand() => IsCompact = false;

    /// <summary>收回成小暂存区。</summary>
    [RelayCommand]
    private void Collapse() => IsCompact = true;

    /// <summary>切换紧凑货架与完整工作台。</summary>
    [RelayCommand]
    private void ToggleCompact() => IsCompact = !IsCompact;

    /// <summary>一键唤出：直接叫出小暂存区（托盘与全局快捷键走这条）。</summary>
    public void ShowCompactPanel()
    {
        IsCompact = true;
        var window = OwnWindow;

        if (window is not null)
        {
            if (_settings.Current.SummonAtCursor)
            {
                WindowEffects.PlaceNearCursor(window);
            }
            else
            {
                WindowEffects.PlaceAtBottomRight(window);
            }
        }

        ShowMainWindow();
    }



    /// <summary>打开完整工作台（托盘菜单走这条）。</summary>
    public void ShowWorkbench()
    {
        IsCompact = false;
        ShowMainWindow();
    }

    [ObservableProperty]
    private ItemViewModel? _selectedItem;

    [ObservableProperty]
    private string _statusText = Strings.StatusReady;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(BusyText))]
    [NotifyPropertyChangedFor(nameof(HasProgress))]
    [NotifyPropertyChangedFor(nameof(CanAbort))]
    [NotifyCanExecuteChangedFor(nameof(ClearAllBoxesCommand))]
    private bool _isBusy;

    /// <summary>
    /// 进度。加入与写入都是批量的（几 GB 的文件要加好一会儿），屏上得有一个"跑到哪了"的读数 ——
    /// 以前 <see cref="StatusText"/> 被赋值十几处却没有任何一处绑定，
    /// 那些文案写在屏幕上不存在的地方，用户只看到多出一个「中止」。
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ProgressValue))]
    [NotifyPropertyChangedFor(nameof(HasProgress))]
    private int _progressDone;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ProgressValue))]
    [NotifyPropertyChangedFor(nameof(HasProgress))]
    private int _progressTotal;

    /// <summary>0–1 的比例；总数未知时给 0（这时不画进度条，只有一行字）。</summary>
    public double ProgressValue => ProgressTotal <= 0 ? 0 : (double)ProgressDone / ProgressTotal;

    public bool HasProgress => IsBusy && ProgressTotal > 0;

    private void ReportProgress(ProgressInfo info)
    {
        ProgressDone = info.Done;
        ProgressTotal = info.Total;
    }

    private void ClearProgress()
    {
        ProgressDone = 0;
        ProgressTotal = 0;
    }

    /// <summary>
    /// 「中止」只在确实有可取消的长任务时出现：刷新快照、准备拖出这类短暂忙碌
    /// 没有挂 CTS，给一颗按了没反应的按钮比不给更糟。
    /// </summary>
    public bool CanAbort => IsBusy && _currentOperation is not null;

    // ---- 目标面板 ----

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelectedGroup))]
    [NotifyPropertyChangedFor(nameof(StatusSummary))]
    [NotifyPropertyChangedFor(nameof(HasTargetPath))]
    [NotifyPropertyChangedFor(nameof(DestinationPreview))]
    private TargetMode _targetMode = TargetMode.OriginalLocation;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DestinationPreview))]
    private string _targetPath = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DestinationPreview))]
    private StructureMode _structure = StructureMode.FullRelative;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DestinationPreview))]
    private int _stripLeadingSegments;

    // The preview is cached state: NotifyPropertyChangedFor alone only re-reads the stale value.
    partial void OnTargetModeChanged(TargetMode value)
    {
        // 切到"指定路径"/"其他根目录"时预填上次用过的目录。启动仍默认"原位置"，
        // 这里只在用户主动切目标时生效，不改变默认写回行为。
        if (value != TargetMode.OriginalLocation && string.IsNullOrWhiteSpace(TargetPath))
        {
            var last = _settings.Current.LastTargetDirectory;

            if (!string.IsNullOrWhiteSpace(last))
            {
                TargetPath = last;
            }
        }

        UpdateDestinationPreview();
    }
    partial void OnTargetPathChanged(string value) => UpdateDestinationPreview();
    partial void OnStructureChanged(StructureMode value) => UpdateDestinationPreview();
    partial void OnStripLeadingSegmentsChanged(int value) => UpdateDestinationPreview();

    [ObservableProperty]
    private bool _autoGitAdd;

    /// <summary>顶栏上的一句摘要。</summary>
    private static readonly ShelfSummary EmptyShelf = new();
    private ShelfSummary Shelf => SelectedGroup?.Summary ?? EmptyShelf;
    public int FloatingCount => Shelf.ItemCount + Shelf.EntryCount;
    public IReadOnlyDictionary<string, int> RepositoryCounts => Shelf.Repositories;

    public string StatusSummary => HasNoItems ? Strings.StatusEmpty :
        Strings.Format(Strings.StatusSummary, Shelf.ItemCount, Shelf.EntryCount, ItemViewModel.FormatSize(Shelf.TotalBytes));

    public string? ShelfFileName => Shelf.SingleFileName;

    public string ShelfSummary
    {
        get
        {
            var size = ItemViewModel.FormatSize(Shelf.TotalBytes);
            return ShelfFileName is not null ? size : Strings.Format(Strings.ShelfSummaryFormat, Shelf.ItemCount, size);
        }
    }

    public string DragAllBadgeText => Shelf.ItemCount.ToString(System.Globalization.CultureInfo.CurrentCulture);
    public bool HasNoItems => Shelf.ItemCount == 0;

    /// <summary>底部目标槽上"将写入"的落点。</summary>
    public string DestinationPreview
    {
        get => _destinationPreview;
        private set
        {
            if (string.Equals(_destinationPreview, value, StringComparison.Ordinal))
            {
                return;
            }

            _destinationPreview = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(DestinationFileName));
            OnPropertyChanged(nameof(DestinationDirectory));
            OnPropertyChanged(nameof(HasDestination));
        }
    }

    public string DestinationFileName => Path.GetFileName(DestinationPreview);
    public string DestinationDirectory => Path.GetDirectoryName(DestinationPreview) ?? string.Empty;

    /// <summary>算得出落点没有（没有内容时给个说明，别留一根空线）。</summary>
    public bool HasDestination => !string.IsNullOrEmpty(_destinationPreview);

    /// <summary>
    /// 算不出落点时该说的那句话：台面空是「还没有可写入的内容」，
    /// 有内容却选不到落点是「请先选择目标文件夹」—— 后者照旧写「没有内容」会让人以为暂存项丢了。
    /// </summary>
    public string DestinationHint => CanWrite ? Strings.TargetFolderHint : Strings.NothingToWrite;

    private string _destinationPreview = string.Empty;

    /// <summary>界面请求打开设置窗口（由 App 处理，ViewModel 不碰窗口）。</summary>
    public event Action? SettingsRequested;
    public event Action? HistoryRequested;
    public event Action? GitChangesRequested;
    public event Action? FloatingWindowToggleRequested;
    public event Action? RootPresetsRequested;
    public event Action? AboutRequested;

    [RelayCommand]
    private void OpenSettings() => SettingsRequested?.Invoke();

    [RelayCommand]
    private void OpenHistory() => HistoryRequested?.Invoke();

    [RelayCommand]
    private void OpenGitChanges() => GitChangesRequested?.Invoke();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FloatingWindowActionText))]
    private bool _isFloatingWindowVisible;

    public string FloatingWindowActionText => IsFloatingWindowVisible
        ? Strings.TrayHideFloatingWindow
        : Strings.TrayFloatingWindow;

    [RelayCommand]
    private void ToggleFloatingWindow() => FloatingWindowToggleRequested?.Invoke();

    [RelayCommand]
    private void OpenRootPresets() => RootPresetsRequested?.Invoke();

    [RelayCommand]
    private void OpenAbout() => AboutRequested?.Invoke();

    public IReadOnlyList<EnumOption<TargetMode>> TargetModes { get; } =
    [
        new(TargetMode.OriginalLocation, Strings.TargetOriginal),
        new(TargetMode.AnotherRoot, Strings.TargetAnotherRoot),
        new(TargetMode.SpecifiedPath, Strings.TargetSpecifiedPath),
    ];

    public IReadOnlyList<EnumOption<StructureMode>> Structures { get; } =
    [
        new(StructureMode.FullRelative, Strings.StructureFullRelative),
        new(StructureMode.ItemOnly, Strings.StructureItemOnly),
        new(StructureMode.Flatten, Strings.StructureFlatten),
    ];

    public IReadOnlyList<EnumOption<ConflictPolicy>> Policies { get; } =
    [
        new(ConflictPolicy.Ask, Strings.ConflictAsk),
        new(ConflictPolicy.Overwrite, Strings.ActionOverwrite),
        new(ConflictPolicy.Skip, Strings.ActionSkip),
        new(ConflictPolicy.Rename, Strings.ActionRename),
    ];

    public bool HasSelectedGroup => SelectedGroup is not null;

    /// <summary>
    /// 台面上有没有东西。以前「写回」「预览」在任何时候都可点，
    /// 空箱点下去只在一行看不见的位置给一句反馈。
    /// </summary>
    public bool CanWrite => !HasNoItems;

    private void RaiseWriteCommands()
    {
        ApplyCommand.NotifyCanExecuteChanged();
        PreviewCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(DestinationHint));
    }

    /// <summary>冲突策略。</summary>
    [ObservableProperty]
    private ConflictPolicy _conflictPolicy = ConflictPolicy.Ask;

    /// <summary>当前暂存项涉及哪些仓库（分支监听用）。</summary>
    public event Action<IReadOnlyList<string>>? RepositoriesChanged;

    /// <summary>原位置模式不需要填目标路径。</summary>
    public bool HasTargetPath => TargetMode != TargetMode.OriginalLocation;

    /// <summary>选一个目标目录。</summary>
    [RelayCommand]
    private void BrowseTargetPath()
    {
        var path = _dialogs.PickFolder();

        if (path is not null)
        {
            TargetPath = path;
            RememberTargetPath();
        }
    }

    public string BusyText => IsBusy ? Strings.StatusBusy : string.Empty;

    /// <summary>切换组就换一份暂存项。</summary>
    partial void OnSelectedGroupChanged(GroupViewModel? value)
    {
        if (IsRebuildingGroups) return;
        SyncGroupSelection();
        SearchQuery = string.Empty;
        RememberSelectedGroup();
        _ = value is null ? LoadItemsAsync(null) : LoadGroupsAsync(value.Id);
    }

    partial void OnIsCompactChanged(bool value)
    {
        // Collapsing an unchanged workbench must not destroy its selection or expanded nodes.
        if (value) _itemLoadVersion++;
        else if (SelectedGroup is not null) _ = LoadGroupsAsync(preserveUnchanged: Items.Count != 0);
    }

    /// <summary>启动时加载组与暂存项。</summary>
    internal bool IsRebuildingGroups { get; private set; }
    private bool _isIndependentShelf;
    private int _groupLoadVersion;
    private int _itemLoadVersion;
    private int _sourceStatusVersion;
    private CancellationTokenSource? _sourceStatusCancellation;
    private Task? _initialization;
    public async Task InitializeAsync()
    {
        var initialization = _initialization ??= InitializeCoreAsync();
        try { await initialization; }
        catch
        {
            if (ReferenceEquals(_initialization, initialization)) _initialization = null;
            throw;
        }
    }

    private async Task InitializeCoreAsync()
    {
        var lastGroupId = _settings.Current.LastGroupId;
        await ShelfGroupMigration.AdoptLegacyAsync(_groups);
        await _stash.CreateGroupAsync(Strings.DefaultGroupName, StashGroupKind.Default);
        await LoadGroupsAsync(lastGroupId);
    }

    private void RememberSelectedGroup()
    {
        var id = SelectedGroup?.Id;
        if (_isIndependentShelf || App.InSmoke || id is null || _settings.Current.LastGroupId == id) return;

        var updated = _settings.Current.Clone();
        updated.LastGroupId = id;
        try { _settings.Save(updated); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Warning(ex, "Unable to save the main window's selected stash group");
        }
    }

    /// <summary>记住这次写回的目标目录，下次切到指定路径 / 其他根目录时预填。</summary>
    private void RememberTargetPath()
    {
        if (App.InSmoke || TargetMode == TargetMode.OriginalLocation) return;

        var path = TargetPath.Trim();
        if (path.Length == 0 || string.Equals(_settings.Current.LastTargetDirectory, path, StringComparison.OrdinalIgnoreCase)) return;

        var updated = _settings.Current.Clone();
        updated.LastTargetDirectory = path;
        try { _settings.Save(updated); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Warning(ex, "Unable to save the last write-back target directory");
        }
    }

    [RelayCommand]
    private async Task NewGroupAsync()
    {
        var name = _dialogs.PromptText(Strings.NewGroupTitle, string.Empty);

        if (name is null)
        {
            return;
        }

        var group = await _stash.CreateGroupAsync(name);
        await LoadGroupsAsync(group.Id);
    }

    [RelayCommand]
    private async Task RenameGroupAsync()
    {
        if (SelectedGroup is null)
        {
            return;
        }

        var name = _dialogs.PromptText(Strings.RenameGroupTitle, SelectedGroup.DisplayName);

        if (name is null)
        {
            return;
        }

        await _stash.RenameGroupAsync(SelectedGroup.Id, name);
        await LoadGroupsAsync();
    }

    private bool CanDeleteGroup() => SelectedGroup is { Group.Kind: not StashGroupKind.Default };

    [RelayCommand(CanExecute = nameof(CanDeleteGroup))]
    private async Task DeleteGroupAsync()
    {
        if (SelectedGroup is not { Group.Kind: not StashGroupKind.Default } group)
        {
            return;
        }

        if (!_dialogs.Confirm(Strings.DeleteGroupTitle, Strings.Format(Strings.DeleteGroupConfirm, group.DisplayName)))
        {
            return;
        }

        await _stash.DeleteGroupAsync(group.Id);
        await LoadGroupsAsync();
    }

    private bool CanClearAllBoxes() => !IsBusy;

    [RelayCommand(CanExecute = nameof(CanClearAllBoxes))]
    private async Task ClearAllBoxesAsync()
    {
        var totalItems = Groups.Sum(group => group.ItemCount);

        if (totalItems > 0 || Groups.Count > 1)
        {
            if (!_dialogs.Confirm(Strings.ClearAllBoxesTitle, Strings.ClearAllBoxesConfirm))
            {
                return;
            }
        }

        IsBusy = true;
        StatusText = Strings.ClearAllBoxesTitle;
        try
        {
            // SQLite's async API can execute synchronously. Cascading deletes must
            // not block painting/input on the dispatcher, especially for large boxes.
            await Task.Run(_stash.ClearAllGroupsAsync);
            await LoadGroupsAsync();
            _dialogs.ShowInfo(Strings.ClearAllBoxesTitle, Strings.ClearAllBoxesDone);
        }
        finally
        {
            IsBusy = false;
            StatusText = Strings.StatusReady;
        }
    }

    [RelayCommand]
    private async Task ClearCurrentBoxAsync()
    {
        if (SelectedGroup is null || HasNoItems) return;
        var clearedGroupName = SelectedGroup.DisplayName;
        var snapshot = await CaptureSelectionAsync();
        if (snapshot is null || !_dialogs.Confirm(Strings.ClearBoxButton, Strings.Format(Strings.ClearBoxConfirm, clearedGroupName)))
            return;

        await RemoveDeliveredSnapshotsAsync(snapshot.Items);
        _dialogs.ShowInfo(Strings.ClearBoxButton, Strings.Format(Strings.ClearBoxDone, clearedGroupName));
    }

    /// <summary>清空当前暂存区中的所有文件（不弹模态确认，直接生效）。</summary>
    [RelayCommand]
    public async Task ClearAllDirectAsync()
    {
        if (HasNoItems) return;
        if (await CaptureSelectionAsync() is { } snapshot)
            await RemoveDeliveredSnapshotsAsync(snapshot.Items);
    }

    [RelayCommand]
    private async Task RemoveItemDirectAsync(ItemViewModel? item)
    {
        if (item is null)
        {
            return;
        }

        await _stash.RemoveItemsAsync([item.Id]);

        if (SelectedGroup is not null)
        {
            await LoadGroupsAsync();
        }
    }

    public async Task RemoveDeliveredSnapshotsAsync(IReadOnlyList<StashItem> snapshots)
    {
        if (snapshots.Count == 0) return;
        await _addLock.WaitAsync();
        try
        {
            await _stash.RemoveDeliveredSnapshotsAsync(snapshots);
            await LoadGroupsAsync();
        }
        finally { _addLock.Release(); }
    }

    [RelayCommand]
    private Task AddItemsAsync() => AddPathsAsync(_dialogs.PickStashPaths());

    /// <summary>拖入 / 粘贴进来的路径。</summary>
    [RelayCommand]
    public async Task AddPathsAsync(IReadOnlyList<string>? paths)
    {
        if (paths is null || paths.Count == 0)
        {
            return;
        }

        if (SelectedGroup is null)
        {
            _dialogs.ShowWarning(Strings.NoGroupTitle, Strings.NoGroupHint);
            return;
        }

        await AddPathsToGroupAsync(SelectedGroup.Id, paths);
    }

    public async Task AddPathsToGroupAsync(string groupId, IReadOnlyList<string> paths)
    {
        if (paths.Count == 0) return;
        await _addLock.WaitAsync();
        IsBusy = true;
        StatusText = Strings.Format(Strings.StatusAdding, 0, paths.Count);

        // 几 GB 的文件要加好一会儿，得给用户一个中止的办法
        var cancellation = BeginOperation();

        try
        {
            var progress = new Progress<ProgressInfo>(info =>
            {
                StatusText = Strings.Format(Strings.StatusAdding, info.Done, info.Total)
                    + Environment.NewLine
                    + info.CurrentPath;

                ReportProgress(info);
            });

            var result = await _stash.AddAsync(groupId, paths, progress, cancellation);

            await LoadGroupsAsync();

            ReportAddResult(result);
        }
        catch (OperationCanceledException)
        {
            await LoadGroupsAsync();
            StatusText = Strings.StatusAddAborted;
        }
        finally
        {
            var cancelled = _currentOperation?.IsCancellationRequested == true;
            EndOperation();
            IsBusy = false;
            ClearProgress();
            StatusText = cancelled ? Strings.StatusAddAborted : Strings.StatusReady;
            _addLock.Release();
        }
    }

    /// <summary>中止当前正在跑的长任务（加入暂存 / 写回）。</summary>
    [RelayCommand]
    private void CancelCurrentOperation()
    {
        var operation = _currentOperation;
        if (operation is null) return;
        // Publish the pending state before cancellation can resume and finish the task.
        StatusText = Strings.StatusAborting;
        operation.Cancel();
    }

    /// <summary>挂上一个可中止的长任务，并把它的令牌交给调用方。</summary>
    private CancellationToken BeginOperation()
    {
        _currentOperation = new CancellationTokenSource();
        OnPropertyChanged(nameof(CanAbort));
        return _currentOperation.Token;
    }

    /// <summary>长任务结束：释放令牌并收起中止入口。</summary>
    private void EndOperation()
    {
        _currentOperation?.Dispose();
        _currentOperation = null;
        OnPropertyChanged(nameof(CanAbort));
    }

    private void ReportAddResult(AddResult result)
    {
        var messages = new List<string>();

        if (result.Added.Count > 0)
        {
            messages.Add(Strings.Format(Strings.ToastAdded, result.Added.Count));
        }

        if (result.Duplicates.Count > 0)
        {
            messages.Add(Strings.Format(Strings.ToastDuplicates, result.Duplicates.Count));
        }

        if (result.Failed.Count > 0)
        {
            messages.Add(Strings.Format(Strings.ToastFailedPaths, result.Failed.Count));
        }

        if (result.Warnings.Count > 0)
        {
            messages.Add(Strings.Format(Strings.ToastWarnings, result.Warnings.Count));
        }

        // 回执用 toast，不用模态框：模态框会打断用户，还会占住主线程的模态循环
        // （后台会话里更是直接把进程吊住）
        if (messages.Count > 0)
        {
            _dialogs.ShowToast(Strings.AddToStashTitle, string.Join(Strings.ClauseSeparator, messages));
        }

        // 跳过的内容要看得见（哪个文件、为什么），这才是值得打断的事
        if (result.Warnings.Count > 0)
        {
            _dialogs.ShowWarning(Strings.SkippedTitle, string.Join(Environment.NewLine, result.Warnings.Take(20)));
        }
    }

    [RelayCommand]
    public async Task RefreshAsync()
    {
        IsBusy = true;
        StatusText = Strings.StatusRefreshing;

        try
        {
            await LoadGroupsAsync();

            StatusText = Strings.StatusReady;
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task RefreshSnapshotAsync()
    {
        if (SelectedItem is null)
        {
            return;
        }

        IsBusy = true;
        StatusText = Strings.StatusRefreshing;

        try
        {
            await _stash.RefreshSnapshotAsync([SelectedItem.Id], null, CancellationToken.None);

            if (SelectedGroup is not null)
            {
                await LoadGroupsAsync();
            }

            StatusText = Strings.StatusSnapshotRefreshed;
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task SetRootAsync()
    {
        if (SelectedItem is null)
        {
            return;
        }

        var root = _dialogs.PickSetRoot(SelectedItem.SourcePath);

        if (root is null)
        {
            return;
        }

        try
        {
            await _stash.SetRootAsync([SelectedItem.Id], root);

            if (SelectedGroup is not null)
            {
                await LoadGroupsAsync();
            }

            StatusText = Strings.StatusRootUpdated;
        }
        catch (ArgumentException ex)
        {
            _dialogs.ShowWarning(Strings.SetRootFailedTitle, ex.Message);
        }
    }

    [RelayCommand]
    private async Task RemoveAsync()
    {
        if (SelectedItem is null)
        {
            return;
        }

        if (!_dialogs.Confirm(Strings.DeleteItemTitle, Strings.Format(Strings.DeleteItemConfirm, SelectedItem.DisplayName)))
        {
            return;
        }

        await _stash.RemoveItemsAsync([SelectedItem.Id]);

        if (SelectedGroup is not null)
        {
            await LoadGroupsAsync();
        }
    }

    [RelayCommand]
    private async Task MoveToGroupAsync()
    {
        if (SelectedItem is null)
        {
            return;
        }

        var options = Groups
            .Select(group => (group.Id, group.DisplayName))
            .Where(pair => pair.Id != SelectedGroup?.Id)
            .ToList();

        if (options.Count == 0)
        {
            _dialogs.ShowWarning(Strings.MoveToGroupTitle, Strings.NoOtherGroupHint);
            return;
        }

        var target = _dialogs.PickGroup(options, SelectedGroup?.Id ?? string.Empty);

        if (target is null)
        {
            return;
        }

        await _stash.MoveItemsAsync([SelectedItem.Id], target);

        await LoadGroupsAsync();
    }

    [RelayCommand]
    private void OpenSourceLocation(ItemViewModel? target = null)
    {
        var item = target ?? SelectedItem;
        if (item is null)
        {
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = "explorer.exe",
                Arguments = $"/select,\"{item.SourcePath}\"",
                UseShellExecute = true,
            });
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            _dialogs.ShowWarning(Strings.OpenSourceFailedTitle, ex.Message);
        }
    }

    [RelayCommand]
    private void CopySourcePath(ItemViewModel? target = null)
    {
        var item = target ?? SelectedItem;
        if (item is null)
        {
            return;
        }

        try
        {
            Clipboard.SetText(item.SourcePath);
            StatusText = Strings.StatusSourcePathCopied;
        }
        catch (System.Runtime.InteropServices.COMException)
        {
            _dialogs.ShowWarning(Strings.CopyFailedTitle, Strings.ClipboardBusy);
        }
    }

    /// <summary>剪贴板与拖拽媒体文本暂存目录。</summary>
    public string ClipboardDirectory => _paths.ClipboardDirectory;

    [RelayCommand]
    private void Paste()
    {
        var paths = _dialogs.GetClipboardPaths();

        if (paths is not null && paths.Count > 0)
        {
            AddPathsCommand.Execute(paths);
            return;
        }


    }

    // ---- 拖出与剪贴板（M4） ----

    public async Task<IReadOnlyList<string>> MaterializeForDragAsync(IReadOnlyList<StashItem> items) =>
        (await PrepareDragAsync(items)).Paths;

    internal async Task<(IReadOnlyList<StashItem> Items, IReadOnlyList<string> Paths)> PrepareDragAsync(
        IReadOnlyList<StashItem>? requested = null)
    {
        if (requested is { Count: 0 }) return ([], []);
        var snapshot = await CaptureSelectionAsync(requested);
        if (snapshot is null || snapshot.Items.Count == 0) return ([], []);

        IsBusy = true;
        StatusText = Strings.StatusPreparingExport;

        try
        {
            return (snapshot.Items, await _dragExport.MaterializeAsync(snapshot, CancellationToken.None));
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>右键"复制"：物化后放进剪贴板，资源管理器里 Ctrl+V 就能粘贴。</summary>
    [RelayCommand]
    private async Task CopyToClipboardAsync()
    {
        if (SelectedItem is null)
        {
            return;
        }

        try
        {
            var paths = await MaterializeForDragAsync([SelectedItem.Item]);

            if (paths.Count == 0)
            {
                return;
            }

            _dialogs.SetClipboardPaths(paths);
            StatusText = Strings.Format(Strings.StatusCopiedToClipboard, paths.Count);
        }
        catch (InvalidOperationException ex)
        {
            _dialogs.ShowWarning(Strings.CopyFailedTitle, ex.Message);
        }
    }

    /// <summary>
    /// 拖出完成后记一条历史（TargetMode=DragExport）。
    /// </summary>
    /// <remarks>
    /// 拖出没有"写到目标"这一步（是资源管理器那边接手的），所以这条历史无法撤销，仅作记录。
    /// </remarks>
    public async Task RecordDragExportAsync(IReadOnlyList<string> paths, DragDropEffects effect)
    {
        if (effect == DragDropEffects.None || paths.Count == 0) return;
        var operation = new Operation
        {
            Id = Guid.NewGuid().ToString("N"),
            StartedAt = DateTimeOffset.UtcNow,
            FinishedAt = DateTimeOffset.UtcNow,
            TargetMode = TargetMode.DragExport,
            TargetDescription = Strings.Format(Strings.DragExportTarget, paths.Count),
            Status = OperationStatus.Succeeded,
        };

        await _operations.AddAsync(operation, CancellationToken.None);
    }

    // ---- 应用 ----

    /// <summary>应用到原位置（小搁架、托盘菜单、--apply-original 都走这里）。</summary>
    [RelayCommand]
    public async Task ApplyOriginalAsync(ItemViewModel? singleItem = null)
    {
        TargetMode = TargetMode.OriginalLocation;
        await WriteAsync(preview: false, singleItem);
    }

    /// <summary>应用到指定目录（--apply-here）。</summary>
    public async Task ApplyHereAsync(string directory)
    {
        TargetMode = TargetMode.SpecifiedPath;
        TargetPath = directory;
        await PreviewAsync();
    }

    /// <summary>切到某个组（--group）。</summary>
    public async Task<string> SelectGroupAsync(string groupName)
    {
        var groups = await _groups.GetAllAsync(CancellationToken.None);
        var group = groups.FirstOrDefault(candidate =>
            string.Equals(candidate.Name, groupName, StringComparison.OrdinalIgnoreCase))
            ?? await _stash.CreateGroupAsync(groupName);
        await LoadGroupsAsync(group.Id);
        return group.Id;
    }

    /// <summary>打开主窗口（托盘 / 快捷键用）。</summary>
    public void ShowMainWindow()
    {
        var window = OwnWindow;

        if (window is null)
        {
            return;
        }

        if (!window.IsVisible)
        {
            window.Show();
        }

        WindowEffects.BringToFront(window);
    }

    private Window? OwnWindow => Application.Current?.Windows.OfType<MainWindow>()
        .FirstOrDefault(window => ReferenceEquals(window.ViewModel, this));

    /// <summary>Creates a separately persisted transit shelf without a naming dialog.</summary>
    public async Task CreateShelfAsync()
    {
        _isIndependentShelf = true;
        await InitializeAsync();
        var name = $"{Strings.CompactTitle} · {DateTime.Now:MM-dd HH:mm:ss}";
        var group = _lifetime is null ? await _stash.CreateGroupAsync(name, StashGroupKind.Temporary)
            : await _lifetime.CreateTemporaryAsync(this, name);
        IsCompact = true;
        await LoadGroupsAsync(group.Id);
    }

    public event Action? NewShelfRequested;

    [RelayCommand]
    private void NewShelf() => NewShelfRequested?.Invoke();

    [RelayCommand]
    private async Task RestoreToFolderAsync()
    {
        var folder = _dialogs.PickFolder();
        if (folder is not null) await ApplyHereAsync(folder);
    }

    [RelayCommand]
    private async Task RestoreToRootAsync()
    {
        var folder = _dialogs.PickFolder();
        if (folder is null) return;
        TargetMode = TargetMode.AnotherRoot;
        TargetPath = folder;
        await PreviewAsync();
    }

    /// <summary>当前目标描述。</summary>
    public TargetSpec BuildTargetSpec() => new(
        TargetMode,
        TargetPath,
        Structure,
        StripLeadingSegments);

    private async Task<StashSnapshot?> CaptureSelectionAsync(IReadOnlyList<StashItem>? requested = null)
    {
        if (SelectedGroup is not { } group) return null;
        var ids = requested?.Select(item => item.Id).ToArray();
        var snapshot = await _items.CaptureAsync(group.Id, group.Summary.Revision, CancellationToken.None, ids);
        if (snapshot is not null)
        {
            if (requested is null) return snapshot;
            var current = snapshot.Items.ToDictionary(item => item.Id);
            if (requested.All(item => current.TryGetValue(item.Id, out var row) &&
                row.GroupId == item.GroupId && row.SnapshotAt == item.SnapshotAt && row.RootPath == item.RootPath))
                return snapshot with { Items = requested.Select(item => current[item.Id]).ToArray() };
        }

        await LoadGroupsAsync();
        if (!App.InSmoke) _dialogs.ShowWarning(Strings.AppName, Strings.ShelfChanged);
        return null;
    }

    [RelayCommand(CanExecute = nameof(CanWrite))]
    private Task PreviewAsync() => WriteAsync(preview: true);

    [RelayCommand(CanExecute = nameof(CanWrite))]
    private Task ApplyAsync() => WriteAsync(preview: false);

    private async Task WriteAsync(bool preview, ItemViewModel? singleItem = null)
    {
        var consume = IsCompact;
        var snapshot = await CaptureSelectionAsync(singleItem is null ? null : [singleItem.Item]);
        if (snapshot is null) return;
        var items = snapshot.Items;
        if (items.Count == 0)
        {
            _dialogs.ShowInfo(Strings.NothingToWriteTitle, Strings.NothingToWriteHint);
            return;
        }

        RememberTargetPath();
        var plan = await _planner.BuildPlanAsync(
            snapshot, BuildTargetSpec(), ConflictPolicy, CancellationToken.None, _settings.Current.SkipIdentical);
        var needsPreview = preview || ConflictPolicy == ConflictPolicy.Ask
            || plan.Entries.Any(entry => entry.State == PlannedState.Overwrite);

        if (needsPreview)
        {
            var dialog = new PreviewDialog(plan, _executor, _blobStore, _settings);
            var owner = Application.Current?.Windows.OfType<Window>().FirstOrDefault(window => window.IsActive);

            if (owner is not null)
            {
                dialog.Owner = owner;
            }

            if (dialog.ShowDialog() == true && dialog.Result is not null)
            {
                await ShowResultAsync(dialog.Result, items, consume);
            }

            return;
        }

        IsBusy = true;
        var cancellation = BeginOperation();

        try
        {
            var progress = new Progress<ProgressInfo>(info =>
            {
                StatusText = Strings.Format(Strings.StatusWriting, info.Done, info.Total);
                ReportProgress(info);
            });

            var operation = await _executor.ExecuteAsync(plan, progress, cancellation);

            if (operation.Status == OperationStatus.Cancelled)
            {
                StatusText = Strings.PreviewAborted;
            }

            await ShowResultAsync(operation, items, consume);
        }
        catch (OperationCanceledException)
        {
            // 和预览框里的中止同一套语义：已经写下去的文件留在原地，回执里仍可撤销。
            StatusText = Strings.PreviewAborted;
        }
        finally
        {
            EndOperation();
            IsBusy = false;
            ClearProgress();
        }
    }

    /// <summary>撤销上一次写入。</summary>
    [RelayCommand]
    private async Task UndoLastAsync()
    {
        var operations = await _operations.GetAllAsync(CancellationToken.None);

        // 拖出那一条虽然状态是"成功"，但它没有写入条目，撤销它没有意义
        var last = operations.FirstOrDefault(operation =>
            operation.TargetMode != TargetMode.DragExport
            && operation.Status is OperationStatus.Succeeded or OperationStatus.PartiallyFailed or OperationStatus.Cancelled);

        if (last is null)
        {
            _dialogs.ShowInfo(Strings.NothingToUndoTitle, Strings.NothingToUndoMessage);
            return;
        }

        var result = await _executor.UndoAsync(last.Id, CancellationToken.None);

        var message = Strings.Format(Strings.UndoDoneMessage, result.Restored, result.Deleted);

        if (result.HasIssues)
        {
            message += Environment.NewLine + string.Join(Environment.NewLine, result.Messages.Take(10));
        }

        _dialogs.ShowInfo(Strings.UndoButton, message);
    }

    /// <summary>The current transit queue is drained; the owning compact window can dismiss.</summary>
    public event Action? RestoreSucceeded;

    private async Task ShowResultAsync(Operation operation, IReadOnlyList<StashItem> targets, bool consume)
    {
        var originalGroupId = targets.FirstOrDefault()?.GroupId;
        var selectedAtCompletion = SelectedGroup?.Id;
        var entries = await _operationEntries.GetByOperationAsync(operation.Id, CancellationToken.None);
        if (consume && operation.Status == OperationStatus.Succeeded)
            await RemoveDeliveredSnapshotsAsync(targets.Where(item => operation.DeliveredItemIds.Contains(item.Id)).ToArray());

        if (!App.InSmoke && Application.Current?.Dispatcher.CheckAccess() == true)
        {
            var toast = new ResultToast(operation, entries);
            toast.UndoRequested += async () => await _executor.UndoAsync(operation.Id, CancellationToken.None);
            toast.Show();
        }
        if (consume && operation.Status == OperationStatus.Succeeded && originalGroupId is not null
            && selectedAtCompletion == originalGroupId
            && (await _items.GetByGroupAsync(originalGroupId, CancellationToken.None)).Count == 0)
            RestoreSucceeded?.Invoke();
    }

    public Task RefreshAfterGroupCleanupAsync() => LoadGroupsAsync(preserveUnchanged: true);

    private async Task LoadGroupsAsync(string? preferredGroupId = null, bool preserveUnchanged = false)
    {
        var version = ++_groupLoadVersion;
        var selectedAtStart = SelectedGroup;
        var rows = await _items.GetSummariesAsync(CancellationToken.None);
        if (version != _groupLoadVersion) return;

        var previous = SelectedGroup;
        var revision = previous?.Summary.Revision;
        var selectedId = ReferenceEquals(previous, selectedAtStart) ? preferredGroupId ?? previous?.Id : previous?.Id;
        // Keep the ListBox selection and its containers when only counts changed.
        var rebuild = Groups.Count != rows.Count || rows.Where((row, i) =>
            row.Group.Id != Groups[i].Id || row.Group.Name != Groups[i].DisplayName ||
            row.Group.Kind != Groups[i].Group.Kind || row.Group.UpdatedAt != Groups[i].Group.UpdatedAt).Any();
        IsRebuildingGroups = true;
        try
        {
            if (rebuild)
            {
                Groups.Clear();
                foreach (var (group, summary) in rows) Groups.Add(new GroupViewModel(group, summary));
            }
            else
            {
                for (var i = 0; i < rows.Count; i++) Groups[i].UpdateSummary(rows[i].Summary);
            }

            SelectedGroup = Groups.FirstOrDefault(group => group.Id == selectedId)
                ?? Groups.FirstOrDefault(group => group.Group.Kind == StashGroupKind.Default)
                ?? Groups.FirstOrDefault();
        }
        finally { IsRebuildingGroups = false; }
        if (rebuild || previous != SelectedGroup) OnPropertyChanged(nameof(SelectedGroup));
        RememberSelectedGroup();
        SyncGroupSelection();
        if (previous?.Id != SelectedGroup?.Id) SearchQuery = string.Empty;
        else if (preserveUnchanged && revision == SelectedGroup?.Summary.Revision) return;
        await LoadItemsAsync(SelectedGroup);
    }

    /// <summary>同步收纳格的选中态（抽屉标签被拉出来的那一个）。</summary>
    private void SyncGroupSelection()
    {
        foreach (var group in Groups)
        {
            group.IsSelected = group.Id == SelectedGroup?.Id;
        }
    }

    private async Task LoadItemsAsync(GroupViewModel? group)
    {
        var version = ++_itemLoadVersion;
        CancelSourceStatus();
        StashSnapshot? snapshot = null;
        if (!IsCompact && group is not null)
        {
            try
            {
                snapshot = await _items.CaptureAsync(group.Id, null, CancellationToken.None);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (version == _itemLoadVersion) StatusText = Strings.Format(Strings.StatusLoadFailed, ex.Message);
            }
        }
        if (version != _itemLoadVersion || SelectedGroup?.Id != group?.Id) return;

        if (snapshot is not null || Items.Count != 0)
        {
            SelectedItem = null;
            Items = snapshot is null ? [] : snapshot.Items.Select(item =>
            {
                var row = new ItemViewModel(item);
                foreach (var entry in snapshot.Entries[item.Id])
                    row.Children.Add(new EntryViewModel(entry, item.RelativePath));
                return row;
            }).ToArray();
            RebuildWorkbenchRows();
            UpdateDestinationPreview();
        }

        OnPropertyChanged(nameof(StatusSummary));
        OnPropertyChanged(nameof(DragAllBadgeText));
        OnPropertyChanged(nameof(ShelfFileName));
        OnPropertyChanged(nameof(ShelfSummary));
        OnPropertyChanged(nameof(FloatingCount));
        OnPropertyChanged(nameof(HasNoItems));
        OnPropertyChanged(nameof(HasSearchNoMatches));
        RaiseWriteCommands();
        RepositoriesChanged?.Invoke(RepositoryCounts.Keys.ToArray());
        if (snapshot is not null && group is not null)
            _ = RefreshSourceStatusAsync(group, snapshot);
    }

    /// <summary>
    /// 算出"会写到哪"，直接显示在目标槽上 —— 这一行不是装饰，它回答最关键的那个问题。
    /// </summary>
    private void UpdateDestinationPreview()
    {
        var first = Items.FirstOrDefault();
        var entry = first?.Children.FirstOrDefault();

        if (first is null || entry is null)
        {
            DestinationPreview = string.Empty;
            return;
        }

        try
        {
            var target = new TargetSpec(TargetMode, TargetPath, Structure, StripLeadingSegments);

            // Before a target root is chosen there is no destination to advertise.
            if (target.Mode != TargetMode.OriginalLocation
                && string.IsNullOrWhiteSpace(PathMapper.ExpandTargetPath(target.TargetPath)))
            {
                DestinationPreview = string.Empty;
            }
            else
            {
                var context = new PathMapper.MappingContext { SingleFile = false };

                DestinationPreview = _mapper.Map(first.Item, entry.Entry, target, context);
            }
        }
        catch (ArgumentException)
        {
            DestinationPreview = string.Empty;
        }

        OnPropertyChanged(nameof(WillWriteCaption));
    }

    /// <summary>台面里一共多少个文件（落点那一行要说清"这只是其中一个"）。</summary>
    public int EntryCount => Items.Sum(item => Math.Max(1, item.Children.Count));

    /// <summary>
    /// 落点预览的抬头。以前不管几个文件都写"将写入"，后面只跟一条路径 ——
    /// 26 个文件的箱看着像只写一个。
    /// </summary>
    public string WillWriteCaption => EntryCount > 1
        ? Strings.Format(Strings.WillWriteMany, EntryCount)
        : Strings.WillWrite;

    /// <summary>源状态是异步算的，别挡住界面。</summary>
    private void CancelSourceStatus()
    {
        _sourceStatusVersion++;
        _sourceStatusCancellation?.Cancel();
    }

    private async Task RefreshSourceStatusAsync(GroupViewModel group, StashSnapshot snapshot)
    {
        CancelSourceStatus();
        var version = _sourceStatusVersion;
        using var cancellation = new CancellationTokenSource();
        _sourceStatusCancellation = cancellation;
        try
        {
            var statuses = await _stash.CheckSourceStatusAsync(snapshot, cancellation.Token);
            if (version != _sourceStatusVersion || SelectedGroup?.Id != group.Id) return;

            var byId = Items.ToDictionary(item => item.Id);
            foreach (var status in statuses)
            {
                if (!byId.TryGetValue(status.ItemId, out var item)) continue;
                item.StatusText = status.State switch
                {
                    ItemSourceState.Unchanged => Strings.SourceUnchanged,
                    ItemSourceState.Modified => Strings.SourceModified,
                    ItemSourceState.Missing => Strings.SourceMissing,
                    _ => string.Empty,
                };

                item.SourceState = status.State;
            }
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            if (version == _sourceStatusVersion)
                StatusText = Strings.Format(Strings.StatusSourceStateFailed, ex.Message);
        }
        finally
        {
            if (ReferenceEquals(_sourceStatusCancellation, cancellation)) _sourceStatusCancellation = null;
        }
    }
}
