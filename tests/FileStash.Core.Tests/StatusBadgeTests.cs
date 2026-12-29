using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using FileStash.App.ViewModels;

namespace FileStash.Core.Tests;

[Collection(nameof(WpfWindowHost))]
public sealed class StatusBadgeTests(WpfWindowHost host)
{
    [Fact]
    public void ExistingStatusBadgesFollowThemeChanges()
    {
        host.Dispatcher.Invoke(() =>
        {
            var app = Application.Current;
            var dictionaries = app.Resources.MergedDictionaries;
            var dark = new ResourceDictionary
            {
                Source = new Uri("/StashBay;component/Resources/Themes/Dark.xaml", UriKind.Relative),
            };
            foreach (var (tone, background, foreground) in new[]
            {
                (BadgeTone.Neutral, "Brush.SurfaceSunken", "Brush.TextSecondary"),
                (BadgeTone.Success, "Brush.SuccessSoft", "Brush.Success"),
                (BadgeTone.Warning, "Brush.WarningSoft", "Brush.Warning"),
                (BadgeTone.Danger, "Brush.DangerSoft", "Brush.Danger"),
            })
            {
                var caption = new TextBlock { Text = tone.ToString() };
                var badge = new Border
                {
                    Style = (Style)app.FindResource("StatusBadge"),
                    Tag = tone,
                    Child = caption,
                };
                var window = new Window { Content = badge };
                try
                {
                    var lightBackground = Assert.IsType<SolidColorBrush>(badge.Background).Color;
                    var lightForeground = Assert.IsType<SolidColorBrush>(caption.Foreground).Color;
                    Assert.Equal(((SolidColorBrush)app.FindResource(background)).Color, lightBackground);
                    Assert.Equal(((SolidColorBrush)app.FindResource(foreground)).Color, lightForeground);

                    dictionaries.Insert(1, dark);
                    Assert.Equal(((SolidColorBrush)dark[background]).Color,
                        Assert.IsType<SolidColorBrush>(badge.Background).Color);
                    Assert.Equal(((SolidColorBrush)dark[foreground]).Color,
                        Assert.IsType<SolidColorBrush>(caption.Foreground).Color);
                    Assert.NotEqual(lightBackground, ((SolidColorBrush)badge.Background).Color);
                    Assert.NotEqual(lightForeground, ((SolidColorBrush)caption.Foreground).Color);
                }
                finally
                {
                    dictionaries.Remove(dark);
                    window.Close();
                }
            }
        });
    }
}
