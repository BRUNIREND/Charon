using System.IO;
using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace Charon.Core;

/// <summary>Safe = regenerates by itself. Review = your data/your call. Info = shown only, cleaned elsewhere.</summary>
public enum Risk { Safe, Review, Info }

public sealed class CleanTarget : INotifyPropertyChanged
{
    public required string Group { get; init; }
    public required string Title { get; init; }
    public string Description { get; init; } = "";
    public string? Hint { get; init; }
    public Risk Risk { get; init; } = Risk.Safe;
    public List<string> Paths { get; init; } = new();
    /// <summary>Size of each path as of the last scan, so a trip to the meadows need not measure again.</summary>
    public Dictionary<string, long> PathBytes { get; } = new();
    /// <summary>Only files older than this are touched.</summary>
    public TimeSpan MinAge { get; init; } = TimeSpan.Zero;
    /// <summary>true: empty the folder but keep it. false: remove the folder itself too.</summary>
    public bool KeepRoot { get; init; } = true;
    public bool IsRecycleBin { get; init; }
    public bool Blocked { get; init; }

    bool? _defaultChecked;
    public bool DefaultChecked { get => _defaultChecked ?? Risk == Risk.Safe; init => _defaultChecked = value; }

    public bool CanClean => Risk != Risk.Info && !Blocked;
    public string RiskKey => Risk.ToString();
    public string RiskText => Risk switch
    {
        Risk.Safe => "безопасно",
        Risk.Review => "проверь",
        _ => "вручную",
    };

    public string? OpenPath => IsRecycleBin
        ? "shell:RecycleBinFolder"
        : Paths.FirstOrDefault(p => Directory.Exists(p) || File.Exists(p));

    long _bytes;
    public long Bytes
    {
        get => _bytes;
        set { _bytes = value; On(); On(nameof(SizeText)); }
    }

    int _files;
    public int Files { get => _files; set { _files = value; On(); } }

    public string SizeText => Format.Size(Bytes);

    bool _checked;
    public bool IsChecked
    {
        get => _checked;
        set
        {
            if (_checked == value) return;
            _checked = value;
            On();
            CheckedChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public event EventHandler? CheckedChanged;
    public event PropertyChangedEventHandler? PropertyChanged;
    void On([CallerMemberName] string? name = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

public static class Format
{
    static readonly string[] Units = { "Б", "КБ", "МБ", "ГБ", "ТБ" };

    public static string Size(long bytes)
    {
        double v = bytes;
        int i = 0;
        while (v >= 1024 && i < Units.Length - 1) { v /= 1024; i++; }
        return i == 0 ? $"{bytes} Б" : $"{v:0.#} {Units[i]}";
    }
}
