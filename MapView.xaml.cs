using System.IO;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Security.Principal;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Charon.Core;

namespace Charon;

public partial class MapView : UserControl
{
    public sealed record DriveRow(string Root, string Label, string Free);
    public sealed record ChildRow(DNode Node, string Display, string SizeText, double Percent, string PercentText, Brush Swatch);
    public sealed record ExtRow(string Ext, string SizeText, string CountText, Brush Swatch);

    static readonly Color[] Palette =
    {
        C(0x4E, 0x79, 0xA7), C(0xF2, 0x8E, 0x2B), C(0xE1, 0x57, 0x59), C(0x76, 0xB7, 0xB2), C(0x59, 0xA1, 0x4F),
        C(0xED, 0xC9, 0x48), C(0xB0, 0x7A, 0xA1), C(0xFF, 0x9D, 0xA7), C(0x9C, 0x75, 0x5F), C(0x2E, 0x86, 0xAB),
        C(0x86, 0xBB, 0xD8), C(0xC4, 0x45, 0x36), C(0x7D, 0x5B, 0xA6), C(0x55, 0xA6, 0x30), C(0xE7, 0x6F, 0x51),
        C(0x2A, 0x9D, 0x8F), C(0xE9, 0xC4, 0x6A), C(0x8A, 0xB1, 0x7D), C(0xD6, 0x6B, 0xA0), C(0x5C, 0x6B, 0xC0),
    };
    static Color C(byte r, byte g, byte b) => Color.FromRgb(r, g, b);
    static Brush Frozen(Color c) { var b = new SolidColorBrush(c); b.Freeze(); return b; }

    static readonly Brush OtherBrush = Frozen(C(0x55, 0x48, 0x5E));
    static readonly Brush AggBrush = Frozen(C(0x3A, 0x2C, 0x40));
    static readonly Brush DirSwatch = Frozen(C(0xE8, 0xB6, 0x5C));

    readonly Dictionary<string, Brush> _extBrushes = new();
    readonly StrongBox<long> _counter = new();
    readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(200) };
    ScanResult? _res;
    DNode? _current;
    bool _busy, _fromMap;
    readonly PhraseTicker _phrases;

    static bool IsAdmin => new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator);

    public MapView()
    {
        InitializeComponent();
        _phrases = new PhraseTicker(MapPhrase);
        Map.ColorOf = ColorOf;
        Map.HoverChanged += n => HoverText.Text = n == null ? (_current != null ? Describe(_current) : "") : Describe(n);
        Map.CellClicked += n =>
        {
            _fromMap = true;
            var top = TopChild(n);
            ChildList.SelectedItem = ChildList.Items.Cast<ChildRow>().FirstOrDefault(r => r.Node == top);
            if (ChildList.SelectedItem != null) ChildList.ScrollIntoView(ChildList.SelectedItem);
            Map.Selected = n;
            _fromMap = false;
        };
        Map.CellDoubleClicked += n =>
        {
            if (TopChild(n) is { IsDir: true } t) Navigate(t);
        };
        Map.CellRightClicked += ShowMenu;
        _timer.Tick += (_, _) => ScanStatus.Text = $"Сканирую… {_counter.Value:N0}";

        LoadDrives();
        ModeText.Text = IsAdmin ? "⚡ MFT-режим: секунды на весь диск" : "Обычный режим · запусти от админа для MFT ⚡";
    }

    void LoadDrives()
    {
        var rows = new List<DriveRow>();
        foreach (var d in DriveInfo.GetDrives())
        {
            try
            {
                if (d.IsReady && d.DriveType == DriveType.Fixed)
                    rows.Add(new DriveRow(d.Name, d.Name.TrimEnd('\\'), $"{Format.Size(d.AvailableFreeSpace)} своб."));
            }
            catch { }
        }
        Drives.ItemsSource = rows;
    }

    async void Drive_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || (sender as FrameworkElement)?.Tag is not DriveRow d) return;
        _busy = true;
        Drives.IsEnabled = false;
        _counter.Value = 0;
        _timer.Start();

        _res = null;
        _current = null;
        Map.SetRoot(null);
        ChildList.ItemsSource = null;
        ExtList.ItemsSource = null;
        Crumbs.Children.Clear();
        UpButton.IsEnabled = false;
        ScanOverlay.Visibility = Visibility.Visible;
        MapFerry.Mode = FerryMode.Searching;
        _phrases.Start(Flavor.MapScan);

        string? fallback = null;
        try
        {
            bool admin = IsAdmin;
            var res = await Task.Run(() =>
            {
                if (admin)
                {
                    try { return MftScanner.Scan(d.Root, _counter, CancellationToken.None); }
                    catch (Exception ex) { fallback = ex.Message; }
                }
                return FsScanner.Scan(d.Root, _counter, CancellationToken.None);
            });
            _res = res;
            BuildPalette(res);
            Navigate(res.Root);
            ScanOverlay.Visibility = Visibility.Collapsed;
            _phrases.Stop("");
            ScanStatus.Text = $"{res.TotalFiles:N0} файлов за {res.Elapsed.TotalSeconds:0.0} с";
            ModeText.Text = res.Mode == "MFT"
                ? "⚡ Прочитано напрямую из MFT"
                : fallback != null ? $"Обычный режим (MFT не вышло: {fallback})" : "Обычный режим · запусти от админа для MFT ⚡";
        }
        catch (Exception ex)
        {
            _phrases.Stop("Харон заблудился: " + ex.Message);
            ScanStatus.Text = "";
        }
        finally
        {
            _timer.Stop();
            _busy = false;
            MapFerry.Mode = FerryMode.Idle;
            Drives.IsEnabled = true;
            GC.Collect();
        }
    }

    void BuildPalette(ScanResult res)
    {
        _extBrushes.Clear();
        var top = res.Exts.OrderByDescending(kv => kv.Value.Bytes).ToList();
        for (int i = 0; i < top.Count && i < Palette.Length; i++)
            _extBrushes[top[i].Key] = Frozen(Palette[i]);

        ExtList.ItemsSource = top.Take(80).Select(kv => new ExtRow(
            kv.Key.Length == 0 ? "(без расширения)" : kv.Key,
            Format.Size(kv.Value.Bytes),
            $"  · {kv.Value.Count:N0}",
            _extBrushes.TryGetValue(kv.Key, out var b) ? b : OtherBrush)).ToList();
    }

    Brush ColorOf(DNode n)
    {
        if (n.IsAggregate) return AggBrush;
        return _extBrushes.TryGetValue(n.Ext, out var b) ? b : OtherBrush;
    }

    void Navigate(DNode n)
    {
        _current = n;
        Map.SetRoot(n);

        double total = Math.Max(1, n.Size);
        ChildList.ItemsSource = (n.Children ?? new List<DNode>()).Take(500).Select(c =>
        {
            double pct = c.Size * 100.0 / total;
            string icon = c.IsDir ? "📁  " : c.IsAggregate ? "⋯  " : "";
            return new ChildRow(c, icon + c.Name, Format.Size(c.Size), pct, $"{pct:0.0}%", c.IsDir ? DirSwatch : ColorOf(c));
        }).ToList();

        Crumbs.Children.Clear();
        var chain = new List<DNode>();
        for (var x = n; x != null; x = x.Parent) chain.Add(x);
        chain.Reverse();
        var ghost = (Style)FindResource("GhostBtn");
        for (int i = 0; i < chain.Count; i++)
        {
            var node = chain[i];
            if (i > 0)
                Crumbs.Children.Add(new TextBlock
                {
                    Text = "›", Foreground = (Brush)FindResource("MutedBrush"),
                    VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(2, 0, 2, 0),
                });
            var btn = new Button
            {
                Style = ghost, Content = node.Name.TrimEnd('\\'), Padding = new Thickness(8, 4, 8, 4),
                Foreground = (Brush)FindResource(i == chain.Count - 1 ? "GoldBrush" : "TextBrush"),
            };
            btn.Click += (_, _) => Navigate(node);
            Crumbs.Children.Add(btn);
        }
        UpButton.IsEnabled = n.Parent != null;
        HoverText.Text = Describe(n);
    }

    static string Describe(DNode n)
    {
        var extra = n.IsDir ? $" · {n.Files:N0} файлов"
                  : n.IsAggregate ? $" · {n.Files:N0} файлов меньше 512 КБ"
                  : "";
        return $"{n.FullPath} — {Format.Size(n.Size)}{extra}";
    }

    DNode? TopChild(DNode n)
    {
        for (var x = n; x != null; x = x.Parent)
            if (x.Parent == _current) return x;
        return null;
    }

    void ShowMenu(DNode n)
    {
        var cm = new ContextMenu();
        var open = new MenuItem { Header = "Открыть в проводнике" };
        open.Click += (_, _) => OpenInExplorer(n);
        cm.Items.Add(open);
        var copy = new MenuItem { Header = "Скопировать путь" };
        copy.Click += (_, _) => { try { Clipboard.SetText(n.FullPath); } catch { } };
        cm.Items.Add(copy);
        if (TopChild(n) is { IsDir: true } t)
        {
            var go = new MenuItem { Header = $"Войти в «{t.Name}»" };
            go.Click += (_, _) => Navigate(t);
            cm.Items.Add(go);
        }
        cm.IsOpen = true;
    }

    static void OpenInExplorer(DNode n)
    {
        try
        {
            var path = n.FullPath;
            var args = !n.IsDir && !n.IsAggregate && File.Exists(path) ? $"/select,\"{path}\"" : $"\"{path}\"";
            Process.Start(new ProcessStartInfo("explorer.exe", args) { UseShellExecute = true });
        }
        catch { }
    }

    void ChildList_DoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (ChildList.SelectedItem is ChildRow { Node.IsDir: true } r) Navigate(r.Node);
    }

    void ChildList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_fromMap) return;
        if (ChildList.SelectedItem is ChildRow r) Map.Selected = r.Node;
    }

    void Up_Click(object sender, RoutedEventArgs e)
    {
        if (_current?.Parent is { } p) Navigate(p);
    }
}
