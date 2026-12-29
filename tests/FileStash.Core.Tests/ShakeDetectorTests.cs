using System.Windows.Threading;
using FileStash.App.Controls;

namespace FileStash.Core.Tests;

public sealed class ShakeDetectorTests
{
    [Theory]
    [InlineData(0, 100, 0, 0, 80, 10, 90)] // Adjust a selection twice.
    [InlineData(0, 80, 0, 0, 18, -2, 18, -2, 18)]
    [InlineData(0, 100, 100, 0, 30, 0, 30, 0)] // Select across lines while dragging down.
    [InlineData(0, 300, 0, 0, 40, 0, 40, 0)]
    [InlineData(1, 120, 2, 0, 28, 0, 28, 0)]
    [InlineData(1, 100, 0, 0, -40, -10, -40, -10)]
    [InlineData(1, 60, 0, 0, 15, 30, 45, 30, 15, 30, 45, 30, 15)]
    public void DragTrajectory(int expected, int stepMs, int drift, params int[] positions)
    {
        foreach (var vertical in new[] { false, true })
        {
            var dispatcher = Dispatcher.CurrentDispatcher;
            using var detector = new ShakeDetector(dispatcher);
            var summons = 0;
            detector.ShakeDetected += () => summons++;
            for (var i = 0; i < positions.Length; i++)
            {
                var x = positions[i];
                var y = i * drift;
                detector.CheckShake(vertical ? y : x, vertical ? x : y, 1000 + i * stepMs);
            }
            dispatcher.Invoke(() => { }, DispatcherPriority.Background, TestContext.Current.CancellationToken);
            Assert.Equal(expected, summons);
        }
    }
}
