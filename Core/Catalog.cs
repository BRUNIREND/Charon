using System.IO;
using System.Text.RegularExpressions;

namespace Charon.Core;

/// <summary>Finds what can be ferried away. Read-only: nothing here deletes.</summary>
public static class Catalog
{
    public const string FromMap = "С КАРТЫ ДИСКА";
    public const string Sys = "СИСТЕМА";
    public const string Gpu = "ВИДЕОКАРТА";
    public const string Dev = "РАЗРАБОТКА";
    public const string Android = "ANDROID";
    public const string Projects = "ПРОЕКТЫ: node_modules, build, bin/obj";
    public const string Apps = "БРАУЗЕРЫ И ПРИЛОЖЕНИЯ";

    static readonly string[] Order = { FromMap, Sys, Gpu, Dev, Android, Projects, Apps };
    public static int GroupOrder(string g) { int i = Array.IndexOf(Order, g); return i < 0 ? 99 : i; }

    static string L => Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
    static string R => Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
    static string U => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    static string PD => Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
    static string LL => Path.Combine(U, "AppData", "LocalLow");
    static string Win => Environment.GetFolderPath(Environment.SpecialFolder.Windows);
    static string P(params string[] parts) => Path.Combine(parts);

    public static List<CleanTarget> Build(bool admin)
    {
        var list = new List<CleanTarget>();
        void Add(CleanTarget t)
        {
            if (t.IsRecycleBin || t.Paths.Any(p => Directory.Exists(p) || File.Exists(p))) list.Add(t);
        }

        // ---------- System ----------
        Add(new CleanTarget
        {
            Group = Sys, Title = "Корзина",
            Description = "Уже удалённое, которое всё ещё занимает место.",
            IsRecycleBin = true,
        });
        Add(new CleanTarget
        {
            Group = Sys, Title = "Временные файлы",
            Description = "Temp старше суток: то, что программы забыли за собой убрать.",
            Paths = { Path.GetTempPath() }, MinAge = TimeSpan.FromDays(1),
        });
        Add(new CleanTarget
        {
            Group = Sys, Title = "Дампы падений и отчёты об ошибках",
            Description = "Краш-дампы программ и отчёты Windows Error Reporting.",
            Paths =
            {
                P(L, "CrashDumps"),
                P(L, "Microsoft", "Windows", "WER", "ReportArchive"),
                P(L, "Microsoft", "Windows", "WER", "ReportQueue"),
                P(PD, "Microsoft", "Windows", "WER", "ReportArchive"),
                P(PD, "Microsoft", "Windows", "WER", "ReportQueue"),
            },
        });
        Add(new CleanTarget
        {
            Group = Sys, Title = "Кэш Windows Update",
            Description = "Уже установленные обновления и кэш оптимизации доставки.",
            Paths =
            {
                P(Win, "SoftwareDistribution", "Download"),
                P(Win, "ServiceProfiles", "NetworkService", "AppData", "Local", "Microsoft", "Windows", "DeliveryOptimization", "Cache"),
            },
            Blocked = !admin,
            Hint = admin ? null : "Нужны права администратора — кнопка вверху.",
        });
        Add(new CleanTarget
        {
            Group = Sys, Title = "Файл гибернации (hiberfil.sys)", Risk = Risk.Info,
            Description = "Нужен для гибернации и быстрого запуска Windows.",
            Hint = "Убрать: powercfg /h off в терминале администратора (пропадут гибернация и быстрый запуск).",
            Paths = { P(Path.GetPathRoot(Win) ?? "C:\\", "hiberfil.sys") },
        });

        // ---------- GPU ----------
        Add(new CleanTarget
        {
            Group = Gpu, Title = "Кэш шейдеров NVIDIA", DefaultChecked = false,
            Description = "Пересоберётся сам. Первые запуски игр после очистки могут подлагивать.",
            Paths =
            {
                P(L, "NVIDIA", "DXCache"), P(L, "NVIDIA", "GLCache"),
                P(LL, "NVIDIA", "PerDriverVersion", "DXCache"), P(LL, "NVIDIA", "PerDriverVersion", "GLCache"),
            },
        });
        Add(new CleanTarget
        {
            Group = Gpu, Title = "Кэш шейдеров AMD", DefaultChecked = false,
            Description = "Пересоберётся сам. Первые запуски игр после очистки могут подлагивать.",
            Paths = { P(L, "AMD", "DxCache"), P(L, "AMD", "DxcCache"), P(L, "AMD", "VkCache"), P(L, "AMD", "GLCache") },
        });
        Add(new CleanTarget
        {
            Group = Gpu, Title = "Кэш шейдеров DirectX", DefaultChecked = false,
            Description = "Пересоберётся сам.",
            Paths = { P(L, "D3DSCache") },
        });
        Add(new CleanTarget
        {
            Group = Gpu, Title = "Скачанные установщики драйверов NVIDIA",
            Description = "Драйвер уже установлен — пакеты больше не нужны. Часть может потребовать прав администратора.",
            Paths =
            {
                P(PD, "NVIDIA Corporation", "NVIDIA app", "UpdateFramework", "ota-artifacts", "grd"),
                P(PD, "NVIDIA Corporation", "Downloader"),
            },
        });

        // ---------- Dev caches ----------
        Add(new CleanTarget
        {
            Group = Dev, Title = "Кэш npm",
            Description = "Скачанные архивы пакетов. node_modules в проектах не трогаются.",
            Paths = { P(L, "npm-cache") },
        });
        Add(new CleanTarget
        {
            Group = Dev, Title = "Кэш pip",
            Description = "Скачанные wheels. Установленные библиотеки (site-packages, venv) остаются.",
            Paths = { P(L, "pip", "Cache") },
        });
        Add(new CleanTarget
        {
            Group = Dev, Title = "Кэш Yarn",
            Description = "Скачанные архивы пакетов.",
            Paths = { P(L, "Yarn", "Cache") },
        });
        Add(new CleanTarget
        {
            Group = Dev, Title = "HTTP-кэш NuGet",
            Description = "Ответы сервера NuGet. Сами пакеты в .nuget\\packages не трогаются.",
            Paths = { P(L, "NuGet", "v3-cache"), P(L, "NuGet", "plugins-cache") },
        });
        Add(new CleanTarget
        {
            Group = Dev, Title = "Кэш Poetry",
            Description = "Скачанные архивы пакетов.",
            Paths = { P(L, "pypoetry", "Cache") },
        });
        AddOldGradle(Add);
        AddOldJetBrains(Add);

        // ---------- Android ----------
        AddOldAndroidStudio(Add);
        AddAndroidImagesAndAvds(Add);

        // ---------- Projects ----------
        AddProjectJunk(Add);

        // ---------- Apps ----------
        AddBrowsers(Add);
        Add(new CleanTarget
        {
            Group = Apps, Title = "Кэш VS Code",
            Description = "Кэш интерфейса и скачанных расширений. Настройки и расширения остаются.",
            Paths =
            {
                P(R, "Code", "Cache"), P(R, "Code", "CachedData"), P(R, "Code", "CachedExtensionVSIXs"),
                P(R, "Code", "Code Cache"), P(R, "Code", "GPUCache"),
            },
        });
        Add(new CleanTarget
        {
            Group = Apps, Title = "Кэш Discord",
            Description = "Картинки и скрипты. Переписки хранятся на сервере.",
            Paths = { P(R, "discord", "Cache"), P(R, "discord", "Code Cache"), P(R, "discord", "GPUCache") },
        });
        Add(new CleanTarget
        {
            Group = Apps, Title = "Веб-кэш Steam",
            Description = "Кэш встроенного браузера Steam. Игры не трогаются.",
            Paths = { P(L, "Steam", "htmlcache") },
        });
        Add(new CleanTarget
        {
            Group = Apps, Title = "Spotify", Risk = Risk.Info,
            Description = "Кэш прослушивания вперемешку со скачанными треками — вслепую не трогаем.",
            Hint = "Spotify → Настройки → Хранилище → «Очистить кэш». Скачанная музыка останется.",
            Paths = { P(L, "Spotify", "Data") },
        });
        Add(new CleanTarget
        {
            Group = Apps, Title = "Docker (диск WSL)", Risk = Risk.Info,
            Description = "Образы, контейнеры и тома Docker в одном виртуальном диске.",
            Hint = "docker system prune -a уберёт неиспользуемое. Docker не нужен — удали Docker Desktop в «Приложениях».",
            Paths = { P(L, "Docker", "wsl") },
        });

        return list;
    }

    /// <summary>Something the user handed to Charon from the disk map.</summary>
    public static CleanTarget Manual(string path)
    {
        bool dir = Directory.Exists(path);
        return new CleanTarget
        {
            Group = FromMap, Risk = Risk.Review, KeepRoot = false, DefaultChecked = true,
            Title = (dir ? "📁  " : "") + Path.GetFileName(path.TrimEnd('\\')),
            Description = path,
            Paths = { path },
        };
    }

    // ===================================================================

    static Version ParseVer(string s)
    {
        var core = Regex.Match(s, @"^\d+(\.\d+){0,3}").Value;
        if (core.Length == 0) return new Version(0, 0);
        if (!core.Contains('.')) core += ".0";
        return Version.TryParse(core, out var v) ? v : new Version(0, 0);
    }

    static IEnumerable<string> SafeDirs(string dir)
    {
        string[] all;
        try { all = Directory.Exists(dir) ? Directory.GetDirectories(dir) : Array.Empty<string>(); }
        catch { all = Array.Empty<string>(); }
        foreach (var d in all)
        {
            bool skip;
            try { skip = (File.GetAttributes(d) & FileAttributes.ReparsePoint) != 0; }
            catch { skip = true; }
            if (!skip) yield return d;
        }
    }

    static void AddOldGradle(Action<CleanTarget> add)
    {
        var g = P(U, ".gradle");
        var caches = P(g, "caches");
        var distsRoot = P(g, "wrapper", "dists");
        var verRx = new Regex(@"^\d+(\.\d+)+$");
        var distRx = new Regex(@"^gradle-(\d+(?:\.\d+)+)-(bin|all)$");

        var versions = new HashSet<string>();
        foreach (var d in SafeDirs(caches))
        {
            var n = Path.GetFileName(d);
            if (verRx.IsMatch(n)) versions.Add(n);
        }
        var dists = SafeDirs(distsRoot).ToList();
        foreach (var d in dists)
        {
            var m = distRx.Match(Path.GetFileName(d));
            if (m.Success) versions.Add(m.Groups[1].Value);
        }
        if (versions.Count < 2) return;

        var newest = versions.OrderByDescending(ParseVer).First();
        var old = versions.Where(v => v != newest).OrderBy(ParseVer).ToList();
        var t = new CleanTarget
        {
            Group = Dev, Title = "Старые версии Gradle", Risk = Risk.Review, KeepRoot = false,
            Description = $"Кэши и дистрибутивы {string.Join(", ", old)}. Актуальная {newest} и общий кэш зависимостей (modules-2) остаются. "
                        + "Если старый проект попросит старую версию — Gradle скачает её заново.",
        };
        foreach (var v in old)
        {
            t.Paths.Add(P(caches, v));
            t.Paths.Add(P(g, "daemon", v));
            foreach (var d in dists)
            {
                var m = distRx.Match(Path.GetFileName(d));
                if (m.Success && m.Groups[1].Value == v) t.Paths.Add(d);
            }
        }
        add(t);
    }

    static void AddOldJetBrains(Action<CleanTarget> add)
    {
        var rx = new Regex(@"^([A-Za-z]+?)(\d{4}\.\d+(?:\.\d+)?)$");
        var found = new List<(string path, string product, Version v)>();
        foreach (var root in new[] { P(L, "JetBrains"), P(R, "JetBrains") })
            foreach (var d in SafeDirs(root))
            {
                var m = rx.Match(Path.GetFileName(d));
                if (m.Success) found.Add((d, m.Groups[1].Value, ParseVer(m.Groups[2].Value)));
            }

        var old = found
            .GroupBy(x => x.product, StringComparer.OrdinalIgnoreCase)
            .SelectMany(gr => { var max = gr.Max(x => x.v)!; return gr.Where(x => x.v < max); })
            .ToList();
        if (old.Count == 0) return;

        add(new CleanTarget
        {
            Group = Dev, Title = "Старые версии IDE JetBrains", Risk = Risk.Review, KeepRoot = false,
            Description = $"{string.Join(", ", old.Select(x => $"{x.product} {x.v}").Distinct())}. Свежая версия каждой IDE остаётся.",
            Paths = old.Select(x => x.path).ToList(),
        });
    }

    static void AddOldAndroidStudio(Action<CleanTarget> add)
    {
        var rx = new Regex(@"^AndroidStudio(?:Preview)?(\d{4}\.\d+(?:\.\d+)?)$");
        var found = new List<(string path, Version v)>();
        foreach (var root in new[] { P(L, "Google"), P(R, "Google") })
            foreach (var d in SafeDirs(root))
            {
                var m = rx.Match(Path.GetFileName(d));
                if (m.Success) found.Add((d, ParseVer(m.Groups[1].Value)));
            }
        if (found.Count == 0) return;

        var newest = found.Max(x => x.v)!;
        var old = found.Where(x => x.v < newest).ToList();
        if (old.Count == 0) return;

        add(new CleanTarget
        {
            Group = Android, Title = "Старые версии Android Studio (кэши и настройки)", Risk = Risk.Review, KeepRoot = false,
            Description = $"{string.Join(", ", old.Select(x => Path.GetFileName(x.path)).Distinct())}. Актуальная {newest} остаётся.",
            Paths = old.Select(x => x.path).ToList(),
        });
    }

    static void AddAndroidImagesAndAvds(Action<CleanTarget> add)
    {
        var sdk = Environment.GetEnvironmentVariable("ANDROID_HOME")
                  ?? Environment.GetEnvironmentVariable("ANDROID_SDK_ROOT")
                  ?? P(L, "Android", "Sdk");

        foreach (var api in SafeDirs(P(sdk, "system-images")))
            foreach (var tag in SafeDirs(api))
                foreach (var abi in SafeDirs(tag))
                    add(new CleanTarget
                    {
                        Group = Android, Risk = Risk.Review, KeepRoot = false,
                        Title = $"Образ эмулятора {Path.GetFileName(api)} · {Path.GetFileName(tag)}",
                        Description = $"{Path.GetFileName(abi)}. Нужен только эмуляторам на этой версии Android. Вернуть можно через SDK Manager.",
                        Paths = { abi },
                    });

        var avdRoot = Environment.GetEnvironmentVariable("ANDROID_AVD_HOME") ?? P(U, ".android", "avd");
        foreach (var d in SafeDirs(avdRoot).Where(d => d.EndsWith(".avd", StringComparison.OrdinalIgnoreCase)))
        {
            var name = Path.GetFileNameWithoutExtension(d);
            add(new CleanTarget
            {
                Group = Android, Risk = Risk.Review, KeepRoot = false,
                Title = $"Эмулятор {name.Replace('_', ' ')}",
                Description = "Виртуальное устройство целиком: данные, снапшоты, настройки.",
                Paths = { d, P(avdRoot, name + ".ini") },
            });
        }
    }

    // ---------- Project junk ----------

    static readonly HashSet<string> SystemRootSkip = new(StringComparer.OrdinalIgnoreCase)
    {
        "Windows", "Program Files", "Program Files (x86)", "ProgramData", "Users", "Recovery",
        "System Volume Information", "PerfLogs", "Documents and Settings", "Config.Msi", "Intel", "AMD",
        "NVIDIA", "inetpub", "OneDriveTemp", "Claude", "msys64", "cygwin64", "Drivers",
    };

    static bool HasGradle(string dir) =>
        File.Exists(P(dir, "build.gradle")) || File.Exists(P(dir, "build.gradle.kts")) ||
        File.Exists(P(dir, "settings.gradle")) || File.Exists(P(dir, "settings.gradle.kts"));

    static bool HasDotnetProject(string dir)
    {
        try { return Directory.EnumerateFiles(dir, "*.csproj").Any() || Directory.EnumerateFiles(dir, "*.fsproj").Any(); }
        catch { return false; }
    }

    static bool IsProject(string dir)
    {
        if (HasGradle(dir) || File.Exists(P(dir, "package.json")) || HasDotnetProject(dir)) return true;
        try { return Directory.EnumerateFiles(dir, "*.sln").Any(); } catch { return false; }
    }

    static void FindJunk(string dir, int depth, List<string> junk)
    {
        if (depth > 6) return;
        bool gradle = HasGradle(dir);
        bool dotnet = HasDotnetProject(dir);
        foreach (var sub in SafeDirs(dir))
        {
            var name = Path.GetFileName(sub);
            if (name.Equals("node_modules", StringComparison.OrdinalIgnoreCase)) { junk.Add(sub); continue; }
            if (gradle && (name.Equals("build", StringComparison.OrdinalIgnoreCase) || name.Equals(".gradle", StringComparison.OrdinalIgnoreCase)))
            { junk.Add(sub); continue; }
            if (dotnet && (name.Equals("bin", StringComparison.OrdinalIgnoreCase) || name.Equals("obj", StringComparison.OrdinalIgnoreCase)))
            { junk.Add(sub); continue; }
            if (name.StartsWith('.') || name.Equals("venv", StringComparison.OrdinalIgnoreCase)) continue; // .git, .idea, .venv...
            FindJunk(sub, depth + 1, junk);
        }
    }

    static string Describe(List<string> junk) => string.Join(", ",
        junk.GroupBy(j => Path.GetFileName(j), StringComparer.OrdinalIgnoreCase)
            .Select(g => g.Count() > 1 ? $"{g.Key} ×{g.Count()}" : g.Key));

    static void AddProjectJunk(Action<CleanTarget> add)
    {
        var containers = new List<string>();
        foreach (var n in new[] { "AndroidStudioProjects", "IdeaProjects", "WebstormProjects", "PycharmProjects", "RiderProjects", P("source", "repos"), "Projects", "dev" })
        {
            var p = P(U, n);
            if (Directory.Exists(p)) containers.Add(p);
        }
        var sysRoot = Path.GetPathRoot(Win) ?? "C:\\";
        foreach (var d in SafeDirs(sysRoot))
        {
            var n = Path.GetFileName(d);
            if (n.StartsWith('$') || SystemRootSkip.Contains(n) || n.StartsWith("Python", StringComparison.OrdinalIgnoreCase)) continue;
            try { if ((File.GetAttributes(d) & (FileAttributes.Hidden | FileAttributes.System)) != 0) continue; } catch { continue; }
            containers.Add(d);
        }

        foreach (var c in containers)
        {
            var projects = IsProject(c) ? new List<string> { c } : SafeDirs(c).ToList();
            foreach (var proj in projects)
            {
                var junk = new List<string>();
                FindJunk(proj, 0, junk);
                if (junk.Count == 0) continue;
                var loc = Path.GetFullPath(proj) == Path.GetFullPath(c) ? Path.GetDirectoryName(c) : c;
                add(new CleanTarget
                {
                    Group = Projects, Risk = Risk.Review, KeepRoot = false,
                    Title = Path.GetFileName(proj),
                    Description = $"{Describe(junk)} · {loc}. Пересоберётся при следующей сборке или npm install.",
                    Paths = junk,
                });
            }
        }
    }

    static void AddBrowsers(Action<CleanTarget> add)
    {
        var chromium = new (string name, string root)[]
        {
            ("Google Chrome", P(L, "Google", "Chrome", "User Data")),
            ("Microsoft Edge", P(L, "Microsoft", "Edge", "User Data")),
            ("Яндекс Браузер", P(L, "Yandex", "YandexBrowser", "User Data")),
            ("Brave", P(L, "BraveSoftware", "Brave-Browser", "User Data")),
            ("Vivaldi", P(L, "Vivaldi", "User Data")),
            ("Opera", P(L, "Opera Software", "Opera Stable")),
            ("Opera GX", P(L, "Opera Software", "Opera GX Stable")),
        };
        const string desc = "Картинки и скрипты сайтов. Пароли, история и вкладки не трогаются. Лучше закрыть браузер перед очисткой.";

        foreach (var (name, root) in chromium)
        {
            if (!Directory.Exists(root)) continue;
            var paths = new List<string> { P(root, "ShaderCache"), P(root, "GrShaderCache"), P(root, "GraphiteDawnCache") };
            var profiles = new List<string> { root };
            profiles.AddRange(SafeDirs(root).Where(d =>
            {
                var n = Path.GetFileName(d);
                return n == "Default" || n == "Guest Profile" || n.StartsWith("Profile ", StringComparison.Ordinal);
            }));
            foreach (var pr in profiles)
            {
                paths.Add(P(pr, "Cache"));
                paths.Add(P(pr, "Code Cache"));
                paths.Add(P(pr, "GPUCache"));
            }
            add(new CleanTarget { Group = Apps, Title = $"Кэш браузера: {name}", Description = desc, Paths = paths });
        }

        var ff = new List<string>();
        foreach (var prof in SafeDirs(P(L, "Mozilla", "Firefox", "Profiles"))) ff.Add(P(prof, "cache2"));
        if (ff.Count > 0) add(new CleanTarget { Group = Apps, Title = "Кэш браузера: Firefox", Description = desc, Paths = ff });
    }
}
