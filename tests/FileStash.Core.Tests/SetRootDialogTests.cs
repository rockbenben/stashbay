using System.Windows;
using System.Windows.Controls;
using FileStash.App.Views.Dialogs;

namespace FileStash.Core.Tests;

[Collection(nameof(WpfWindowHost))]
public sealed class SetRootDialogTests(WpfWindowHost host)
{
    [Fact]
    public void RemovingSelectionClearsPendingRootAndDisablesConfirmation() => host.Dispatcher.Invoke(() =>
    {
        var window = new SetRootDialog
        {
            ShowActivated = false, Left = -32000, Top = -32000,
            WindowStartupLocation = WindowStartupLocation.Manual
        };
        try
        {
            window.SetSource(@"C:\Depot\Photos\image.png");
            window.Show();
            window.UpdateLayout();

            var list = (ListBox)window.FindName("AncestorList")!;
            Assert.Equal(FileStash.App.Resources.Strings.SetRootTitle, new System.Windows.Automation.Peers.ListBoxAutomationPeer(list).GetName());
            var confirm = (Button)window.FindName("ConfirmButton")!;
            var preview = (TextBlock)window.FindName("PreviewText")!;
            Assert.Equal(@"C:\Depot\Photos", window.SelectedRoot);
            Assert.True(confirm.IsEnabled);

            list.SelectedIndex = -1;

            Assert.Equal(-1, list.SelectedIndex);
            Assert.Null(window.SelectedRoot);
            Assert.False(confirm.IsEnabled);
            Assert.DoesNotContain("image.png", preview.Text, StringComparison.Ordinal);
        }
        finally
        {
            window.Close();
        }
    });
}

