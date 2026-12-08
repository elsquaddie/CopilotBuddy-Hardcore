using System.Drawing;
using System.Runtime.InteropServices;
using System.Text.Json;
using CopilotBuddy.Buddy.Overlay.Internal;
using Styx;
using Styx.Helpers;
using Styx.WoWInternals;

namespace Bots.Hardcore;

public sealed partial class HardcoreObserver
{
    private ClickRecording? _clickRecording;

    private void StartClickRecording()
    {
        StopClickRecording();

        var game = ObjectManager.WoWProcess;
        if (game is null || game.HasExited) return;
        var window = game.MainWindowHandle;
        var processId = (uint)game.Id;
        if (window == IntPtr.Zero || NativeMethods.GetWindowProcessId(window) != processId) return;

        var telemetry = _telemetry;
        _clickRecording = new ClickRecording(window, processId, () => telemetry.Now);
    }

    private void DrainRecordedClicks() => WriteRecordedClicks(_clickRecording);

    private void StopClickRecording()
    {
        var recording = Interlocked.Exchange(ref _clickRecording, null);
        if (recording is null) return;
        recording.Dispose();
        WriteRecordedClicks(recording);
    }

    private static void WriteRecordedClicks(ClickRecording? recording)
    {
        if (recording is null) return;
        foreach (var click in recording.Drain())
        {
            Logging.WriteDebug("[HardcoreManualClick] " + JsonSerializer.Serialize(new
            {
                elapsed = Math.Round(click.Elapsed, 3), button = click.Button,
                x = click.Position.X, y = click.Position.Y, width = click.Width, height = click.Height
            }));
        }
    }

    private sealed class ClickRecording : IDisposable
    {
        private const int Capacity = 64;
        private readonly IntPtr _window;
        private readonly uint _processId;
        private readonly Func<double> _elapsed;
        private readonly System.Threading.Timer _timer;
        private readonly Queue<Click> _clicks = new(Capacity);
        private (bool Left, bool Right)? _previous;
        private bool _stopped;

        public ClickRecording(IntPtr window, uint processId, Func<double> elapsed)
        {
            _window = window;
            _processId = processId;
            _elapsed = elapsed;
            _timer = new System.Threading.Timer(Sample, null, 0, 16);
        }

        public Click[] Drain()
        {
            lock (_clicks)
            {
                if (_clicks.Count == 0) return [];
                var clicks = _clicks.ToArray();
                _clicks.Clear();
                return clicks;
            }
        }

        public void Dispose()
        {
            lock (_clicks) _stopped = true;
            _timer.Dispose();
        }

        private void Sample(object? state)
        {
            lock (_clicks)
            {
                if (_stopped) return;
                if (NativeMethods.GetForegroundWindow() != _window ||
                    NativeMethods.GetWindowProcessId(_window) != _processId)
                {
                    _previous = null;
                    return;
                }

                var current = (Left: GameInput.IsMouseButtonDown(InputMouseButton.Left),
                    Right: GameInput.IsMouseButtonDown(InputMouseButton.Right));
                var previous = _previous;
                _previous = current;
                if (previous is not { } before) return;
                bool leftPressed = current.Left && !before.Left;
                bool rightPressed = current.Right && !before.Right;
                if (!leftPressed && !rightPressed) return;

                if (!TryGetClientPosition(out var position, out var width, out var height)) return;
                double elapsed = _elapsed();
                if (leftPressed) Enqueue(new Click(elapsed, "left", position, width, height));
                if (rightPressed) Enqueue(new Click(elapsed, "right", position, width, height));
            }
        }

        private bool TryGetClientPosition(out Point position, out int width, out int height)
        {
            position = default;
            width = height = 0;
            if (!StyxWoW.IsInWorld || !GetCursorPos(out position) ||
                NativeMethods.GetWindowProcessId(WindowFromPoint(position)) != _processId ||
                !ScreenToClient(_window, ref position) || !NativeMethods.GetClientRect(_window, out var bounds) ||
                NativeMethods.GetForegroundWindow() != _window) return false;

            width = bounds.Right;
            height = bounds.Bottom;
            return position.X >= 0 && position.Y >= 0 && position.X < width && position.Y < height;
        }

        private void Enqueue(Click click)
        {
            if (_clicks.Count == Capacity) _clicks.Dequeue();
            _clicks.Enqueue(click);
        }

        public readonly record struct Click(double Elapsed, string Button, Point Position, int Width, int Height);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetCursorPos(out Point point);

        [DllImport("user32.dll")]
        private static extern IntPtr WindowFromPoint(Point point);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool ScreenToClient(IntPtr window, ref Point point);
    }
}
