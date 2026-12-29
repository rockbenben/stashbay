using System.IO;
using System.Windows;
using FileStash.App.Views.Dialogs;

namespace FileStash.Core.Tests;

[Collection(nameof(WpfWindowHost))]
public sealed class StashPickerDialogTests(WpfWindowHost host)
{
    [Fact]
    public async Task SlowInitialReadMustNotReplaceUsersNewAddress()
    {
        var timeout = TimeSpan.FromSeconds(10);
        var cancellation = TestContext.Current.CancellationToken;
        using var fixture = new TempWorkspace();
        string initial = Path.Combine(fixture.Root, "initial");
        string target = Path.Combine(fixture.Root, "target");
        Directory.CreateDirectory(initial);
        Directory.CreateDirectory(target);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var laterStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var releaseInitial = new ManualResetEventSlim();
        using var releaseLater = new ManualResetEventSlim();
        int driveReads = 0;
        StashPickerDialog? window = null;
        try
        {
            await host.Dispatcher.InvokeAsync(() =>
            {
                window = new StashPickerDialog(initial, (folder, _) =>
                {
                    // A slow network enumeration can finish after cancellation; it must
                    // never hand the initial fallback control of the newer request.
                    if (folder == initial)
                    {
                        started.TrySetResult();
                        if (!releaseInitial.Wait(timeout)) throw new IOException("Initial read timed out.");
                        throw new IOException("Initial directory unavailable.");
                    }
                    if (folder == target)
                    {
                        laterStarted.TrySetResult();
                        if (!releaseLater.Wait(timeout)) throw new IOException("Target read timed out.");
                        return [];
                    }
                    Interlocked.Increment(ref driveReads);
                    return [];
                })
                {
                    ShowActivated = false, Left = -32000, Top = -32000,
                    WindowStartupLocation = WindowStartupLocation.Manual
                };
                window.Show();
            }).Task.WaitAsync(timeout, cancellation);
            await started.Task.WaitAsync(timeout, cancellation);
            Task newer = await host.Dispatcher.InvokeAsync(() => window!.NavigateAsync(target)).Task.WaitAsync(timeout, cancellation);
            await laterStarted.Task.WaitAsync(timeout, cancellation);
            releaseInitial.Set();
            // Keep the newer request waiting until the initial failure and its callback finish.
            await window!.InitialNavigation!.WaitAsync(timeout, cancellation);
            releaseLater.Set();
            await newer.WaitAsync(timeout, cancellation);
            await host.Dispatcher.InvokeAsync(() =>
            {
                Assert.Equal(target, window!.CurrentDirectory);
                Assert.Equal(0, driveReads);
            }).Task.WaitAsync(timeout, cancellation);
        }
        finally
        {
            releaseInitial.Set();
            releaseLater.Set();
            await host.Dispatcher.InvokeAsync(() => window?.Close());
        }
    }
}
