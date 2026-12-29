using FileStash.App;
using FileStash.App.Services;
using FileStash.App.ViewModels;
using FileStash.App.Resources;
using FileStash.Core.Models;
using FileStash.Core.Services;
using FileStash.Infrastructure.Data;
using FileStash.Infrastructure.Native;
using FileStash.Infrastructure.Services;

namespace FileStash.Core.Tests;

/// <summary>Regression checks for the workbench target panel wiring.</summary>
public sealed class TargetPanelTests : IAsyncLifetime
{
    private readonly TempWorkspace _workspace = new();
    private readonly RecordingDialogService _dialogs = new();

    private MainViewModel _viewModel = null!;

    public async ValueTask InitializeAsync()
    {
        var paths = _workspace.Paths;
        var factory = _workspace.ConnectionFactory;

        await new DatabaseMigrator(factory).MigrateAsync(TestContext.Current.CancellationToken);

        var groups = new StashGroupRepository(factory);
        var items = new StashItemRepository(factory);
        var entries = new StashEntryRepository(factory);
        var operations = new OperationRepository(factory);
        var operationEntries = new OperationEntryRepository(factory);

        var blobStore = new BlobStore(paths, TimeSpan.Zero);
        var settings = new SettingsService(paths);
        settings.Load();
        settings.Current.DefaultConflictPolicy = ConflictPolicy.Skip;

        var git = new GitService();

        _viewModel = new MainViewModel(
            new StashService(groups, items, entries, blobStore, git, settings),
            groups,
            items,
            new ApplyPlanner(entries, git),
            new ApplyExecutor(blobStore, operations, operationEntries, new AtomicFileWriter(), new RestartManagerLockInspector(), settings),
            blobStore,
            settings,
            new DragExportService(entries, blobStore, paths),
            operations,
            operationEntries,
            _dialogs,
            paths) { IsCompact = false };
    }

    public ValueTask DisposeAsync()
    {
        _workspace.Dispose();
        return ValueTask.CompletedTask;
    }

    [Fact]
    public async Task DestinationPreviewFollowsTargetSelection()
    {
        await _viewModel.InitializeAsync();
        var source = _workspace.CreateFile("inbox/note.txt", "content");
        await _viewModel.AddPathsAsync([source]);

        Assert.Equal(Path.GetFullPath(source), _viewModel.DestinationPreview);
        Assert.Equal("note.txt", _viewModel.DestinationFileName);
        Assert.Equal(Path.Combine(_workspace.Root, "inbox"), _viewModel.DestinationDirectory);

        var destination = Path.Combine(_workspace.Root, "destination");
        _viewModel.TargetMode = TargetMode.SpecifiedPath;
        Assert.Empty(_viewModel.DestinationFileName);
        Assert.Empty(_viewModel.DestinationDirectory);

        _viewModel.TargetPath = destination;
        Assert.Equal(Path.Combine(destination, "note.txt"), _viewModel.DestinationPreview);
        Assert.Equal("note.txt", _viewModel.DestinationFileName);
        Assert.Equal(destination, _viewModel.DestinationDirectory);
    }

    [Fact]
    public async Task WorkbenchConflictPolicyStartsFromSavedDefault()
    {
        await _viewModel.InitializeAsync();

        Assert.Equal(ConflictPolicy.Skip, _viewModel.ConflictPolicy);
    }

    [Fact]
    public async Task DestinationHintExplainsMissingTargetFolderWhenItemsExist()
    {
        await _viewModel.InitializeAsync();
        var source = _workspace.CreateFile("inbox/note.txt", "content");
        await _viewModel.AddPathsAsync([source]);

        Assert.True(_viewModel.HasDestination);

        // Choosing "specified path" without picking a folder must not claim there is nothing to write.
        _viewModel.TargetMode = TargetMode.SpecifiedPath;

        Assert.False(_viewModel.HasDestination);
        Assert.Equal(Strings.TargetFolderHint, _viewModel.DestinationHint);

        await _viewModel.ClearAllDirectAsync();

        Assert.Equal(Strings.NothingToWrite, _viewModel.DestinationHint);
    }
}
