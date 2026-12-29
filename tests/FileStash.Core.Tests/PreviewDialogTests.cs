using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using FileStash.App.Views;
using FileStash.Core.Models;

namespace FileStash.Core.Tests;

[Collection(nameof(WpfWindowHost))]
public sealed class PreviewDialogTests(WpfWindowHost host)
{
    [Fact]
    public void ClosingDuringWriteMustCancelAndWaitForCompletion() => host.Dispatcher.Invoke(() =>
    {
        using var context = new ApplyTestContext();
        var window = new PreviewDialog(new ApplyPlan
        {
            Target = new TargetSpec(TargetMode.OriginalLocation, null, StructureMode.FullRelative),
            Entries = []
        }, context.Executor, context.BlobStore, context.Settings)
        {
            ShowActivated = false, Left = -32000, Top = -32000,
            WindowStartupLocation = WindowStartupLocation.Manual
        };
        var execution = typeof(PreviewDialog).GetField("_execution", BindingFlags.Instance | BindingFlags.NonPublic)!;
        try
        {
            var closed = false;
            window.Closed += (_, _) => closed = true;
            window.Show();
            using var cancellation = new CancellationTokenSource();
            execution.SetValue(window, cancellation);
            window.Close();
            var closedDuringWrite = closed;
            var cancelled = cancellation.IsCancellationRequested;
            execution.SetValue(window, null);
            window.Close();
            Assert.False(closedDuringWrite);
            Assert.True(cancelled);
            Assert.True(closed);
        }
        finally
        {
            execution.SetValue(window, null);
            window.Close();
        }
    });

    /// <summary>
    /// 没选中行时「对比目标现有内容」静默无反应 —— 按钮应该直接置灰。
    /// </summary>
    [Fact]
    public void CompareButton_ShouldStayDisabledUntilARowIsSelected() => host.Dispatcher.Invoke(() =>
    {
        using var context = new ApplyTestContext();
        var entry = new PlannedEntry
        {
            Source = new StashEntry { Sha256 = new string('a', 64) },
            TargetPath = @"C:	argeta.txt"
        };
        var window = new PreviewDialog(new ApplyPlan
        {
            Target = new TargetSpec(TargetMode.SpecifiedPath, @"C:	arget", StructureMode.FullRelative),
            Entries = [entry]
        }, context.Executor, context.BlobStore, context.Settings)
        {
            ShowActivated = false, Left = -32000, Top = -32000,
            WindowStartupLocation = WindowStartupLocation.Manual
        };
        try
        {
            window.Show();

            var grid = (DataGrid)window.FindName("EntryGrid")!;
            var compare = (Button)window.FindName("CompareButton")!;

            Assert.False(compare.IsEnabled);

            grid.SelectedItem = entry;
            window.Dispatcher.Invoke(() => { }, DispatcherPriority.Background);

            Assert.True(compare.IsEnabled);
        }
        finally
        {
            window.Close();
        }
    });
}
