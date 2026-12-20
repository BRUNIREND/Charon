using System.IO;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Windows;
using System.Windows.Data;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Charon.Core;

namespace Charon;

public partial class MainWindow : Window
{
    readonly ObservableCollection<CleanTarget> _items = new();
    readonly bool _admin = new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator);
    bool _busy;      // ferrying: nothing else may be touched
    bool _scanning;  // measuring: the list is live, found items can already be ferried
    bool Working => _busy || _scanning;
    bool _autoCheck = true; // "select none" during a scan also covers items that are yet to appear
    readonly List<CleanTarget> _pending = new(); // not measured yet
    CancellationTokenSource _scanCts = new();
    Task _scan = Task.CompletedTask;
    readonly List<string> _manual = new();
    readonly PhraseTicker _phrases;
    readonly Storyboard _coin;
    readonly DispatcherTimer _coinCalm = new() { Interval = TimeSpan.FromSeconds(1.6) };

    public MainWindow()
    {
        InitializeComponent();

        _phrases = new PhraseTicker(PhraseText);
        _coin = (Storyboard)FindResource("CoinLife");
        _coin.Begin(this, true);
        _coinCalm.Tick += (_, _) => { _coinCalm.Stop(); _coin.SetSpeedRatio(this, Working ? 2.2 : 1); };

        var view = CollectionViewSource.GetDefaultView(_items);
        view.GroupDescriptions.Add(new PropertyGroupDescription(nameof(CleanTarget.Group)));
        TargetsList.ItemsSource = view;

        AdminPanel.Visibility = _admin ? Visibility.Collapsed : Visibility.Visible;
        if (_admin) Title += " (администратор)";

        SourceInitialized += (_, _) => DarkTitleBar();
        MapPage.SendToFerry += AddManual;
        AsphodelPage.Changed += () =>
            NavMeadow.Content = AsphodelPage.TotalBytes > 0 ? $"🌾  Луга · {Format.Size(AsphodelPage.TotalBytes)}" : "🌾  Луга";

        Loaded += async (_, _) =>
        {
            UpdateDisk();
            await Task.Run(Asphodel.PurgeExpired); // what waited 7 days goes to Lethe
            await AsphodelPage.ReloadAsync();
            await StartScan(FullScanAsync);
        };
    }

    // ---------------- Scan ----------------

    /// <summary>Only one scan runs at a time; <see cref="StopScanAsync"/> ends it early.</summary>
    Task StartScan(Func<CancellationToken, Task> scan)
    {
        _scanCts = new CancellationTokenSource();
        return _scan = Run(_scanCts.Token);

        async Task Run(CancellationToken ct)
        {
            _scanning = true;
            UpdateState();
            try { await scan(ct); }
            catch (OperationCanceledException) { }
            finally
            {
                _scanning = false;
                UpdateState();
            }
        }
    }

    /// <summary>Whatever was not measured yet stays in <see cref="_pending"/>.</summary>
    async Task StopScanAsync()
    {
        _scanCts.Cancel();
        await _scan;
    }

    async Task FullScanAsync(CancellationToken ct)
    {
        StatusText.Text = EmptyText.Text = "Харон осматривает берег…";
        EmptyText.Visibility = Visibility.Visible;
        WorkBar.IsIndeterminate = true;
        Ferry.Mode = FerryMode.Searching;
        _phrases.Start(Flavor.Search);
        _items.Clear();
        _pending.Clear();
        _autoCheck = true;
        try
        {
            _pending.AddRange(await Task.Run(() => Catalog.Build(_admin)));
            _manual.RemoveAll(p => !Directory.Exists(p) && !File.Exists(p));
            AddMissingManual();
            await MeasurePendingAsync(ct);
        }
        finally
        {
            if (!ct.IsCancellationRequested)
            {
                Ferry.Mode = FerryMode.Idle;
                _phrases.Stop(Flavor.Pick(Flavor.Idle));
            }
        }
    }

    /// <summary>Measures <see cref="_pending"/> and shows every item as soon as it is ready.</summary>
    async Task MeasurePendingAsync(CancellationToken ct)
    {
        var targets = _pending.ToList();
        WorkBar.IsIndeterminate = false;
        WorkBar.Maximum = Math.Max(1, targets.Count);
        WorkBar.Value = 0;
        int done = 0;

        using var gate = new SemaphoreSlim(4);
        await Task.WhenAll(targets.Select(async t =>
        {
            await gate.WaitAsync(ct);
            try
            {
                var (bytes, files) = await Task.Run(() => MeasureTarget(t, ct), ct);
                ct.ThrowIfCancellationRequested();
                t.Bytes = bytes;
                t.Files = files;
                _pending.Remove(t);
                Place(t);
                WorkBar.Value = ++done;
                StatusText.Text = $"Проверено {done} из {targets.Count} · готовое можно переправлять";
            }
            finally { gate.Release(); }
        }));

        long cleanable = _items.Where(i => i.CanClean).Sum(i => i.Bytes);
        EmptyText.Text = "Берег чист. Харону нечего везти.";
        EmptyText.Visibility = _items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        StatusText.Text = $"Можно переправить до {Format.Size(cleanable)}. Зелёное — без последствий, жёлтое — посмотри глазами.";
    }

    /// <summary>Puts a measured item where it belongs: by group, then by size. Empty ones are not shown.</summary>
    void Place(CleanTarget t)
    {
        if (_items.Contains(t))
        {
            if (t.Bytes == 0) _items.Remove(t);
            UpdateSelected();
            return;
        }
        if (t.Bytes == 0) return;

        t.IsChecked = _autoCheck && t.DefaultChecked && t.CanClean;
        t.CheckedChanged += (_, _) => UpdateSelected();
        int order = Catalog.GroupOrder(t.Group), at = 0;
        while (at < _items.Count)
        {
            int other = Catalog.GroupOrder(_items[at].Group);
            if (other > order || (other == order && _items[at].Bytes < t.Bytes)) break;
            at++;
        }
        _items.Insert(at, t);
        EmptyText.Visibility = Visibility.Collapsed;
        UpdateSelected();
    }

    static (long bytes, int files) MeasureTarget(CleanTarget t, CancellationToken ct)
    {
        if (t.IsRecycleBin) return FileOps.QueryRecycleBin();
        long b = 0;
        int n = 0;
        foreach (var p in t.Paths)
        {
            var (pb, pn) = FileOps.Measure(p, t.MinAge, ct);
            t.PathBytes[p] = pb;
            b += pb;
            n += pn;
        }
        return (b, n);
    }

    /// <summary>Queues what came from the map and is neither shown nor waiting yet.</summary>
    void AddMissingManual()
    {
        var known = _items.Concat(_pending).Where(t => t.Group == Catalog.FromMap).SelectMany(t => t.Paths)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        _pending.InsertRange(0, _manual.Where(p => !known.Contains(p)).Select(Catalog.Manual));
    }

    /// <summary>After a trip only the ferried items and those sharing folders with them can have changed.</summary>
    void QueueChanged(List<CleanTarget> ferried)
    {
        var paths = ferried.SelectMany(t => t.Paths).ToList();
        foreach (var t in _items.Where(t => !_pending.Contains(t)).ToList())
        {
            bool own = ferried.Contains(t);
            if (own) t.IsChecked = t.DefaultChecked && t.CanClean;
            if (own || t.Paths.Any(p => paths.Any(q => FileOps.Overlaps(p, q)))) _pending.Add(t);
        }
        _manual.RemoveAll(p => !Directory.Exists(p) && !File.Exists(p));
        AddMissingManual();
    }

    // ---------------- Clean ----------------

    async void Clean_Click(object sender, RoutedEventArgs e)
    {
        var selected = _items.Where(i => i.IsChecked && i.CanClean).ToList();
        if (selected.Count == 0 || _busy) return;

        bool lethe = LetheBox.IsChecked == true;
        bool ToMeadow(CleanTarget t) => !lethe && t.Risk == Risk.Review && !t.KeepRoot && !t.IsRecycleBin;

        long sum = selected.Sum(i => i.Bytes);
        var meadow = selected.Where(ToMeadow).ToList();
        var direct = selected.Where(t => !ToMeadow(t)).ToList();
        string msg;
        if (meadow.Count == 0)
            msg = $"Удалить безвозвратно {Format.Size(sum)}?\n\nЭто билет в один конец — прямо в Лету.";
        else
        {
            msg = $"Переправить {Format.Size(sum)}?\n\n";
            if (direct.Count > 0) msg += $"🌊  В Лету (навсегда): {Format.Size(direct.Sum(t => t.Bytes))} — кэши и прочее, что пересоздаётся само.\n\n";
            msg += $"🌾  На Асфоделевы луга (7 дней, можно вернуть): {Format.Size(meadow.Sum(t => t.Bytes))}:\n"
                 + string.Join("\n", meadow.Take(12).Select(t => "•  " + t.Title));
            if (meadow.Count > 12) msg += $"\n…и ещё {meadow.Count - 12}";
            msg += "\n\nМесто от лугов освободится, когда они уплывут в Лету.";
        }
        if (lethe && selected.Any(t => t.Risk == Risk.Review))
            msg += "\n\n⚠  Включено «Сразу в Лету»: пункты «проверь» тоже удалятся навсегда.";
        if (MessageBox.Show(this, msg, "Переправа через Стикс", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
            return;

        _busy = true;
        UpdateState();
        await StopScanAsync();
        StatusText.Text = "Переправляю…";
        Ferry.Cargo = selected.Count;
        Ferry.Mode = FerryMode.Ferrying;
        _phrases.Start(Flavor.Ferry);
        var trip = Stopwatch.StartNew();
        long before = FreeBytes();
        WorkBar.IsIndeterminate = false;
        WorkBar.Maximum = selected.Count;
        WorkBar.Value = 0;

        AsphodelBatch? batch = null;
        long buried = 0;
        int stuck = 0;
        int i = 0;
        foreach (var t in selected)
        {
            StatusText.Text = $"Переправляю: {t.Title}";
            bool toMeadow = ToMeadow(t);
            await Task.Run(() =>
            {
                if (t.IsRecycleBin) { FileOps.EmptyRecycleBin(); return; }
                foreach (var p in t.Paths)
                {
                    if (toMeadow && Asphodel.SameVolume(p))
                    {
                        batch ??= Asphodel.BeginBatch($"Переправа {DateTime.Now:dd.MM HH:mm}");
                        long r = Asphodel.Bury(batch, p, t.PathBytes.TryGetValue(p, out var known) ? known : null);
                        if (r > 0) buried += r;
                        else if (r < 0) stuck++;
                    }
                    else FileOps.Delete(p, t.MinAge, t.KeepRoot, CancellationToken.None);
                }
            });
            WorkBar.Value = ++i;
            Ferry.Cargo = selected.Count - i;
        }

        long freed = Math.Max(0, FreeBytes() - before);
        var summary = buried > 0
            ? $"Харон увёз {Format.Size(freed)} в Лету, ещё {Format.Size(buried)} ждут на Асфоделевых лугах."
            : $"Переправа завершена. Харон увёз {Format.Size(freed)}.";
        _phrases.Stop(summary);
        UpdateDisk();
        await AsphodelPage.ReloadAsync();

        var report = $"Освобождено: {Format.Size(freed)}.";
        if (buried > 0) report += $"\nНа Асфоделевых лугах: {Format.Size(buried)} — вкладка «Луга», 7 дней можно вернуть.";
        if (stuck > 0) report += $"\n\nНе удалось увезти на луга: {stuck} (заняты программой) — они остались на месте.";
        report += "\n\nФайлы, занятые открытыми программами, остаются на берегу — закрой программу и запусти ещё раз.";
        QueueChanged(selected);
        _busy = false; // together with the next line: nothing may start in between
        var refresh = StartScan(MeasurePendingAsync); // goes on behind the report
        FinishCrossing(trip.Elapsed);
        MessageBox.Show(this, report, "Charon", MessageBoxButton.OK, MessageBoxImage.Information);
        await refresh;
    }

    /// <summary>Charon finishes at least one crossing — he has a reputation to keep. Nobody waits for him.</summary>
    async void FinishCrossing(TimeSpan elapsed)
    {
        var rest = TimeSpan.FromSeconds(4.5) - elapsed;
        if (rest > TimeSpan.Zero) await Task.Delay(rest);
        if (!_busy && Ferry.Mode == FerryMode.Ferrying) Ferry.Mode = FerryMode.Idle;
    }

    /// <summary>The disk map hands something to Charon.</summary>
    void AddManual(DNode node)
    {
        var path = node.FullPath;
        if (_manual.Contains(path, StringComparer.OrdinalIgnoreCase)) return;
        _manual.Add(path);
        if (_busy) return; // will be picked up right after the trip

        var t = Catalog.Manual(path);
        t.Bytes = node.Size;
        Place(t);
        t.IsChecked = true;
        _phrases.Show($"Харон принял груз: {Path.GetFileName(path.TrimEnd('\\'))}");
    }

    // ---------------- UI helpers ----------------

    void UpdateState()
    {
        ScanButton.IsEnabled = !Working;
        SafeButton.IsEnabled = NoneButton.IsEnabled = TargetsList.IsEnabled = !_busy;
        WorkBar.Visibility = Working ? Visibility.Visible : Visibility.Hidden;
        _coin.SetSpeedRatio(this, Working ? 2.2 : 1);
        UpdateSelected();
    }

    void UpdateSelected()
    {
        long sel = _items.Where(i => i.IsChecked && i.CanClean).Sum(i => i.Bytes);
        SelectedText.Text = $"Выбрано: {Format.Size(sel)}";
        AfterText.Text = $"{Format.Size(FreeBytes() + sel)} свободно";
        CleanButton.IsEnabled = !_busy && sel > 0;
    }

    static DriveInfo SystemDrive() => new(Path.GetPathRoot(Environment.SystemDirectory) ?? "C:\\");

    static long FreeBytes()
    {
        try { return SystemDrive().AvailableFreeSpace; }
        catch { return 0; }
    }

    void UpdateDisk()
    {
        try
        {
            var d = SystemDrive();
            long total = d.TotalSize, free = d.AvailableFreeSpace, used = total - free;
            double pct = total > 0 ? used * 100.0 / total : 0;
            DiskTitle.Text = $"Диск {d.Name.TrimEnd('\\')}";
            FreeText.Text = Format.Size(free);
            DiskDetail.Text = $"занято {Format.Size(used)} из {Format.Size(total)} · {pct:0}%";
            DiskBar.Value = pct;
            DiskBar.Foreground = (Brush)FindResource(pct >= 90 ? "DangerBrush" : pct >= 75 ? "ReviewBrush" : "StyxBrush");
        }
        catch { }
    }

    void Coin_Click(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        _coin.SetSpeedRatio(this, 5);
        _coinCalm.Stop();
        _coinCalm.Start();
        if (!Working) _phrases.Show(Flavor.Pick(Flavor.Coin));
    }

    async void Nav_Checked(object sender, RoutedEventArgs e)
    {
        if (CleanPage == null || MapPage == null || AsphodelPage == null) return; // fires during InitializeComponent
        CleanPage.Visibility = ReferenceEquals(sender, NavClean) ? Visibility.Visible : Visibility.Collapsed;
        MapPage.Visibility = ReferenceEquals(sender, NavMap) ? Visibility.Visible : Visibility.Collapsed;
        AsphodelPage.Visibility = ReferenceEquals(sender, NavMeadow) ? Visibility.Visible : Visibility.Collapsed;
        if (ReferenceEquals(sender, NavMeadow)) await AsphodelPage.ReloadAsync();
    }

    void SelectSafe_Click(object sender, RoutedEventArgs e)
    {
        _autoCheck = true;
        foreach (var t in _items) t.IsChecked = t.CanClean && t.Risk == Risk.Safe;
    }

    void SelectNone_Click(object sender, RoutedEventArgs e)
    {
        _autoCheck = false;
        foreach (var t in _items) t.IsChecked = false;
    }

    async void Rescan_Click(object sender, RoutedEventArgs e)
    {
        if (Working) return;
        UpdateDisk();
        await StartScan(FullScanAsync);
    }

    void Open_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not CleanTarget t || t.OpenPath is not { } path) return;
        try
        {
            var args = File.Exists(path) ? $"/select,\"{path}\"" : t.IsRecycleBin ? path : $"\"{path}\"";
            Process.Start(new ProcessStartInfo("explorer.exe", args) { UseShellExecute = true });
        }
        catch { }
    }

    void Admin_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var exe = Environment.ProcessPath;
            if (exe == null) return;
            Process.Start(new ProcessStartInfo(exe) { UseShellExecute = true, Verb = "runas" });
            Application.Current.Shutdown();
        }
        catch (Win32Exception) { /* user said no */ }
    }

    // ---------------- Dark title bar (Win10 20H1+ / Win11) ----------------

    [DllImport("dwmapi.dll")]
    static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    void DarkTitleBar()
    {
        try
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            int on = 1;
            DwmSetWindowAttribute(hwnd, 20, ref on, sizeof(int)); // DWMWA_USE_IMMERSIVE_DARK_MODE
            int caption = 0x00140B12;                              // #120B14 as COLORREF (BGR)
            DwmSetWindowAttribute(hwnd, 35, ref caption, sizeof(int)); // DWMWA_CAPTION_COLOR (Win11)
        }
        catch { }
    }
}
