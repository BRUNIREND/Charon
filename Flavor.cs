using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace Charon;

/// <summary>Charon's lines. Edit freely: "души" or "мусор" — pick your mythology.</summary>
public static class Flavor
{
    public static readonly string[] Idle =
    {
        "Харон ждёт у причала.",
        "Стикс сегодня спокоен.",
        "Лодка пуста. Обол на месте.",
        "Харон дремлет, но фонарь горит.",
        "Харон курит на причале. Не беспокоить.",
        "Харон наконец-то отдыхает.",
    };

    public static readonly string[] Search =
    {
        "Харон осматривает берег…",
        "Харон ищет заблудшие души…",
        "Харон светит фонарём в тёмные углы AppData…",
        "Харон вылавливает мусор из Стикса…",
        "Харон прислушивается к шёпоту кэша…",
        "Харон пересчитывает забытые гигабайты…",
        "Харон находит то, что лучше бы не находил…",
        "Харон вздыхает: опять node_modules…",
        "Харон заебался искать, но ищет…",
    };

    public static readonly string[] Ferry =
    {
        "Харон переправляет души…",
        "Харон переправляет мусор…",
        "Ещё одна лодка к берегам Аида…",
        "Кэш уплывает по водам Леты…",
        "Харон берёт обол и не задаёт вопросов…",
        "Из Аида не возвращаются. Даже временные файлы…",
        "Харон гребёт. Ты свободен…",
        "Харон уже заебался работать…",
        "Харон гребёт и тихо матерится…",
        "Харон думает о пенсии…",
        "Харон спрашивает, откуда у тебя столько кэша…",
        "Харон требует второй обол за переработку…",
    };

    public static readonly string[] MapScan =
    {
        "Харон составляет карту подземного царства…",
        "Харон обходит владения Аида…",
        "Харон читает древний свиток MFT…",
        "Харон меряет шагами Тартар…",
    };

    public static readonly string[] Coin =
    {
        "Обол принят.",
        "Харон кивает. Плата получена.",
        "Звенит обол. Лодка ждёт.",
    };

    static readonly Random Rng = new();
    public static string Pick(string[] pool) => pool[Rng.Next(pool.Length)];
}

/// <summary>Cycles random lines from a pool in a TextBlock with a soft fade.</summary>
public sealed class PhraseTicker
{
    readonly TextBlock _tb;
    readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(2.8) };
    readonly Random _rng = new();
    string[] _pool = Array.Empty<string>();
    int _last = -1;

    public PhraseTicker(TextBlock tb)
    {
        _tb = tb;
        _timer.Tick += (_, _) => Next();
    }

    public void Start(string[] pool)
    {
        _pool = pool;
        _last = -1;
        Next();
        _timer.Stop();
        _timer.Start();
    }

    public void Stop(string text)
    {
        _timer.Stop();
        Show(text);
    }

    void Next()
    {
        if (_pool.Length == 0) return;
        int i;
        do i = _rng.Next(_pool.Length);
        while (_pool.Length > 1 && i == _last);
        _last = i;
        Show(_pool[i]);
    }

    public void Show(string text)
    {
        _tb.Text = text;
        _tb.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(450)));
    }
}
