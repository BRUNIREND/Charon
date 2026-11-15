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
    bool _busy;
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
        _coinCalm.Tick += (_, _) => { _coinCalm.Stop(); _coin.SetSpeedRatio(this, _busy ? 2.2 : 1); };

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
            await ScanAsync();
        };
    }

    // ---------------- Scan ----------------

    async Task ScanAsync(string? finalPhrase = null)
    {
        if (_busy) return;
        SetBusy(true, "Харон осматривает берег…");
        Ferry.Mode = FerryMode.Searching;
        _phrases.Start(Flavor.Search);
        _items.Clear();
        EmptyText.Text = "Харон осматривает берег…";
        EmptyText.Visibility = Visibility.Visible;

        try
        {
            var targets = await Task.Run(() => Catalog.Build(_admin));
            _manual.RemoveAll(p => !Directory.Exists(p) && !File.Exists(p));
            targets.InsertRange(0, _manual.Select(Catalog.Manual));

            WorkBar.IsIndeterminate = false;
            WorkBar.Maximum = Math.Max(1, targets.Count);
            WorkBar.Value = 0;
            int done = 0;

            using var gate = new SemaphoreSlim(4);
            var jobs = targets.Select(async t =>
            {
                await gate.WaitAsync();
                try
                {
                    var (bytes, files) = await Task.Run(() => MeasureTarget(t));
                    t.Bytes = bytes;
                    t.Files = files;
                }
                finally
                {
                    gate.Release();
                    done++;
                    WorkBar.Value = done;
                    StatusText.Text = $"Проверено {done} из {targets.Count}: {t.Title}";
                }
            }).ToList();
            await Task.WhenAll(jobs);

            foreach (var t in targets
                         .Where(t => t.Bytes > 0)
                         .OrderBy(t => Catalog.GroupOrder(t.Group))
                         .ThenByDescending(t => t.Bytes))
            {
                t.IsChecked = t.DefaultChecked && t.CanClean;
                t.CheckedChanged += (_, _) => UpdateSelected();
                _items.Add(t);
            }

            long cleanable = _items.Where(i => i.CanClean).Sum(i => i.Bytes);
            EmptyText.Text = "Берег чист. Харону нечего везти.";
            EmptyText.Visibility = _items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            StatusText.Text = $"Можно переправить до {Format.Size(cleanable)}. Зелёное — без последствий, жёлтое — посмотри глазами.";
        }
        finally
        {
            SetBusy(false);
            UpdateSelected();
            Ferry.Mode = FerryMode.Idle;
            _phrases.Stop(finalPhrase ?? Flavor.Pick(Flavor.Idle));
        }
    }

    static (long bytes, int files) MeasureTarget(CleanTarget t)
    {
        if (t.IsRecycleBin) return FileOps.QueryRecycleBin();
        long b = 0;
        int n = 0;
        foreach (var p in t.Paths)
        {
            var (pb, pn) = FileOps.Measure(p, t.MinAge, CancellationToken.None);
            b += pb;
            n += pn;
        }
        return (b, n);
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

        SetBusy(true, "Переправляю…");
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
                        long r = Asphodel.Bury(batch, p);
                        if (r > 0) buried += r;
                        else if (r < 0) stuck++;
                    }
                    else FileOps.Delete(p, t.MinAge, t.KeepRoot, CancellationToken.None);
                }
            });
            WorkBar.Value = ++i;
            Ferry.Cargo = selected.Count - i;
        }

        // let Charon finish at least one crossing — he has a reputation to keep
        var minTrip = TimeSpan.FromSeconds(4.5);
        if (trip.Elapsed < minTrip) await Task.Delay(minTrip - trip.Elapsed);

        long freed = Math.Max(0, FreeBytes() - before);
        SetBusy(false);
        Ferry.Mode = FerryMode.Idle;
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
        MessageBox.Show(this, report, "Charon", MessageBoxButton.OK, MessageBoxImage.Information);
        await ScanAsync(summary);
    }

    /// <summary>The disk map hands something to Charon.</summary>
    void AddManual(DNode node)
    {
        var path = node.FullPath;
        if (_manual.Contains(path, StringComparer.OrdinalIgnoreCase)) return;
        _manual.Add(path);
        if (_busy) return; // will be picked up by the next scan

        var t = Catalog.Manual(path);
        t.Bytes = node.Size;
        t.IsChecked = true;
        t.CheckedChanged += (_, _) => UpdateSelected();
        _items.Insert(0, t);
        EmptyText.Visibility = Visibility.Collapsed;
        UpdateSelected();
        _phrases.Show($"Харон принял груз: {Path.GetFileName(path.TrimEnd('\\'))}");
    }

    // ---------------- UI helpers ----------------

    void SetBusy(bool busy, string? status = null)
    {
        _busy = busy;
        ScanButton.IsEnabled = SafeButton.IsEnabled = NoneButton.IsEnabled = !busy;
        TargetsList.IsEnabled = !busy;
        WorkBar.Visibility = busy ? Visibility.Visible : Visibility.Hidden;
        if (status != null) StatusText.Text = status;
        _coin.SetSpeedRatio(this, busy ? 2.2 : 1);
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
        if (!_busy) _phrases.Show(Flavor.Pick(Flavor.Coin));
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
        foreach (var t in _items) t.IsChecked = t.CanClean && t.Risk == Risk.Safe;
    }

    void SelectNone_Click(object sender, RoutedEventArgs e)
    {
        foreach (var t in _items) t.IsChecked = false;
    }

    async void Rescan_Click(object sender, RoutedEventArgs e)
    {
        UpdateDisk();
        await ScanAsync();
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
