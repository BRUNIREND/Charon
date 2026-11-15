using System.Windows;
using System.Windows.Controls;
using Charon.Core;

namespace Charon;

public partial class AsphodelView : UserControl
{
    public sealed record EntryVM(AsphodelBatch Batch, AsphodelEntry Entry, string Path, string SizeText);
    public sealed record BatchVM(AsphodelBatch Batch, string Title, string Sub, string SizeText, List<EntryVM> Entries);

    /// <summary>Raised after every reload, so the window can update the nav badge.</summary>
    public event Action? Changed;
    public long TotalBytes { get; private set; }

    public AsphodelView()
    {
        InitializeComponent();
    }

    public async Task ReloadAsync()
    {
        var list = await Task.Run(Asphodel.List);
        TotalBytes = list.Sum(b => b.Bytes);
        Batches.ItemsSource = list.Select(b => new BatchVM(
            b, b.Title, Sub(b), Format.Size(b.Bytes),
            b.Entries.Select(e => new EntryVM(b, e, e.Original, Format.Size(e.Bytes))).ToList())).ToList();

        EmptyPanel.Visibility = list.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        PurgeAllButton.IsEnabled = list.Count > 0;
        Summary.Text = list.Count == 0
            ? "Сюда Харон кладёт то, что увёз из пунктов «проверь». Всё лежит 7 дней и пока не уплыло в Лету — можно вернуть."
            : $"На лугах {Format.Size(TotalBytes)} в {list.Count} переправах. Пока не уплыло в Лету — можно вернуть. Место на диске освободится после Леты.";
        Changed?.Invoke();
    }

    static string Sub(AsphodelBatch b)
    {
        int days = Math.Max(0, (int)Math.Ceiling((b.ExpiresUtc - DateTime.UtcNow).TotalDays));
        string when = days == 0 ? "уплывёт в Лету при следующем запуске" : $"в Лету через {days} дн.";
        return $"{b.CreatedUtc.ToLocalTime():dd.MM.yyyy HH:mm} · {b.Entries.Count} шт. · {when}";
    }

    Window? Owner => Window.GetWindow(this);

    async void Refresh_Click(object sender, RoutedEventArgs e) => await ReloadAsync();

    async void RestoreEntry_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not EntryVM vm) return;
        string? error = null;
        await Task.Run(() => Asphodel.Restore(vm.Batch, vm.Entry, out error));
        if (error != null) Warn(error);
        await ReloadAsync();
    }

    async void RestoreBatch_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not BatchVM vm) return;
        var errors = new List<string>();
        await Task.Run(() =>
        {
            foreach (var entry in vm.Batch.Entries.ToList())
                if (!Asphodel.Restore(vm.Batch, entry, out var err) && err != null) errors.Add(err);
        });
        if (errors.Count > 0) Warn(string.Join("\n", errors.Take(10)));
        await ReloadAsync();
    }

    async void PurgeBatch_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not BatchVM vm) return;
        if (!Confirm($"Отправить в Лету {vm.SizeText}? Оттуда уже не возвращаются.")) return;
        await Task.Run(() => Asphodel.Purge(vm.Batch));
        await ReloadAsync();
    }

    async void PurgeAll_Click(object sender, RoutedEventArgs e)
    {
        if (TotalBytes <= 0 && Batches.Items.Count == 0) return;
        if (!Confirm($"Отправить в Лету всё с лугов ({Format.Size(TotalBytes)})? Оттуда уже не возвращаются.")) return;
        await Task.Run(() =>
        {
            foreach (var b in Asphodel.List()) Asphodel.Purge(b);
        });
        await ReloadAsync();
    }

    bool Confirm(string text) =>
        MessageBox.Show(Owner!, text, "Лета", MessageBoxButton.YesNo, MessageBoxImage.Warning) == MessageBoxResult.Yes;

    void Warn(string text) =>
        MessageBox.Show(Owner!, "Харон не смог вернуть часть груза:\n\n" + text, "Асфоделевы луга",
            MessageBoxButton.OK, MessageBoxImage.Information);
}
