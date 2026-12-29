using System.Reflection;
using System.Windows;
using System.Windows.Shell;
using FileStash.App.Views;

namespace FileStash.Core.Tests;

public sealed class WindowEffectsTests
{
    [Fact]
    public void PlaceNearCursor_WhenWindowExceedsWorkArea_DoesNotThrow()
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            var window = new Window { Width = 30000, Height = 30000 };
            try
            {
                var effects = typeof(MainWindow).Assembly.GetType("FileStash.App.Controls.WindowEffects")!;
                var place = effects.GetMethod("PlaceNearCursor", BindingFlags.Public | BindingFlags.Static)!;
                place.Invoke(null, [window, 16d]);
                Assert.True(double.IsFinite(window.Left));
                Assert.True(double.IsFinite(window.Top));
            }
            catch (Exception ex)
            {
                failure = ex;
            }
            finally
            {
                window.Close();
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(10)), "Window placement timed out");
        Assert.Null(failure);
    }

    [Fact]
    public void SetShelfChrome_UsesNativeRoundingWithoutDoubleCornerRadius()
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            var window = new Window
            {
                Width = 220,
                Height = 220,
                Left = -32000,
                Top = -32000,
                ShowActivated = false,
            };
            var chrome = new WindowChrome
            {
                CaptionHeight = 44,
                CornerRadius = new CornerRadius(12),
                GlassFrameThickness = new Thickness(0),
                ResizeBorderThickness = new Thickness(6),
                UseAeroCaptionButtons = false,
            };
            WindowChrome.SetWindowChrome(window, chrome);

            try
            {
                var effects = typeof(MainWindow).Assembly.GetType("FileStash.App.Controls.WindowEffects")!;
                var setShelfChrome = effects.GetMethod("SetShelfChrome", BindingFlags.Public | BindingFlags.Static)!;

                var beforeHandle = (bool)setShelfChrome.Invoke(null, [window, true])!;
                Assert.False(beforeHandle);
                Assert.Equal(36, chrome.CaptionHeight);
                Assert.Equal(new Thickness(1), chrome.GlassFrameThickness);
                Assert.Equal(new CornerRadius(0), chrome.CornerRadius);

                window.Show();

                var compactNative = (bool)setShelfChrome.Invoke(null, [window, true])!;
                Assert.Equal(36, chrome.CaptionHeight);
                Assert.Equal(new Thickness(1), chrome.GlassFrameThickness);
                Assert.Equal(new CornerRadius(0), chrome.CornerRadius);
                if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000))
                {
                    Assert.True(compactNative);
                }

                var expandedNative = (bool)setShelfChrome.Invoke(null, [window, false])!;
                Assert.False(expandedNative);
                Assert.Equal(44, chrome.CaptionHeight);
                Assert.Equal(new Thickness(0), chrome.GlassFrameThickness);
                Assert.Equal(new CornerRadius(0), chrome.CornerRadius);
            }
            catch (Exception ex)
            {
                failure = ex;
            }
            finally
            {
                window.Close();
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(10)), "SetShelfChrome test timed out");
        Assert.Null(failure);
    }

    [Theory]
    [InlineData(1032, 480)]
    [InlineData(464, 432)]
    [InlineData(150, 180)]
    public void ComputeCompactMaxHeight_CapsByCompactLimitAndWorkArea(double workAreaHeight, double expected)
    {
        var method = typeof(MainWindow).GetMethod(
            "ComputeCompactMaxHeight",
            BindingFlags.NonPublic | BindingFlags.Static)!;
        var actual = (double)method.Invoke(null, [workAreaHeight])!;
        Assert.Equal(expected, actual);
    }
}
