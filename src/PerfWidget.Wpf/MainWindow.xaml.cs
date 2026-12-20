using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using Microsoft.Win32;
using Drawing = System.Drawing;
using WinForms = System.Windows.Forms;

namespace PerfWidget;

static class Theme
{
    static SolidColorBrush B(uint argb)
    {
        var b = new SolidColorBrush(Color.FromArgb((byte)(argb >> 24), (byte)(argb >> 16), (byte)(argb >> 8), (byte)argb));
        b.Freeze();
        return b;
    }

    public static readonly Brush Text = B(0xFFE8EBF0), Text2 = B(0xFFB4BCC8), Dim = B(0xFF7C8596),
        Track = B(0x1AFFFFFF), Hover = B(0x12FFFFFF), Share = B(0x2E6CB4FF), Spark = B(0x80FFFFFF),
        Green = B(0xFF3DD68C), Amber = B(0xFFF5B841), Red = B(0xFFF0605D);

    public static Brush Level(double pct) => pct >= 90 ? Red : pct >= 70 ? Amber : Green;
    public static Brush Sev(int s) => s >= 3 ? Red : s >= 2 ? Amber : Green;

    public static Drawing.Color SevColor(int s) =>
        s >= 3 ? Drawing.Color.FromArgb(240, 96, 93) : s >= 2 ? Drawing.Color.FromArgb(245, 184, 65) : Drawing.Color.FromArgb(61, 214, 140);
}

/// <summary>One line per resource: LABEL  [bar + 60 s sparkline]  value  who/extra. Details live in the tooltip.</summary>
sealed class ResourceRow
{
    const double BarW = 120, BarH = 10;
    public readonly Grid Root = new() { Height = 24, Background = Brushes.Transparent };
    readonly TextBlock value = new(), extra = new();
    readonly Rectangle fill = new() { RadiusX = 2.5, RadiusY = 2.5, HorizontalAlignment = HorizontalAlignment.Left, Width = 0 };
    readonly Polyline spark = new() { StrokeThickness = 1, Stroke = Theme.Spark, StrokeLineJoin = PenLineJoin.Round };
    readonly double[] hist = new double[60];
    int count;

    public ResourceRow(string label)
    {
        foreach (var w in new[] { 46.0, BarW + 8, 46 }) Root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(w) });
        Root.ColumnDefinitions.Add(new ColumnDefinition());

        Root.Children.Add(new TextBlock { Text = label, Foreground = Theme.Dim, FontSize = 10.5, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center });

        var track = new Grid { Width = BarW, Height = BarH, ClipToBounds = true, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center };
        track.Children.Add(new Rectangle { RadiusX = 2.5, RadiusY = 2.5, Fill = Theme.Track });
        track.Children.Add(fill);
        track.Children.Add(spark);
        Grid.SetColumn(track, 1);
        Root.Children.Add(track);

        value.FontSize = 12.5;
        value.FontWeight = FontWeights.SemiBold;
        value.HorizontalAlignment = HorizontalAlignment.Right;
        value.VerticalAlignment = VerticalAlignment.Center;
        Typography.SetNumeralAlignment(value, FontNumeralAlignment.Tabular);
        Grid.SetColumn(value, 2);
        Root.Children.Add(value);

        extra.FontSize = 11.5;
        extra.Margin = new Thickness(12, 0, 0, 0);
        extra.VerticalAlignment = VerticalAlignment.Center;
        extra.TextTrimming = TextTrimming.CharacterEllipsis;
        Grid.SetColumn(extra, 3);
        Root.Children.Add(extra);
    }

    public void Update(double pct, string extraText, bool highlight = false, Brush? extraBrush = null, string? valueText = null, Brush? valueBrush = null,
        string? leadText = null, Brush? leadBrush = null)
    {
        pct = Math.Clamp(double.IsFinite(pct) ? pct : 0, 0, 100);
        Array.Copy(hist, 1, hist, 0, hist.Length - 1);
        hist[^1] = pct;
        count = Math.Min(hist.Length, count + 1);

        fill.Width = BarW * pct / 100;
        fill.Fill = Theme.Level(pct);
        var pts = new PointCollection(count);
        double step = BarW / (hist.Length - 1);
        for (int i = hist.Length - count; i < hist.Length; i++)
            pts.Add(new Point(i * step, BarH - 1 - (BarH - 2) * hist[i] / 100));
        spark.Points = pts;

        value.Text = valueText ?? $"{pct:0}%";
        value.Foreground = valueBrush ?? Theme.Text;
        extra.Foreground = extraBrush ?? (highlight ? Theme.Text : Theme.Text2);
        if (leadText != null)
        {
            // a coloured lead (e.g. the CPU temperature) in front of the normal text
            extra.Inlines.Clear();
            extra.Inlines.Add(new Run(leadText) { Foreground = leadBrush ?? extra.Foreground, FontWeight = leadBrush != null ? FontWeights.SemiBold : FontWeights.Normal });
            extra.Inlines.Add(new Run(extraText));
        }
        else extra.Text = extraText;
    }

    public void SetTip(string tip) => Root.ToolTip = tip;
}

/// <summary>A line of the MACHINE section: LABEL  [optional fill bar]  text  value. Static facts, so no sparkline.</summary>
sealed class SpecRow
{
    const double BarW = 120, BarH = 6;
    public readonly Grid Root = new() { Height = 20, Background = Brushes.Transparent };
    readonly TextBlock label, text = new(), value = new();
    readonly Rectangle? fill;

    public SpecRow(string name, bool bar = false)
    {
        Root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(46) });
        if (bar) Root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(BarW + 8) });
        Root.ColumnDefinitions.Add(new ColumnDefinition());
        Root.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        label = new TextBlock { Text = name, Foreground = Theme.Dim, FontSize = 10.5, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        Root.Children.Add(label);

        int col = 1;
        if (bar)
        {
            var track = new Grid { Width = BarW, Height = BarH, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center };
            track.Children.Add(new Rectangle { RadiusX = 2, RadiusY = 2, Fill = Theme.Track });
            fill = new Rectangle { RadiusX = 2, RadiusY = 2, HorizontalAlignment = HorizontalAlignment.Left, Width = 0 };
            track.Children.Add(fill);
            Grid.SetColumn(track, 1);
            Root.Children.Add(track);
            col = 2;
        }

        text.FontSize = 11.5;
        text.Foreground = Theme.Text2;
        text.VerticalAlignment = VerticalAlignment.Center;
        text.TextTrimming = TextTrimming.CharacterEllipsis;
        Typography.SetNumeralAlignment(text, FontNumeralAlignment.Tabular);
        Grid.SetColumn(text, col);
        Root.Children.Add(text);

        value.FontSize = 11.5;
        value.Foreground = Theme.Text2;
        value.Margin = new Thickness(8, 0, 0, 0);
        value.VerticalAlignment = VerticalAlignment.Center;
        Typography.SetNumeralAlignment(value, FontNumeralAlignment.Tabular);
        Grid.SetColumn(value, col + 1);
        Root.Children.Add(value);
    }

    public void Set(string t, string v = "")
    {
        if (text.Text != t) text.Text = t;
        if (value.Text != v) value.Text = v;
    }

    /// <summary>Drive line: bar = used share, free amount coloured when the drive is nearly full.</summary>
    public void SetDrive(double usedPct, int level, string free, string rest)
    {
        if (fill != null)
        {
            fill.Width = BarW * Math.Clamp(double.IsFinite(usedPct) ? usedPct : 0, 0, 100) / 100;
            fill.Fill = level > 0 ? Theme.Sev(level) : Theme.Spark;
        }
        text.Inlines.Clear();
        text.Inlines.Add(new Run(free) { Foreground = level > 0 ? Theme.Sev(level) : Theme.Text2 });
        text.Inlines.Add(new Run(rest) { Foreground = Theme.Dim });
    }

    public void SetTip(string tip) { if (!Equals(Root.ToolTip, tip)) Root.ToolTip = tip; }
}

/// <summary>An app in the list: name, one number (whatever the list is ranked by), share bar behind. Click to expand.</summary>
sealed class AppRow
{
    public const double RowWidth = 346;
    public readonly StackPanel Root = new();
    readonly Grid main = new() { Background = Brushes.Transparent, Cursor = Cursors.Hand, Height = 24 };
    readonly Rectangle share = new() { HorizontalAlignment = HorizontalAlignment.Left, RadiusX = 3, RadiusY = 3, Margin = new Thickness(0, 2, 0, 2), Fill = Theme.Share };
    readonly TextBlock name, val;
    readonly StackPanel kids = new() { Margin = new Thickness(14, 0, 0, 6), Visibility = Visibility.Collapsed };
    bool expanded;
    AppGroup? lastGroup;
    string lastMetric = "ram";

    static void Columns(Grid g)
    {
        g.ColumnDefinitions.Add(new ColumnDefinition());
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(72) });
    }

    static TextBlock Cell(Grid g, int col, double size)
    {
        var t = new TextBlock
        {
            FontSize = size,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = col == 0 ? HorizontalAlignment.Left : HorizontalAlignment.Right,
            Margin = new Thickness(col == 0 ? 8 : 0, 0, 8, 0),
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        Typography.SetNumeralAlignment(t, FontNumeralAlignment.Tabular);
        Grid.SetColumn(t, col);
        g.Children.Add(t);
        return t;
    }

    public AppRow()
    {
        Columns(main);
        Grid.SetColumnSpan(share, 2);
        main.Children.Add(share);
        name = Cell(main, 0, 12.5);
        val = Cell(main, 1, 12.5);
        val.FontWeight = FontWeights.SemiBold;
        main.MouseEnter += (_, _) => main.Background = Theme.Hover;
        main.MouseLeave += (_, _) => main.Background = Brushes.Transparent;
        main.MouseLeftButtonUp += (_, e) =>
        {
            expanded = !expanded;
            kids.Visibility = expanded ? Visibility.Visible : Visibility.Collapsed;
            if (expanded && lastGroup != null) RenderKids(lastGroup, lastMetric);
            e.Handled = true;
        };
        Root.Children.Add(main);
        Root.Children.Add(kids);
    }

    public static double Metric(AppGroup g, string m) => m switch
    {
        "cpu" => g.CpuPct, "gpu" => g.GpuPct, "io" => g.IoBps, _ => g.Ram,
    };

    static double PMetric(ProcInfo p, string m) => m switch
    {
        "cpu" => p.CpuPct, "gpu" => p.GpuPct, "io" => p.IoBps, _ => p.PrivateWs,
    };

    static string FormatMetric(double v, string m) => m switch
    {
        "cpu" => Fmt.Pct(v),
        "gpu" => v >= 0.5 ? $"{v:0}%" : "–",
        "io" => v >= 10 * Fmt.KiB ? Fmt.Rate(v) : "–",
        _ => Fmt.Bytes(v),
    };

    public void Update(AppGroup g, string metric, double shareFrac)
    {
        lastGroup = g;
        lastMetric = metric;
        share.Width = RowWidth * Math.Clamp(double.IsFinite(shareFrac) ? shareFrac : 0, 0, 1);

        name.Inlines.Clear();
        name.Inlines.Add(new Run(g.Name) { Foreground = Theme.Text });
        if (g.Members.Count > 1) name.Inlines.Add(new Run($"  {g.Members.Count}") { Foreground = Theme.Dim, FontSize = 10 });
        if (g.MaxThreadPct >= 90) name.Inlines.Add(new Run("  1 core busy") { Foreground = Theme.Dim, FontSize = 10 });
        val.Text = FormatMetric(Metric(g, metric), metric);

        double cores = g.CpuPct * Environment.ProcessorCount / 100;
        main.ToolTip =
            $"{g.Name}  ·  {g.Members.Count} process{(g.Members.Count == 1 ? "" : "es")}\n\n" +
            $"CPU      {g.CpuPct:0.0}% of machine ({cores:0.0} cores)\n" +
            $"         busiest thread {g.MaxThreadPct:0}% of a core\n" +
            $"RAM      {Fmt.Bytes(g.Ram)}  (commit {Fmt.Bytes(g.Commit)})\n" +
            $"GPU      {g.GpuPct:0}%  ·  VRAM {Fmt.Bytes(g.Vram)}\n" +
            $"I/O      {Fmt.Rate(g.IoBps)}  ·  hard faults {g.HardFaultsPs:0}/s\n\n" +
            (expanded ? "Click to collapse" : "Click to see its processes");

        if (expanded) RenderKids(g, metric);
    }

    void RenderKids(AppGroup g, string metric)
    {
        kids.Children.Clear();
        var ms = g.Members.OrderByDescending(p => PMetric(p, metric)).ThenByDescending(p => p.PrivateWs).ToList();
        foreach (var p in ms.Take(8))
        {
            var row = new Grid { Height = 19 };
            Columns(row);
            var n = Cell(row, 0, 11);
            n.Inlines.Add(new Run(p.Name) { Foreground = Theme.Text2 });
            if (p.Summary.Length > 0) n.Inlines.Add(new Run("  " + p.Summary) { Foreground = Theme.Dim });
            var v = Cell(row, 1, 11);
            v.Text = FormatMetric(PMetric(p, metric), metric);
            v.Foreground = Theme.Text2;

            string cmd = p.CommandLine ?? "(command line not readable)";
            if (cmd.Length > 500) cmd = cmd[..500] + "…";
            row.ToolTip = new TextBlock
            {
                MaxWidth = 520,
                TextWrapping = TextWrapping.Wrap,
                Text = $"{p.Name}  ·  PID {p.Pid}\n" +
                       $"CPU {p.CpuPct:0.0}%  ·  busiest thread {p.MaxThreadPct:0}% of a core  ·  {p.Threads} threads\n" +
                       $"RAM {Fmt.Bytes(p.PrivateWs)}  ·  commit {Fmt.Bytes(p.Commit)}  ·  VRAM {Fmt.Bytes(p.Vram)}\n\n{cmd}",
            };
            kids.Children.Add(row);
        }
        if (ms.Count > 8)
            kids.Children.Add(new TextBlock { Text = $"+ {ms.Count - 8} more", FontSize = 10.5, Foreground = Theme.Dim, Margin = new Thickness(8, 1, 0, 0) });
    }
}

public partial class MainWindow : Window
{
    readonly Settings settings = Settings.Load();
    readonly ResourceRow cpuRow = new("CPU"), ramRow = new("RAM"), swapRow = new("SWAP"), gpuRow = new("GPU"), diskRow = new("DISK"), netRow = new("NET");
    readonly Dictionary<string, AppRow> appRows = new();
    List<string> shownKeys = new();
    readonly SpecRow specCpu = new("CPU"), specRam = new("RAM"), specGpu = new("GPU");
    readonly Dictionary<string, SpecRow> driveRows = new();
    List<string> shownDrives = new();
    static readonly string[] SortCycle = { "auto", "cpu", "ram", "gpu", "io" };
    static readonly Dictionary<string, string> MetricLabel = new() { ["cpu"] = "CPU", ["ram"] = "RAM", ["gpu"] = "GPU", ["io"] = "I/O" };
    string sortMode = "auto";
    Snapshot? last;
    WinForms.NotifyIcon? tray;
    int trayLevel = -1;
    volatile bool running = true;
    MenuItem? miCompact, miTop, miStartup;

    public MainWindow()
    {
        InitializeComponent();
        foreach (var r in new[] { cpuRow, ramRow, swapRow, gpuRow, diskRow, netRow }) ResourcePanel.Children.Add(r.Root);
        BuildMenu();
        MachinePanel.Children.Add(specCpu.Root);
        MachinePanel.Children.Add(specRam.Root);
        MachinePanel.Children.Add(specGpu.Root);
        BuildTray();
        WindowStartupLocation = WindowStartupLocation.Manual;
        ApplySettings();

        HeaderGrid.MouseLeftButtonDown += Drag;
        ResourcePanel.MouseLeftButtonDown += Drag;
        CompactBtn.Click += (_, _) => { settings.Compact = !settings.Compact; ApplySettings(); settings.Save(); };
        HideBtn.Click += (_, _) => Hide();
        SortLabel.MouseLeftButtonUp += (_, _) =>
        {
            sortMode = SortCycle[(Array.IndexOf(SortCycle, sortMode) + 1) % SortCycle.Length];
            if (last != null) RenderApps(last);
        };
        SourceInitialized += (_, _) =>
        {
            // tool window: no Alt+Tab entry
            var h = new WindowInteropHelper(this).Handle;
            Win32.SetWindowLong(h, -20, Win32.GetWindowLong(h, -20) | 0x80);
            PlaceWindow(useMeasuredSize: false);
        };
        Loaded += (_, _) =>
        {
            PlaceWindow(useMeasuredSize: true);
            // Keep returning to the saved spot: at logon the second monitor may not be
            // ready yet, and Windows moves the widget off a monitor that goes to sleep.
            placementWatch = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
            placementWatch.Tick += (_, _) => RestoreSavedPlacement("watch");
            placementWatch.Start();
        };
        SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;

        new Thread(Loop) { IsBackground = true, Name = "collector" }.Start();
    }

    // ------------------------------------------------------------------ window plumbing

    static (List<RectPx> All, RectPx Primary) GetMonitorWorkAreas()
    {
        var screens = WinForms.Screen.AllScreens;
        var all = screens.Select(s => new RectPx(s.WorkingArea.Left, s.WorkingArea.Top, s.WorkingArea.Width, s.WorkingArea.Height)).ToList();
        var pri = WinForms.Screen.PrimaryScreen is { } p
            ? new RectPx(p.WorkingArea.Left, p.WorkingArea.Top, p.WorkingArea.Width, p.WorkingArea.Height)
            : (all.Count > 0 ? all[0] : new RectPx(0, 0, 1920, 1040));
        return (all, pri);
    }

    (int Width, int Height) GetPhysicalSize(IntPtr hwnd, bool useMeasuredSize = true)
    {
        if (useMeasuredSize && IsLoaded && hwnd != IntPtr.Zero && Win32.GetWindowRect(hwnd, out var r))
        {
            int w = r.Right - r.Left, h = r.Bottom - r.Top;
            if (w > 0 && h > 0) return (w, h);
        }
        var dpi = VisualTreeHelper.GetDpi(this);
        double sx = dpi.DpiScaleX > 0 ? dpi.DpiScaleX : 1.0;
        double sy = dpi.DpiScaleY > 0 ? dpi.DpiScaleY : 1.0;
        return ((int)Math.Round(Width * sx), (int)Math.Round(320 * sy));
    }

    static void MoveToPhysical(IntPtr hwnd, int x, int y)
    {
        if (hwnd == IntPtr.Zero) return;
        Win32.SetWindowPos(hwnd, IntPtr.Zero, x, y, 0, 0, Win32.SWP_NOSIZE | Win32.SWP_NOZORDER | Win32.SWP_NOACTIVATE);
    }

    void PlaceWindow(bool useMeasuredSize)
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero) return;
        var (all, primary) = GetMonitorWorkAreas();
        var (w, h) = GetPhysicalSize(hwnd, useMeasuredSize);

        int? savedX = settings.PosX ?? (settings.Left is double l ? (int)Math.Round(l) : null);
        int? savedY = settings.PosY ?? (settings.Top is double t ? (int)Math.Round(t) : null);

        var (x, y) = WindowPlacement.Resolve(all, primary, savedX, savedY, w, h);
        MoveToPhysical(hwnd, x, y);
        if (savedX is int sx && savedY is int sy && (sx != x || sy != y))
            PlacementLog.Write($"startup: saved spot {sx},{sy} not on a connected monitor, using {x},{y} for now " +
                               $"(screens {string.Join(" ", all.Select(a => $"[{a.Left},{a.Top} {a.Width}x{a.Height}]"))})");

        // If moving across monitors triggered a DPI scale change, re-anchor to the exact pixel coordinates.
        if (Win32.GetWindowRect(hwnd, out var after) && (after.Left != x || after.Top != y))
            MoveToPhysical(hwnd, x, y);
    }

    void EnsureOnScreen() => RestoreSavedPlacement("shown", force: true);

    DispatcherTimer? placementWatch;
    bool dragging;
    int failedCorrections;

    /// <summary>
    /// Puts the window back where the user last left it, whenever that spot is on a connected
    /// monitor and the window is somewhere else. The saved spot only changes when the user drags
    /// the widget, so a fallback position never overwrites it.
    /// </summary>
    void RestoreSavedPlacement(string reason, bool force = false)
    {
        if (!IsVisible || dragging || Mouse.LeftButton == MouseButtonState.Pressed) return;
        if (!force && failedCorrections >= 3) return; // Windows keeps refusing; wait for a display change
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero || !Win32.GetWindowRect(hwnd, out var r)) return;
        var (all, primary) = GetMonitorWorkAreas();
        int w = r.Right - r.Left, h = r.Bottom - r.Top;

        int? savedX = settings.PosX ?? (settings.Left is double l ? (int)Math.Round(l) : null);
        int? savedY = settings.PosY ?? (settings.Top is double t ? (int)Math.Round(t) : null);
        if (savedX is null || savedY is null) { savedX = r.Left; savedY = r.Top; }

        var (x, y) = WindowPlacement.Resolve(all, primary, savedX, savedY, w, h);
        if (Math.Abs(x - r.Left) <= 1 && Math.Abs(y - r.Top) <= 1) { failedCorrections = 0; return; }

        MoveToPhysical(hwnd, x, y);
        if (Win32.GetWindowRect(hwnd, out var after) && (after.Left != x || after.Top != y))
            MoveToPhysical(hwnd, x, y); // crossing to a monitor with another scale resizes the window
        bool landed = Win32.GetWindowRect(hwnd, out var final) && Math.Abs(final.Left - x) <= 1 && Math.Abs(final.Top - y) <= 1;
        failedCorrections = landed ? 0 : failedCorrections + 1;
        PlacementLog.Write($"{reason}: moved from {r.Left},{r.Top} to {x},{y} (saved {savedX},{savedY}; " +
                           $"{(landed ? "ok" : "did not stick")}; screens {string.Join(" ", all.Select(a => $"[{a.Left},{a.Top} {a.Width}x{a.Height}]"))})");
    }

    void ResetPosition()
    {
        if (!IsVisible) Show();
        var hwnd = new WindowInteropHelper(this).Handle;
        var (_, primary) = GetMonitorWorkAreas();
        var (w, _) = GetPhysicalSize(hwnd);
        var (x, y) = WindowPlacement.DefaultPosition(primary, w);
        MoveToPhysical(hwnd, x, y);
        // Recompute once on the primary monitor's DPI in case the width changed when leaving a scaled monitor.
        var (w2, _) = GetPhysicalSize(hwnd);
        (x, y) = WindowPlacement.DefaultPosition(primary, w2);
        MoveToPhysical(hwnd, x, y);
        settings.PosX = x;
        settings.PosY = y;
        settings.Left = null;
        settings.Top = null;
        settings.Save();
        Activate();
    }

    void OnDisplaySettingsChanged(object? sender, EventArgs e)
    {
        // Monitors and their working areas settle over a few seconds after waking or connecting.
        Dispatcher.BeginInvoke(() =>
        {
            failedCorrections = 0;
            foreach (var delay in new[] { 1.5, 6.0 })
            {
                var once = new DispatcherTimer { Interval = TimeSpan.FromSeconds(delay) };
                once.Tick += (_, _) => { once.Stop(); RestoreSavedPlacement("display change", force: true); };
                once.Start();
            }
        });
    }

    void ApplySettings()
    {
        FullPanel.Visibility = settings.Compact ? Visibility.Collapsed : Visibility.Visible;
        CompactBtn.Content = settings.Compact ? "" : "";
        Topmost = settings.Topmost;
        Opacity = Math.Clamp(settings.Opacity, 0.3, 1);
    }

    void Drag(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState != MouseButtonState.Pressed) return;
        dragging = true;
        try { DragMove(); } catch { }
        finally { dragging = false; }
        failedCorrections = 0;
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd != IntPtr.Zero && Win32.GetWindowRect(hwnd, out var r))
        {
            settings.PosX = r.Left;
            settings.PosY = r.Top;
            settings.Left = null;
            settings.Top = null;
        }
        else
        {
            settings.Left = Left;
            settings.Top = Top;
        }
        settings.Save();
    }

    void BuildMenu()
    {
        var m = new ContextMenu();
        MenuItem Check(string header, Action<bool> set)
        {
            var mi = new MenuItem { Header = header, IsCheckable = true };
            mi.Click += (_, _) => { set(mi.IsChecked); ApplySettings(); settings.Save(); };
            m.Items.Add(mi);
            return mi;
        }
        MenuItem Item(string header, Action act)
        {
            var mi = new MenuItem { Header = header };
            mi.Click += (_, _) => { try { act(); } catch (Exception ex) { Log.Error(ex); } };
            return mi;
        }

        m.Items.Add(Item("What happened in the last hour…", () => ShowHistory(60)));
        m.Items.Add(Item("What happened in the last 24 hours…", () => ShowHistory(24 * 60)));
        m.Items.Add(new Separator());

        miCompact = Check("Compact mode", v => settings.Compact = v);
        miTop = Check("Always on top", v => settings.Topmost = v);
        miStartup = Check("Start with Windows", v => { try { Autostart.Set(v); } catch (Exception ex) { Log.Error(ex); } });

        var op = new MenuItem { Header = "Opacity" };
        foreach (var v in new[] { 1.0, 0.9, 0.8, 0.7 })
            op.Items.Add(Item($"{v * 100:0}%", () => { settings.Opacity = v; ApplySettings(); settings.Save(); }));
        m.Items.Add(op);

        var rows = new MenuItem { Header = "Apps shown" };
        foreach (var n in new[] { 3, 5, 8, 12 })
            rows.Items.Add(Item(n.ToString(), () => { settings.AppRows = n; settings.Save(); if (last != null) RenderApps(last); }));
        m.Items.Add(rows);

        m.Items.Add(new Separator());
        m.Items.Add(Item("Open history folder", () =>
        {
            System.IO.Directory.CreateDirectory(HistoryLog.Dir);
            Process.Start(new ProcessStartInfo(HistoryLog.Dir) { UseShellExecute = true });
        }));
        m.Items.Add(Item("Open Task Manager", () => Process.Start(new ProcessStartInfo("taskmgr.exe") { UseShellExecute = true })));
        m.Items.Add(Item("Open Resource Monitor", () => Process.Start(new ProcessStartInfo("resmon.exe") { UseShellExecute = true })));
        m.Items.Add(new Separator());
        m.Items.Add(Item("Hide to tray", Hide));
        m.Items.Add(Item("Exit", ExitApp));

        m.Opened += (_, _) =>
        {
            miCompact!.IsChecked = settings.Compact;
            miTop!.IsChecked = settings.Topmost;
            miStartup!.IsChecked = Autostart.IsEnabled();
        };
        Shell.ContextMenu = m;
    }

    void ShowHistory(double minutes)
    {
        var to = DateTime.Now;
        System.Threading.Tasks.Task.Run(() =>
        {
            try
            {
                string text = HistoryLog.Summary(to.AddMinutes(-minutes), to);
                string path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"perfwidget-history-{minutes:0}m.txt");
                System.IO.File.WriteAllText(path, text);
                Process.Start(new ProcessStartInfo("notepad.exe", $"\"{path}\"") { UseShellExecute = true });
            }
            catch (Exception ex) { Log.Error(ex); }
        });
    }

    void BuildTray()
    {
        tray = new WinForms.NotifyIcon { Text = "PerfWidget", Visible = true, Icon = MakeIcon(0) };
        tray.MouseClick += (_, e) => { if (e.Button == WinForms.MouseButtons.Left) ToggleVisible(); };
        var cms = new WinForms.ContextMenuStrip();
        cms.Items.Add("Show / hide", null, (_, _) => ToggleVisible());
        cms.Items.Add("Reset position", null, (_, _) => ResetPosition());
        cms.Items.Add("Exit", null, (_, _) => ExitApp());
        tray.ContextMenuStrip = cms;
    }

    void ToggleVisible()
    {
        if (IsVisible) Hide();
        else { Show(); EnsureOnScreen(); Activate(); }
    }

    protected override void OnClosed(EventArgs e)
    {
        placementWatch?.Stop();
        SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
        base.OnClosed(e);
    }

    void ExitApp()
    {
        running = false;
        SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
        settings.Save();
        if (tray != null) { tray.Visible = false; tray.Dispose(); }
        Application.Current.Shutdown();
    }

    static Drawing.Icon MakeIcon(int severity)
    {
        using var bmp = new Drawing.Bitmap(32, 32);
        using (var g = Drawing.Graphics.FromImage(bmp))
        {
            g.SmoothingMode = Drawing.Drawing2D.SmoothingMode.AntiAlias;
            g.Clear(Drawing.Color.Transparent);
            using var br = new Drawing.SolidBrush(Theme.SevColor(severity));
            g.FillRectangle(br, 3, 18, 7, 11);
            g.FillRectangle(br, 12, 10, 7, 19);
            g.FillRectangle(br, 21, 3, 7, 26);
        }
        IntPtr h = bmp.GetHicon();
        var icon = (Drawing.Icon)Drawing.Icon.FromHandle(h).Clone();
        Win32.DestroyIcon(h);
        return icon;
    }

    void UpdateTray(int level, string text)
    {
        if (tray == null) return;
        if (level != trayLevel)
        {
            var old = tray.Icon;
            tray.Icon = MakeIcon(level);
            old?.Dispose();
            trayLevel = level;
        }
        tray.Text = text.Length > 127 ? text[..126] + "…" : text;
    }

    // ------------------------------------------------------------------ sampling loop

    void Loop()
    {
        Collector collector;
        try { collector = new Collector(); }
        catch (Exception ex)
        {
            Log.Error(ex);
            Dispatcher.BeginInvoke(() => Headline.Text = "Collector failed to start: " + ex.Message);
            return;
        }
        var history = new HistoryLog();
        var sw = Stopwatch.StartNew();
        long next = sw.ElapsedMilliseconds;
        while (running)
        {
            next += 1000;
            long wait = next - sw.ElapsedMilliseconds;
            if (wait > 0) Thread.Sleep((int)wait); else next = sw.ElapsedMilliseconds;
            try
            {
                var s = collector.Sample();
                history.Add(s);
                string? tempSource = collector.CpuTempSource;
                LiveFeed.MaybeWrite(s, tempSource);
                Dispatcher.BeginInvoke(() => Render(s, tempSource));
            }
            catch (Exception ex) { Log.Error(ex); }
        }
        collector.Dispose();
    }

    // ------------------------------------------------------------------ rendering

    static AppGroup? TopBy(Snapshot s, Func<AppGroup, double> f) => s.Groups.OrderByDescending(f).FirstOrDefault();

    void Render(Snapshot s, string? tempSource)
    {
        last = s;

        // verdict
        // notes (one busy core) live on the CPU row, never in the headline
        var warnings = s.Warnings;
        var top = warnings.FirstOrDefault();
        int level = top?.Severity ?? 0;
        Headline.Text = top?.Title ?? "All clear";
        HeadDetail.Text = top?.Detail ?? "Nothing is holding the machine back.";
        StatusDot.Fill = Theme.Sev(level);
        var boot = s.Machine.BootTimeUtc;
        UptimeLabel.Text = boot == default ? "" : "up " + Fmt.Uptime(s.Machine.Uptime);
        UptimeLabel.ToolTip = boot == default ? null : $"Time since the computer last restarted (sleep doesn't count as a restart).\nStarted {boot.ToLocalTime():ddd MMM d, h:mm tt}";

        IssuePanel.Children.Clear();
        foreach (var i in warnings.Skip(1).Take(2))
        {
            var tb = new TextBlock { FontSize = 11.5, Foreground = Theme.Text2, TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = i.Detail, Margin = new Thickness(0, 1, 0, 0) };
            tb.Inlines.Add(new Run("● ") { Foreground = Theme.Sev(i.Severity), FontSize = 9 });
            tb.Inlines.Add(new Run(i.Title));
            IssuePanel.Children.Add(tb);
        }
        if (warnings.Count > 3)
            IssuePanel.Children.Add(new TextBlock { FontSize = 10.5, Foreground = Theme.Dim, Text = $"+ {warnings.Count - 3} more", ToolTip = string.Join("\n", warnings.Skip(3).Select(i => i.Text)) });
        IssuePanel.Visibility = IssuePanel.Children.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

        string metric = sortMode == "auto" ? AutoMetric(s.Bottleneck) : sortMode;

        // CPU: who's using it (or which program is running one core flat out), temp if known.
        // The bar always shows total load; one busy core is named here but doesn't colour the bar.
        var pinned = s.Groups.Where(g => g.MaxThreadPct >= 90).OrderByDescending(g => g.MaxThreadPct).FirstOrDefault();
        var cpuTop = TopBy(s, g => g.CpuPct);
        string cpuWho = pinned != null && s.CpuPct < 75 ? $"{pinned.MaxThreadLabel} using 1 core"
            : cpuTop != null && cpuTop.CpuPct >= 1 ? $"{cpuTop.Name}  {Fmt.Pct(cpuTop.CpuPct)}" : "idle";
        // temperature turns red once the log shows it at 90°C or more for an extended stretch
        bool heatSustained = s.CpuTempHotSecs >= Collector.HotExtendedSecs;
        cpuRow.Update(s.CpuPct, cpuWho, s.Bottleneck == "cpu", null,
            leadText: s.CpuTemp is double ct ? $"{ct:0}°C  ·  " : "", leadBrush: heatSustained ? Theme.Red : null);
        cpuRow.SetTip(
            $"CPU  {s.CpuPct:0}% of all {s.LogicalCpus} threads\n" +
            $"Clock {s.CpuMHz / 1000:0.00} GHz (base {s.CpuBaseMHz / 1000:0.00})  ·  firmware limit {s.CpuPerfLimit:0}%\n" +
            (s.CpuTemp is double t ? $"Temperature {t:0}°C (via {tempSource})" +
                (heatSustained ? $"  ·  at {Collector.HotC:0}°C or more for {s.CpuTempHotSecs / 60:0.#} min" : "") + "\n"
                : "Temperature: not available. Run LibreHardwareMonitor and it shows up here.\n") +
            "\nTop:  " + string.Join(",  ", s.Groups.OrderByDescending(g => g.CpuPct).Take(4).Select(g => $"{g.Name} {Fmt.Pct(g.CpuPct)}")) +
            (pinned != null ? $"\n\nOne core busy ({pinned.MaxThreadPct:0}% of 1 of {s.LogicalCpus} threads), started by {pinned.Name}:\n{pinned.MaxThreadProc}" : ""));

        // RAM
        double ramPct = s.RamTotal > 0 ? 100.0 * s.RamUsed / s.RamTotal : 0;
        var ramTop = TopBy(s, g => g.Ram);
        ramRow.Update(ramPct, ramTop != null ? $"{ramTop.Name}  {Fmt.Bytes(ramTop.Ram)}" : "", s.Bottleneck == "ram");
        ramRow.SetTip(
            $"RAM  {Fmt.GB(s.RamUsed)} of {Fmt.GB(s.RamTotal)} GB in use  ({Fmt.Bytes(s.Cache)} of cache Windows can free instantly)\n\n" +
            "Top:  " + string.Join(",  ", s.Groups.OrderByDescending(g => g.Ram).Take(4).Select(g => $"{g.Name} {Fmt.Bytes(g.Ram)}")));

        // SWAP (commit + paging)
        double commitPct = s.CommitLimit > 0 ? 100.0 * s.CommitTotal / s.CommitLimit : 0;
        bool swapping = s.PagesInBps >= 5 * Fmt.MiB && ramPct >= 80;
        swapRow.Update(commitPct,
            swapping ? $"swapping {Fmt.Rate(s.PagesInBps)}" : s.PagefileTotal > 0 ? $"page file {Fmt.Bytes(s.PagefileUsed)} used" : "no page file",
            s.Bottleneck == "commit", swapping ? Theme.Red : null);
        swapRow.SetTip(
            $"Virtual memory (commit): {Fmt.GB(s.CommitTotal)} of {Fmt.GB(s.CommitLimit)} GB reserved by programs, backed by RAM + page file.\n" +
            "At 100% new allocations fail and apps crash.\n\n" +
            $"Page file  {Fmt.Bytes(s.PagefileUsed)} of {Fmt.Bytes(s.PagefileTotal)} used\n" +
            $"Paging in {Fmt.Rate(s.PagesInBps)}  ·  out {Fmt.Rate(s.PagesOutBps)}  ·  hard faults {s.HardFaultsPs:0}/s\n" +
            "(Paging in only means swapping when RAM is also nearly full.)");

        // GPU
        var gpuTop = TopBy(s, g => g.GpuPct);
        gpuRow.Update(s.GpuPct,
            (s.GpuTemp is double gt ? $"{gt:0}°C" : "") +
            (gpuTop != null && gpuTop.GpuPct >= 5 ? (s.GpuTemp != null ? "  ·  " : "") + $"{gpuTop.Name}  {gpuTop.GpuPct:0}%" : ""),
            s.Bottleneck is "gpu" or "vram");
        gpuRow.SetTip(
            $"{s.GpuName}  {s.GpuPct:0}% (busiest engine)\n" +
            (s.VramTotal > 0 ? $"VRAM {Fmt.GB(s.VramUsed)} of {Fmt.GB(s.VramTotal)} GB\n" : "") +
            (s.GpuTemp is double gt2 ? $"Temperature {gt2:0}°C" + (s.GpuSlowdownTemp is double sd ? $" (slows down at {sd:0}°C)" : "") + "\n" : "") +
            (s.GpuPowerW is double pw ? $"Power {pw:0} of {s.GpuPowerLimitW:0} W  ·  clock {s.GpuClockMHz:0} MHz (max {s.GpuMaxClockMHz:0})  ·  fan {s.GpuFanPct:0}%\n" : "") +
            $"Clock limits active: {GpuSensors.Describe(s.GpuThrottleReasons) ?? "none"}\n\n" +
            "Top:  " + string.Join(",  ", s.Groups.Where(g => g.GpuPct >= 0.5 || g.Vram > 0).OrderByDescending(g => g.GpuPct).ThenByDescending(g => g.Vram).Take(4)
                .Select(g => $"{g.Name} {g.GpuPct:0}% ({Fmt.Bytes(g.Vram)})")));

        // DISK
        var busiest = s.Disks.OrderByDescending(d => d.BusyPct).FirstOrDefault();
        diskRow.Update(busiest?.BusyPct ?? 0, busiest == null ? "" : $"{busiest.Name}  {Fmt.Rate(busiest.Bps)}", s.Bottleneck == "disk");
        diskRow.SetTip(
            "Busiest physical disk (% of time servicing requests):\n" +
            string.Join("\n", s.Disks.Where(d => d.BusyPct >= 1 || d.Bps > 0).OrderByDescending(d => d.BusyPct).Select(d => $"  {d.Name}  {d.BusyPct:0}%  {Fmt.Rate(d.Bps)}")) +
            "\n\nMost I/O (file + network + pipes, so it can exceed the disk rate):\n  " +
            string.Join(",  ", s.Groups.OrderByDescending(g => g.IoBps).Take(3).Select(g => $"{g.Name} {Fmt.Rate(g.IoBps)}")));

        // NET: bar = share of the link in use (busier direction); value = OK / DOWN; text = speeds + latency.
        double linkBytes = s.NetLinkBps / 8;
        double netPct = linkBytes > 0 ? 100 * Math.Max(s.NetDownBps, s.NetUpBps) / linkBytes : 0;
        bool netDown = !s.NetOnline;
        netRow.Update(netDown ? 0 : netPct,
            netDown ? (s.NetLink ? "internet not answering" : "no connection")
                    : $"↓ {Fmt.Mbps(s.NetDownBps)}  ↑ {Fmt.Mbps(s.NetUpBps)}" + (s.NetLatencyMs is int ms ? $"  ·  {ms} ms" : "") + (s.NetDnsSlow ? "  ·  slow DNS" : ""),
            highlight: netDown || s.NetDnsSlow, extraBrush: netDown ? Theme.Red : s.NetDnsSlow ? Theme.Amber : null,
            valueText: netDown ? "DOWN" : s.NetDnsSlow ? "SLOW" : "OK", valueBrush: netDown ? Theme.Red : s.NetDnsSlow ? Theme.Amber : Theme.Green);
        netRow.SetTip(netDown
            ? (s.NetLink ? $"{s.NetKind} {s.NetName} is connected, but connections to public addresses (1.1.1.1, 8.8.8.8, 9.9.9.9) are failing.\nLikely the router, the modem, or your provider."
                         : "No network adapter with a route to the internet is up.")
            : $"Internet is answering{(s.NetLatencyMs is int l ? $" ({l} ms to the nearest of 1.1.1.1 / 8.8.8.8 / 9.9.9.9)" : "")}.\n" +
              (s.NetDnsMs is int dn ? $"Name lookups (DNS): {dn} ms{(s.NetDnsSlow ? "  <- slow: sites will hang or fail to load. Check for a dead VPN adapter or a bad DNS server." : "")}\n" : "") +
              $"Adapter: {s.NetKind} {s.NetName}{(s.NetLinkBps > 0 ? $", link speed {Fmt.Mbps(s.NetLinkBps / 8)}" : "")}\n" +
              $"Now: down {Fmt.Mbps(s.NetDownBps)}, up {Fmt.Mbps(s.NetUpBps)} (everything through this adapter, not only the internet).\n\n" +
              "Most I/O (file + network + pipes):\n  " + string.Join(",  ", s.Groups.OrderByDescending(g => g.IoBps).Take(3).Select(g => $"{g.Name} {Fmt.Rate(g.IoBps)}")));

        RenderApps(s);
        RenderMachine(s);
        UpdateTray(level, top?.Text ?? "PerfWidget: all clear");
    }

    static string AutoMetric(string bottleneck) => bottleneck switch
    {
        "cpu" => "cpu", "gpu" or "vram" => "gpu", "disk" => "io", _ => "ram",
    };

    void RenderApps(Snapshot s)
    {
        string metric = sortMode == "auto" ? AutoMetric(s.Bottleneck) : sortMode;
        SortLabel.Text = $"{MetricLabel[metric]}{(sortMode == "auto" ? " · auto" : "")} ▾";

        var groups = s.Groups.OrderByDescending(g => AppRow.Metric(g, metric)).ThenByDescending(g => g.Ram)
                             .Take(Math.Max(1, settings.AppRows)).ToList();
        double maxIo = Math.Max(1, s.Groups.Count > 0 ? s.Groups.Max(g => g.IoBps) : 1);

        var keys = groups.Select(g => g.Key).ToList();
        if (!keys.SequenceEqual(shownKeys))
        {
            AppList.Children.Clear();
            foreach (var k in keys)
            {
                if (!appRows.TryGetValue(k, out var row)) appRows[k] = row = new AppRow();
                AppList.Children.Add(row.Root);
            }
            shownKeys = keys;
        }
        foreach (var g in groups)
        {
            double share = metric switch
            {
                "cpu" => g.CpuPct / 100,
                "gpu" => g.GpuPct / 100,
                "io" => g.IoBps / maxIo,
                _ => s.RamTotal > 0 ? (double)g.Ram / s.RamTotal : 0,
            };
            appRows[g.Key].Update(g, metric, share);
        }
    }

    void RenderMachine(Snapshot s)
    {
        specCpu.Set(MachineText.Cpu(s), MachineText.CpuClock(s));
        specCpu.SetTip(MachineText.CpuTip(s));
        specRam.Set(MachineText.Ram(s));
        specRam.SetTip(MachineText.RamTip(s));
        specGpu.Set(MachineText.Gpu(s));
        specGpu.SetTip($"{s.GpuName}" + (s.VramTotal > 0 ? $"\n{Fmt.Bytes(s.VramTotal)} of video memory" : ""));
        MachineHeader.ToolTip = MachineText.FooterTip(s);

        var names = s.Drives.Select(d => d.Name).ToList();
        if (!names.SequenceEqual(shownDrives))
        {
            while (MachinePanel.Children.Count > 3) MachinePanel.Children.RemoveAt(3);
            foreach (var n in names)
            {
                if (!driveRows.TryGetValue(n, out var row)) driveRows[n] = row = new SpecRow(n, bar: true);
                MachinePanel.Children.Add(row.Root);
            }
            shownDrives = names;
        }
        foreach (var d in s.Drives)
        {
            var row = driveRows[d.Name];
            row.SetDrive(MachineText.DriveUsedPct(d), MachineText.DriveLevel(d), Fmt.Bytes(d.Free), MachineText.DriveRest(d));
            row.SetTip(MachineText.DriveTip(s, d));
        }
    }
}
