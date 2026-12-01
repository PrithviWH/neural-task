using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using NeuralTask.Core.Models;

namespace NeuralTask.App.Services;

/// <summary>
/// Manages the Windows system tray icon, live mini-graph GDI+ rendering,
/// hover telemetry tooltip, and minimize-to-tray lifecycle.
/// </summary>
public class TrayIconService : IDisposable
{
    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyIcon(IntPtr hIcon);

    private readonly ISettingsService _settingsService;
    private readonly NotifyIcon _notifyIcon;
    private readonly float[] _history = new float[16];
    private int _historyCount = 0;
    private Icon? _currentTrayIcon;
    private IntPtr _previousHIcon = IntPtr.Zero;
    private string? _lastTooltipText;
    private Bitmap? _miniGraphBmp;
    private Graphics? _miniGraphGraphics;
    private SolidBrush? _cachedBgBrush;
    private Pen? _cachedBorderPen;
    private Pen? _cachedBarPen;
    private bool? _cachedIsLight;
    private bool? _cachedIsCpu;
    private readonly EventHandler<AppSettings> _settingsChangedHandler;
    private bool _isDisposed = false;

    public event Action? RestoreRequested;
    public event Action? ExitRequested;

    public TrayIconService(ISettingsService settingsService)
    {
        _settingsService = settingsService ?? throw new ArgumentNullException(nameof(settingsService));

        _notifyIcon = new NotifyIcon
        {
            Text = "NeuralTask // HUD",
            Visible = true
        };

        _notifyIcon.DoubleClick += (_, _) => RestoreRequested?.Invoke();
        _notifyIcon.Click += (s, e) =>
        {
            if (e is MouseEventArgs me && me.Button == MouseButtons.Left)
            {
                RestoreRequested?.Invoke();
            }
        };

        BuildContextMenu();
        _settingsChangedHandler = (_, _) => BuildContextMenu();
        _settingsService.SettingsChanged += _settingsChangedHandler;

        // Initial default icon
        UpdateMiniGraph(0f, "NeuralTask // Initializing...");
    }

    private void BuildContextMenu()
    {
        var menu = new ContextMenuStrip();

        var openItem = new ToolStripMenuItem("Open NeuralTask // HUD", null, (_, _) => RestoreRequested?.Invoke())
        {
            Font = new System.Drawing.Font(menu.Font, System.Drawing.FontStyle.Bold)
        };
        menu.Items.Add(openItem);
        menu.Items.Add(new ToolStripSeparator());

        var isCpu = _settingsService.CurrentSettings.TrayIconMetric.Equals("CPU", StringComparison.OrdinalIgnoreCase);

        var cpuItem = new ToolStripMenuItem("Graph Metric: CPU %", null, (_, _) =>
        {
            var cur = _settingsService.CurrentSettings;
            _settingsService.SaveSettings(cur with { TrayIconMetric = "CPU" });
            BuildContextMenu();
        })
        {
            Checked = isCpu
        };

        var ramItem = new ToolStripMenuItem("Graph Metric: RAM %", null, (_, _) =>
        {
            var cur = _settingsService.CurrentSettings;
            _settingsService.SaveSettings(cur with { TrayIconMetric = "RAM" });
            BuildContextMenu();
        })
        {
            Checked = !isCpu
        };

        menu.Items.Add(cpuItem);
        menu.Items.Add(ramItem);
        menu.Items.Add(new ToolStripSeparator());

        var exitItem = new ToolStripMenuItem("Exit NeuralTask", null, (_, _) => ExitRequested?.Invoke());
        menu.Items.Add(exitItem);

        _notifyIcon.ContextMenuStrip = menu;
    }

    public void UpdateMetrics(IReadOnlyList<ProcessSnapshot> processes, SystemMetricsSnapshot systemMetrics)
    {
        if (_isDisposed) return;

        var isCpu = _settingsService.CurrentSettings.TrayIconMetric.Equals("CPU", StringComparison.OrdinalIgnoreCase);
        float currentMetric = (float)(isCpu ? systemMetrics.CpuPercent : systemMetrics.MemoryPercent);

        // 1. Shift and record history
        if (_historyCount < _history.Length)
        {
            _history[_historyCount++] = currentMetric;
        }
        else
        {
            Array.Copy(_history, 1, _history, 0, _history.Length - 1);
            _history[^1] = currentMetric;
        }

        // 2. Format compact hover tooltip (Windows NotifyIcon text limit: 127 chars)
        var topOffenders = processes
            .OrderByDescending(p => p.CpuPercent)
            .Take(2)
            .Select(p => $"{p.Name} ({p.CpuPercent:0.0}%)")
            .ToList();

        var topStr = topOffenders.Count > 0 ? string.Join(", ", topOffenders) : "Idle";
        var metricLabel = isCpu ? "CPU" : "RAM";
        var tooltip = $"NeuralTask [{metricLabel}: {currentMetric:0.0}%]\nRAM: {systemMetrics.UsedMemoryBytes / (1024.0 * 1024 * 1024):0.0} GB\nTop: {topStr}";

        if (tooltip.Length > 126)
        {
            tooltip = tooltip.Substring(0, 123) + "...";
        }

        UpdateMiniGraph(currentMetric, tooltip);
    }

    private void UpdateMiniGraph(float latestValue, string tooltipText)
    {
        const int size = 16;
        bool isCpu = _settingsService.CurrentSettings.TrayIconMetric.Equals("CPU", StringComparison.OrdinalIgnoreCase);
        bool isLight = NeuralTask.Theming.ThemeManager.CurrentTheme == NeuralTask.Theming.ThemeMode.Light;

        _miniGraphBmp ??= new Bitmap(size, size, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        if (_miniGraphGraphics == null)
        {
            _miniGraphGraphics = Graphics.FromImage(_miniGraphBmp);
            _miniGraphGraphics.SmoothingMode = SmoothingMode.None;
            _miniGraphGraphics.PixelOffsetMode = PixelOffsetMode.None;
        }

        if (_cachedIsLight != isLight || _cachedIsCpu != isCpu)
        {
            _cachedBgBrush?.Dispose();
            _cachedBorderPen?.Dispose();
            _cachedBarPen?.Dispose();

            var bgColor = isLight
                ? System.Drawing.Color.FromArgb(255, 246, 247, 251)  // #F6F7FB
                : System.Drawing.Color.FromArgb(255, 17, 19, 25);    // #111319

            var borderColor = isLight
                ? System.Drawing.Color.FromArgb(255, 230, 232, 240)  // #E6E8F0
                : System.Drawing.Color.FromArgb(255, 42, 46, 58);    // #2A2E3A

            var barColor = isCpu
                ? (isLight ? System.Drawing.Color.FromArgb(255, 91, 97, 241) : System.Drawing.Color.FromArgb(255, 131, 137, 255))
                : (isLight ? System.Drawing.Color.FromArgb(255, 17, 166, 156) : System.Drawing.Color.FromArgb(255, 45, 212, 198));

            _cachedBgBrush = new SolidBrush(bgColor);
            _cachedBorderPen = new Pen(borderColor, 1);
            _cachedBarPen = new Pen(barColor, 1);
            _cachedIsLight = isLight;
            _cachedIsCpu = isCpu;
        }

        var g = _miniGraphGraphics;
        g.FillRectangle(_cachedBgBrush!, 0, 0, size, size);
        g.DrawRectangle(_cachedBorderPen!, 0, 0, size - 1, size - 1);

        int startX = size - 1 - _historyCount;
        for (int i = 0; i < _historyCount; i++)
        {
            int x = startX + i;
            if (x < 1 || x >= size - 1) continue;

            float val = Math.Clamp(_history[i], 0f, 100f);
            int barHeight = (int)Math.Round((val / 100f) * (size - 3));
            if (barHeight < 1 && val > 0) barHeight = 1;

            int yTop = (size - 2) - barHeight;
            g.DrawLine(_cachedBarPen!, x, size - 2, x, yTop);
        }

        // Convert GDI+ Bitmap to Native Icon Handle without expensive Icon.Clone() or redundant Shell_NotifyIconW Text IPC
        IntPtr hIcon = _miniGraphBmp.GetHicon();
        var newIcon = System.Drawing.Icon.FromHandle(hIcon);
        var previousIcon = _currentTrayIcon;
        var previousHIcon = _previousHIcon;

        _currentTrayIcon = newIcon;
        _previousHIcon = hIcon;
        _notifyIcon.Icon = newIcon;

        if (!string.Equals(_lastTooltipText, tooltipText, StringComparison.Ordinal))
        {
            _lastTooltipText = tooltipText;
            _notifyIcon.Text = tooltipText;
        }

        previousIcon?.Dispose();
        if (previousHIcon != IntPtr.Zero)
        {
            DestroyIcon(previousHIcon);
        }
    }

    public void Dispose()
    {
        if (_isDisposed) return;
        _isDisposed = true;

        _settingsService.SettingsChanged -= _settingsChangedHandler;
        RestoreRequested = null;
        ExitRequested = null;

        _notifyIcon.Visible = false;
        _notifyIcon.Dispose();

        _currentTrayIcon?.Dispose();
        _currentTrayIcon = null;

        if (_previousHIcon != IntPtr.Zero)
        {
            DestroyIcon(_previousHIcon);
            _previousHIcon = IntPtr.Zero;
        }

        _cachedBgBrush?.Dispose();
        _cachedBorderPen?.Dispose();
        _cachedBarPen?.Dispose();
        _miniGraphGraphics?.Dispose();
        _miniGraphBmp?.Dispose();
    }
}
