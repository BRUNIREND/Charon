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
        Loaded += async (_, _) =>
        {
            UpdateDisk();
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

        long sum = selected.Sum(i => i.Bytes);
        var msg = $"Удалить безвозвратно {Format.Size(sum)}?\n\nКорзина не используется — это билет в один конец.";
        var review = selected.Where(i => i.Risk == Risk.Review).Select(i => "•  " + i.Title).ToList();
        if (review.Count > 0)
        {
            msg += "\n\nСреди выбранного есть пункты «проверь»:\n" + string.Join("\n", review.Take(14));
            if (review.Count > 14) msg += $"\n…и ещё {review.Count - 14}";
        }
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

        int i = 0;
        foreach (var t in selected)
        {
            StatusText.Text = $"Переправляю: {t.Title}";
            await Task.Run(() =>
            {
                if (t.IsRecycleBin) FileOps.EmptyRecycleBin();
                else foreach (var p in t.Paths) FileOps.Delete(p, t.MinAge, t.KeepRoot, CancellationToken.None);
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
        var summary = $"Переправа завершена. Харон увёз {Format.Size(freed)}.";
        _phrases.Stop(summary);
        UpdateDisk();
        MessageBox.Show(this,
            $"Переправлено: {Format.Size(freed)}.\n\nФайлы, занятые открытыми программами, остались на берегу — закрой программу и запусти ещё раз.",
            "Charon", MessageBoxButton.OK, MessageBoxImage.Information);
        await ScanAsync(summary);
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

    void Nav_Checked(object sender, RoutedEventArgs e)
    {
        if (CleanPage == null || MapPage == null) return; // fires during InitializeComponent
        bool map = ReferenceEquals(sender, NavMap);
        CleanPage.Visibility = map ? Visibility.Collapsed : Visibility.Visible;
        MapPage.Visibility = map ? Visibility.Visible : Visibility.Collapsed;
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
