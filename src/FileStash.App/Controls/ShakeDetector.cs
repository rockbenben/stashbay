using System.Runtime.InteropServices;
using System.Windows.Threading;

namespace FileStash.App.Controls;

/// <summary>
/// 拖拽手势检测器：通过光标晃动（左右或上下快速晃动）呼出小搁架。
/// </summary>
/// <remarks>
/// 保持极致轻量：回调内无堆分配、纯整数运算，耗时远远低于系统钩子超时上限。
/// 仅当启用该选项时挂钩，禁用或退出时立即注销。
/// </remarks>
public sealed class ShakeDetector : IDisposable
{
    private const int WhMouseLl = 14;
    private const int WmMouseMove = 0x0200;
    private const int WmLButtonDown = 0x0201;
    private const int WmLButtonUp = 0x0202;
    private const short VkLButton = 0x01;

    private delegate IntPtr LowLevelMouseProc(int nCode, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetWindowsHookEx(int idHook, LowLevelMouseProc lpfn, IntPtr hMod, uint dwThreadId);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnhookWindowsHookEx(IntPtr hhk);

    [DllImport("user32.dll")]
    private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

    [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)]
    private static extern IntPtr GetModuleHandle(string? lpModuleName);

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int vKey);

    [StructLayout(LayoutKind.Sequential)]
    private struct MsllHookStruct
    {
        public int ptX;
        public int ptY;
        public uint mouseData;
        public uint flags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    private readonly Dispatcher _dispatcher;
    private readonly LowLevelMouseProc _proc;
    private IntPtr _hookId = IntPtr.Zero;
    private bool _enabled;

    private AxisTracker _horizontal;
    private AxisTracker _vertical;
    private long _cooldownUntil;

    private const int MinAmplitude = 24;
    private const int RequiredReversals = 3;
    private const int MaxLegMs = 250;
    private const int CooldownMs = 1200;      // 触发后冷却 1.2 秒

    public event Action? ShakeDetected;

    public ShakeDetector(Dispatcher dispatcher)
    {
        _dispatcher = dispatcher;
        _proc = HookCallback;
    }

    public void SetEnabled(bool enabled)
    {
        if (_enabled == enabled)
        {
            return;
        }

        _enabled = enabled;
        ResetTracking();

        if (_enabled)
        {
            using var curProcess = System.Diagnostics.Process.GetCurrentProcess();
            using var curModule = curProcess.MainModule;
            _hookId = SetWindowsHookEx(WhMouseLl, _proc, GetModuleHandle(curModule?.ModuleName), 0);
        }
        else
        {
            if (_hookId != IntPtr.Zero)
            {
                UnhookWindowsHookEx(_hookId);
                _hookId = IntPtr.Zero;
            }
        }
    }

    private IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0 && (wParam == WmLButtonDown || wParam == WmLButtonUp))
        {
            ResetTracking();
        }
        else if (nCode >= 0 && wParam == WmMouseMove)
        {
            // 只有按住鼠标左键时才做晃动分析。
            if ((GetAsyncKeyState(VkLButton) & 0x8000) != 0)
            {
                var hookStruct = Marshal.PtrToStructure<MsllHookStruct>(lParam);
                CheckShake(hookStruct.ptX, hookStruct.ptY, Environment.TickCount64);
            }
            else
            {
                ResetTracking();
            }
        }

        return CallNextHookEx(_hookId, nCode, wParam, lParam);
    }

    internal void CheckShake(int x, int y, long now)
    {
        if (now < _cooldownUntil)
            return;

        if (_horizontal.Move(x, y, now) || _vertical.Move(y, x, now))
        {
            _cooldownUntil = now + CooldownMs;
            ResetTracking();
            TriggerSummon();
        }
    }

    private struct AxisTracker
    {
        private bool _started;
        private int _peak;
        private int _crossAtPeak;
        private long _peakTime;
        private int _direction;
        private int _reversals;
        private long _lastReversal;

        public bool Move(int position, int cross, long now)
        {
            if (!_started)
            {
                _started = true;
                SetPeak(position, cross, now);
                return false;
            }

            var delta = position - _peak;
            var direction = Math.Sign(delta);
            if (direction == 0)
                return false;

            // 顺向移动持续更新极值，折返距离从实际转折点算起。
            if (direction == _direction)
            {
                SetPeak(position, cross, now);
                return false;
            }

            if (Math.Abs(delta) < MinAmplitude)
                return false;

            // 首程只确定方向。排除沿另一轴长距离拖选时的来回微调。
            var elapsed = now - (_reversals == 0 ? _peakTime : _lastReversal);
            if (_direction == 0 || Math.Abs(cross - _crossAtPeak) > Math.Abs(delta))
                _reversals = 0;
            else if (elapsed <= MaxLegMs)
                _reversals++;
            else
                _reversals = now - _peakTime <= MaxLegMs ? 1 : 0;

            _lastReversal = now;
            _direction = direction;
            SetPeak(position, cross, now);
            return _reversals >= RequiredReversals;
        }

        private void SetPeak(int position, int cross, long now)
        {
            _peak = position;
            _crossAtPeak = cross;
            _peakTime = now;
        }
    }

    private void TriggerSummon()
    {
        _dispatcher.BeginInvoke(() =>
        {
            ShakeDetected?.Invoke();
        }, DispatcherPriority.Normal);
    }

    private void ResetTracking()
    {
        _horizontal = default;
        _vertical = default;
    }

    public void Dispose()
    {
        SetEnabled(false);
    }
}
