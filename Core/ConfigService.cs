using System.IO;
using System.Text.Json;

namespace ZapretControl.Core;

public sealed class ConfigService
{
    private static bool IsPortable =>
        File.Exists(Path.Combine(AppContext.BaseDirectory, "portable.flag"));

    public static string AppDataDir { get; } = IsPortable
        ? Path.Combine(AppContext.BaseDirectory, "data")
        : Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "ZapretControl");

    public static string ConfigPath { get; } = Path.Combine(AppDataDir, "config.json");
    public static string LogDir { get; } = Path.Combine(AppDataDir, "logs");
    public static string LogPath { get; } = Path.Combine(LogDir, "app.log");
    public static string SpeedHistoryPath { get; } = Path.Combine(AppDataDir, "speed-history.csv");
    public static string StatusHistoryPath { get; } = Path.Combine(AppDataDir, "status-history.csv");
    public static string PortableFlagPath { get; } = Path.Combine(AppContext.BaseDirectory, "portable.flag");

    public static bool PortableMode => IsPortable;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    public static AppConfig Load()
    {
        try
        {
            Directory.CreateDirectory(AppDataDir);
            Directory.CreateDirectory(LogDir);

            if (File.Exists(ConfigPath))
            {
                var json = File.ReadAllText(ConfigPath);
                var cfg = JsonSerializer.Deserialize<AppConfig>(json, JsonOptions);
                if (cfg is not null)
                {
                    if (string.IsNullOrWhiteSpace(cfg.ZapretPath) || !Directory.Exists(cfg.ZapretPath))
                        cfg.ZapretPath = DetectZapretPath() ?? cfg.ZapretPath;
                    return cfg;
                }
            }
        }
        catch
        {
            // Битый конфиг не должен мешать запуску приложения.
        }

        var fresh = new AppConfig { ZapretPath = DetectZapretPath() ?? "" };
        Save(fresh);
        return fresh;
    }

    public static void Save(AppConfig config)
    {
        try
        {
            Directory.CreateDirectory(AppDataDir);
            var json = JsonSerializer.Serialize(config, JsonOptions);
            File.WriteAllText(ConfigPath, json);
        }
        catch
        {
            // Игнорируем ошибки записи конфига: приложение продолжает работать.
        }
    }

    /// <summary>
    /// Ищет папку zapret: известные расположения, подпапки рабочего стола,
    /// папка рядом с приложением. Подходит и zapret 2 (winws2.exe), и zapret 1 (winws.exe).
    /// </summary>
    public static string? DetectZapretPath()
    {
        var candidates = new List<string>();

        void AddSafe(string? dir)
        {
            if (!string.IsNullOrWhiteSpace(dir))
                candidates.Add(dir);
        }

        // Сначала берём папку рядом с exe: пользователи часто держат zapret рядом с утилитой.
        var baseDir = AppContext.BaseDirectory;
        AddSafe(Path.Combine(baseDir, "zapret"));
        AddSafe(Path.Combine(baseDir, "zapret-discord-youtube"));
        foreach (var dir in SafeEnumerate(baseDir, SearchOption.TopDirectoryOnly))
            AddSafe(dir);

        var desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        if (!string.IsNullOrWhiteSpace(desktop))
        {
            AddSafe(Path.Combine(desktop, "zapret"));
            AddSafe(Path.Combine(desktop, "zapret-win-bundle"));
            AddSafe(Path.Combine(desktop, "zapret-win-bundle-master"));
            foreach (var dir in SafeEnumerate(desktop, SearchOption.TopDirectoryOnly))
            {
                AddSafe(dir);
                foreach (var child in SafeEnumerate(dir, SearchOption.TopDirectoryOnly))
                    AddSafe(child);
            }
        }

        AddSafe(@"C:\zapret");
        AddSafe(@"C:\Tools\zapret");
        AddSafe(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "zapret"));

        foreach (var dir in candidates.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                if (File.Exists(Path.Combine(dir, "bin", "winws2.exe")) ||
                    File.Exists(Path.Combine(dir, "bin", "winws.exe")))
                    return dir;
            }
            catch
            {
                // Пропускаем недоступные пути.
            }
        }

        return null;
    }

    private static IEnumerable<string> SafeEnumerate(string path, SearchOption option)
    {
        try
        {
            return Directory.Exists(path)
                ? Directory.EnumerateDirectories(path, "*", option).ToArray()
                : Array.Empty<string>();
        }
        catch
        {
            return Array.Empty<string>();
        }
    }
}
