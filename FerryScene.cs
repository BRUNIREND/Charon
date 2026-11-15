using System.Diagnostics;
using System.Windows;
using System.Windows.Media;

namespace Charon;

public enum FerryMode { Idle, Searching, Ferrying }

/// <summary>
/// Pixel-art Styx: Charon in his boat.
/// Idle — dozes at the dock. Searching — rows along the river with a lantern and fishes out junk.
/// Ferrying — carries pages from the left shore to the right one, where they rise as souls.
/// </summary>
public sealed class FerryScene : FrameworkElement
{
    const double Px = 3;          // one art pixel in DIPs
    const int BoatW = 30;
    const int ShoreW = 14;

    static readonly string[] CharonSprite =
    {
        "....HHHH....",
        "...HHHHHH...",
        "..HHhhhhHH..",
        "..HhffffhH..",
        "..HhfefehH..",
        "..HhffffhH..",
        "...HhhhhH...",
        "..RrrggrrR..",
        ".RrrrrrrrrR.",
        ".RrrrrrrkkR.",
        ".RrrrrrrrrR.",
        ".RrrrrrrrrR.",
        "RrrrrrrrrrrR",
        "RrrrrrrrrrrR",
        "RrrrrrrrrrrR",
        ".RRrrrrrrRR.",
    };

    static readonly string[] BoatSprite =
    {
        "B............................B",
        "BB..........................BB",
        "GGGGGGGGGGGGGGGGGGGGGGGGGGGGGG",
        ".WWWWWWWWWWWWWWWWWWWWWWWWWWWW.",
        "..WWWwWWWWWWWWWWWWWWWWWWwWWW..",
        "....WWWWWWWWWWWWWWWWWWWWWW....",
    };

    static readonly string[] PageSprite = { "PPPp.", "PPPpp", "PPPPP", "PllPP", "PPPPP", "PllPP" };
    static readonly string[] SoulSprite = { ".SSS.", "SSSSS", "SoSoS", "SSSSS", "SSSSS", "S.S.S" };
    static readonly int[] ShoreProfile = { 5, 5, 5, 4, 4, 5, 4, 4, 3, 3, 3, 2, 2, 1 };

    static readonly Dictionary<char, Brush> Pal = new()
    {
        ['H'] = B(0x3E, 0x2F, 0x4A), ['h'] = B(0x24, 0x1A, 0x2C), ['f'] = B(0x0A, 0x06, 0x0C),
        ['e'] = B(0xFF, 0x9F, 0x43), ['r'] = B(0x4B, 0x38, 0x58), ['R'] = B(0x33, 0x26, 0x3E),
        ['g'] = B(0xE3, 0xB8, 0x67), ['k'] = B(0xE6, 0xDC, 0xCD),
        ['B'] = B(0x4A, 0x2F, 0x22), ['G'] = B(0xC9, 0x9A, 0x45), ['W'] = B(0x6B, 0x44, 0x30), ['w'] = B(0x57, 0x36, 0x26),
        ['P'] = B(0xEF, 0xE7, 0xD6), ['p'] = B(0xBD, 0xB0, 0x9A), ['l'] = B(0x9A, 0x8F, 0x7E),
        ['S'] = B(0xA8, 0xF0, 0xE6), ['o'] = B(0x1B, 0x3A, 0x3A),
    };

    static readonly Brush Pole = B(0x8A, 0x5A, 0x33);
    static readonly Brush Post = B(0x3A, 0x2A, 0x20);
    static readonly Brush Lamp = B(0xFF, 0xC5, 0x6B);
    static readonly Brush Water = B(0x12, 0x1E, 0x28);
    static readonly Brush WaveHi = B(0x2F, 0x6E, 0x73);
    static readonly Brush WaveLo = B(0x1D, 0x3B, 0x46);
    static readonly Brush Ember = B(0xFF, 0x8A, 0x3D);
    static readonly Brush Rock = B(0x24, 0x17, 0x2A);
    static readonly Brush RockTop = B(0x3B, 0x22, 0x33);
    static readonly Brush Crack = B(0x9C, 0x36, 0x2A);
    static readonly Brush Glow = MakeGlow();

    static Brush B(byte r, byte g, byte b)
    {
        var s = new SolidColorBrush(Color.FromRgb(r, g, b));
        s.Freeze();
        return s;
    }

    static Brush MakeGlow()
    {
        var g = new RadialGradientBrush(Color.FromArgb(0x90, 0xFF, 0xA0, 0x4A), Color.FromArgb(0x00, 0xFF, 0x7A, 0x30));
        g.Freeze();
        return g;
    }

    sealed class Particle { public double X, Y, VX, VY, Age, Life; }
    sealed class Floater { public double X, Born; }

    readonly Stopwatch _clock = Stopwatch.StartNew();
    readonly Random _rng = new();
    readonly List<Particle> _sparks = new();
    readonly List<Particle> _souls = new();
    readonly List<Floater> _floaters = new();
    FerryMode _mode = FerryMode.Idle;
    double _modeStart, _lastFrame, _nextSpark, _nextFloater;
    int _cycleIdx = -1, _phaseIdx = -1;
    bool _hooked;

    double Now => _clock.Elapsed.TotalSeconds;
    int WPx => (int)(ActualWidth / Px);
    int HPx => (int)(ActualHeight / Px);

    public int Cargo { get; set; }

    public FerryMode Mode
    {
        get => _mode;
        set
        {
            if (_mode == value) return;
            _mode = value;
            _modeStart = Now;
            _cycleIdx = _phaseIdx = -1;
            _floaters.Clear();
        }
    }

    public FerryScene()
    {
        RenderOptions.SetEdgeMode(this, EdgeMode.Aliased);
        SnapsToDevicePixels = true;
        IsHitTestVisible = false;
        MinHeight = 72;
        IsVisibleChanged += (_, _) => Hook(IsVisible);
        Loaded += (_, _) => Hook(IsVisible);
        Unloaded += (_, _) => Hook(false);
    }

    void Hook(bool on)
    {
        if (on == _hooked) return;
        _hooked = on;
        if (on) CompositionTarget.Rendering += OnFrame;
        else CompositionTarget.Rendering -= OnFrame;
    }

    void OnFrame(object? sender, EventArgs e)
    {
        double t = Now;
        double dt = t - _lastFrame;
        if (dt < 1 / 30.0) return; // 30 fps is plenty for pixel art
        _lastFrame = t;
        Step(t, Math.Min(dt, 0.1));
        InvalidateVisual();
    }

    // ------------------------------------------------------------ motion

    static double Smooth(double x)
    {
        x = Math.Clamp(x, 0, 1);
        return x * x * (3 - 2 * x);
    }

    void Pose(double t, out double bx, out int dir, out bool cargo, out bool moving, out int phase, out int cycle)
    {
        double left = ShoreW + 1;
        double right = Math.Max(left + 1, WPx - ShoreW - BoatW - 1);
        double lt = t - _modeStart;
        dir = 1; cargo = false; moving = false; phase = 0; cycle = 0;

        switch (_mode)
        {
            case FerryMode.Searching:
            {
                double mid = (left + right) / 2, amp = (right - left) / 2;
                double w = 22.0 / Math.Max(20, amp);
                bx = mid - amp * Math.Cos(lt * w);
                dir = Math.Sin(lt * w) >= 0 ? 1 : -1;
                moving = true;
                break;
            }
            case FerryMode.Ferrying:
            {
                double dist = right - left;
                double oneWay = Math.Clamp(dist / 45.0, 1.8, 4.5);
                const double dock = 0.7;
                double cyc = 2 * oneWay + 2 * dock;
                cycle = (int)(lt / cyc);
                double u = lt - cycle * cyc;
                if (u < dock) { phase = 0; bx = left; cargo = true; }
                else if (u < dock + oneWay) { phase = 1; bx = left + dist * Smooth((u - dock) / oneWay); cargo = true; moving = true; }
                else if (u < 2 * dock + oneWay) { phase = 2; bx = right; dir = -1; }
                else { phase = 3; bx = right - dist * Smooth((u - 2 * dock - oneWay) / oneWay); dir = -1; moving = true; }
                break;
            }
            default:
                bx = left;
                break;
        }
    }

    void Step(double t, double dt)
    {
        int W = WPx, H = HPx;
        if (W < 70 || H < 24) return;
        int waterTop = H - 7;
        int boatTop = waterTop - 4;

        Pose(t, out var bx, out var dir, out _, out _, out int phase, out int cycle);

        if (_mode == FerryMode.Ferrying)
        {
            if (phase == 2 && _phaseIdx == 1)
                for (int k = 0; k < 2; k++)
                    SpawnSoul(bx + 16 + k * 6, boatTop - 4);
            _cycleIdx = cycle;
            _phaseIdx = phase;
        }

        if (_mode == FerryMode.Searching)
        {
            if (t >= _nextFloater)
            {
                _floaters.Add(new Floater { X = ShoreW + 4 + _rng.NextDouble() * Math.Max(1, W - 2 * ShoreW - 10), Born = t });
                _nextFloater = t + 0.9 + _rng.NextDouble() * 1.3;
            }
            double front = dir > 0 ? bx + 23 : bx + 2;
            for (int i = _floaters.Count - 1; i >= 0; i--)
            {
                var f = _floaters[i];
                if (Math.Abs(f.X - front) < 3) { SpawnSoul(f.X, waterTop - 8); _floaters.RemoveAt(i); }
                else if (t - f.Born > 10) _floaters.RemoveAt(i);
            }
        }

        if (t >= _nextSpark)
        {
            _sparks.Add(new Particle
            {
                X = _rng.NextDouble() * W, Y = waterTop - 1 - _rng.NextDouble() * 3,
                VX = (_rng.NextDouble() - 0.5) * 1.5, VY = -(3 + _rng.NextDouble() * 6),
                Life = 1.6 + _rng.NextDouble() * 2,
            });
            double rate = _mode == FerryMode.Idle ? 0.55 : 0.2;
            _nextSpark = t + rate * (0.5 + _rng.NextDouble());
        }

        Advance(_sparks, dt);
        Advance(_souls, dt);
    }

    void SpawnSoul(double x, double y) =>
        _souls.Add(new Particle { X = x, Y = y, VX = (_rng.NextDouble() - 0.5) * 2, VY = -7, Life = 1.7 });

    static void Advance(List<Particle> list, double dt)
    {
        for (int i = list.Count - 1; i >= 0; i--)
        {
            var p = list[i];
            p.Age += dt;
            p.X += p.VX * dt;
            p.Y += p.VY * dt;
            if (p.Age >= p.Life) list.RemoveAt(i);
        }
    }

    // ------------------------------------------------------------ drawing

    static void Pixel(DrawingContext dc, Brush b, double x, double y) =>
        dc.DrawRectangle(b, null, new Rect(Math.Round(x) * Px, Math.Round(y) * Px, Px, Px));

    static void Sprite(DrawingContext dc, string[] s, double x, double y, bool flip = false, bool blink = false)
    {
        int w = s[0].Length;
        double ox = Math.Round(x), oy = Math.Round(y);
        for (int r = 0; r < s.Length; r++)
            for (int c = 0; c < w; c++)
            {
                char ch = s[r][c];
                if (ch == '.') continue;
                if (blink && ch == 'e') ch = 'f';
                int cc = flip ? w - 1 - c : c;
                dc.DrawRectangle(Pal[ch], null, new Rect((ox + cc) * Px, (oy + r) * Px, Px, Px));
            }
    }

    static void Line(DrawingContext dc, Brush b, int x0, int y0, int x1, int y1)
    {
        int dx = Math.Abs(x1 - x0), sx = x0 < x1 ? 1 : -1;
        int dy = -Math.Abs(y1 - y0), sy = y0 < y1 ? 1 : -1;
        int err = dx + dy;
        for (int guard = 0; guard < 200; guard++)
        {
            Pixel(dc, b, x0, y0);
            if (x0 == x1 && y0 == y1) break;
            int e2 = 2 * err;
            if (e2 >= dy) { err += dy; x0 += sx; }
            if (e2 <= dx) { err += dx; y0 += sy; }
        }
    }

    protected override void OnRender(DrawingContext dc)
    {
        int W = WPx, H = HPx;
        if (W < 70 || H < 24) return;
        double t = Now;
        int waterTop = H - 7;

        Pose(t, out var bxD, out var dir, out var cargo, out var moving, out _, out _);
        int bob = (int)Math.Round(Math.Sin(t * (moving ? 3.4 : 2.0)) * 0.8);
        int bx = (int)Math.Round(bxD);
        int by = waterTop - 4 + bob;
        bool flip = dir < 0;

        // embers rising from Tartarus
        foreach (var p in _sparks)
        {
            dc.PushOpacity(Math.Max(0, 1 - p.Age / p.Life) * 0.85);
            Pixel(dc, Ember, p.X, p.Y);
            dc.Pop();
        }

        // junk floating in the Styx (search mode)
        foreach (var f in _floaters)
            Sprite(dc, PageSprite, f.X, waterTop - 3 + Math.Round(Math.Sin(t * 3 + f.X) * 0.6));

        // Charon
        int cx = flip ? bx + 15 : bx + 3;
        int cy = by - 12;
        bool blink = t % 4.3 < 0.14;
        Sprite(dc, CharonSprite, cx, cy, flip, blink);

        // pole
        int handX = flip ? cx + 2 : cx + 9, handY = cy + 9;
        if (moving)
            Line(dc, Pole, handX, handY, handX - dir * 7 + (int)Math.Round(2 * Math.Sin(t * 3.5)), waterTop + 2);
        else
            Line(dc, Pole, handX, handY - 3, handX + dir, by + 3);

        // cargo
        if (cargo)
        {
            int c1 = flip ? bx + 4 : bx + 16;
            Sprite(dc, PageSprite, c1, by - 4);
            Sprite(dc, PageSprite, c1 + 6, by - 4);
        }

        // boat
        Sprite(dc, BoatSprite, bx, by, flip);

        // lantern
        int postX = flip ? bx + 2 : bx + 27;
        for (int r = 1; r <= 8; r++) Pixel(dc, Post, postX, by - r);
        double flicker = 0.75 + 0.15 * Math.Sin(t * 9) + 0.1 * Math.Sin(t * 23);
        double glowR = (_mode == FerryMode.Searching ? 26 : 16) * flicker;
        dc.PushOpacity(_mode == FerryMode.Idle ? 0.6 : 1);
        dc.DrawEllipse(Glow, null, new Point((postX + 0.5) * Px, (by - 9.5) * Px), glowR, glowR);
        dc.Pop();
        for (int dx = -1; dx <= 1; dx++)
            for (int dy = -1; dy <= 1; dy++)
                Pixel(dc, Lamp, postX + dx, by - 10 + dy);

        // the river
        dc.DrawRectangle(Water, null, new Rect(0, waterTop * Px, W * Px, (H - waterTop) * Px));
        int shift = (int)(t * 7);
        for (int x = 0; x < W; x++)
        {
            if ((x + shift) % 11 < 3) Pixel(dc, WaveHi, x, waterTop + 1);
            if ((x - shift / 2 + 400) % 13 < 2) Pixel(dc, WaveLo, x, waterTop + 3);
            if ((x + shift / 3) % 17 < 2) Pixel(dc, WaveLo, x, waterTop + 5);
        }
        // lantern reflection
        for (int r = 0; r < 5; r++)
        {
            dc.PushOpacity(0.5 * (1 - r / 5.0) * flicker);
            Pixel(dc, Ember, postX + Math.Round(Math.Sin(t * 4 + r) * 1.2), waterTop + 1 + r);
            dc.Pop();
        }

        // shores
        DrawShore(dc, 0, false, waterTop, H, t);
        DrawShore(dc, W - ShoreW, true, waterTop, H, t);

        // pile of junk waiting on the left shore
        if (_mode == FerryMode.Ferrying)
        {
            int n = Math.Clamp(Cargo, 0, 5);
            int[] px = { 1, 5, 9, 3, 7 };
            int[] py = { 0, 0, 0, 5, 5 };
            for (int i = 0; i < n; i++)
                Sprite(dc, PageSprite, px[i], waterTop - 10 - py[i]);
        }

        // souls rising on the far shore
        foreach (var s in _souls)
        {
            dc.PushOpacity(Math.Max(0, 1 - s.Age / s.Life));
            Sprite(dc, SoulSprite, s.X + Math.Sin(s.Age * 5) * 0.8, s.Y);
            dc.Pop();
        }
    }

    void DrawShore(DrawingContext dc, int x0, bool mirror, int waterTop, int H, double t)
    {
        for (int i = 0; i < ShoreW; i++)
        {
            int h = ShoreProfile[mirror ? ShoreW - 1 - i : i];
            int x = x0 + i;
            int top = waterTop - h;
            Pixel(dc, RockTop, x, top);
            for (int y = top + 1; y < H; y++)
            {
                bool crack = (i * 7 + y * 3) % 11 == 0;
                if (crack && ((int)(t * 2) + i) % 9 == 0) Pixel(dc, Ember, x, y);
                else Pixel(dc, crack ? Crack : Rock, x, y);
            }
        }
    }
}
