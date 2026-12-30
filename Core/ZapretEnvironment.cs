using System.IO;
using System.Text;

namespace ZapretControl.Core;

public sealed class ZapretEnvironment
{
    public ZapretEnvironment(string rootPath)
    {
        RootPath = string.IsNullOrWhiteSpace(rootPath) ? "" : rootPath.TrimEnd('\\', '/');
    }

    public string RootPath { get; }
    public string BinPath => Path.Combine(RootPath, "bin");
    public string ListsPath => Path.Combine(RootPath, "lists");
    public string UtilsPath => Path.Combine(RootPath, "utils");
    public string LuaPath => Path.Combine(RootPath, "lua");
    public string Winws2Exe => Path.Combine(BinPath, "winws2.exe");
    public string WinwsExe => Path.Combine(BinPath, "winws.exe");
    public string WinwsExecutable => File.Exists(Winws2Exe) ? Winws2Exe : WinwsExe;
    public string WinwsProcessName => Path.GetFileNameWithoutExtension(WinwsExecutable);
    public bool IsZapret2 => File.Exists(Winws2Exe);
    public string WinDivertSys => Path.Combine(BinPath, "WinDivert64.sys");
    public string WinDivertDll => Path.Combine(BinPath, "WinDivert.dll");

    public bool IsValid =>
        !string.IsNullOrWhiteSpace(RootPath) &&
        File.Exists(WinwsExecutable) &&
        File.Exists(WinDivertSys);

    public GameFilterSettings GameFilterSettings => ReadGameFilter();
    public GameFilterMode GameFilter => GameFilterSettings.Mode;
    public string YoutubeWsMode => ReadYoutubeWsMode();
    public string GameFilterDescription => GameFilter switch
    {
        GameFilterMode.All => "включён (TCP + UDP)",
        GameFilterMode.Tcp => "включён (TCP)",
        GameFilterMode.Udp => "включён (UDP)",
        _ => "выключен"
    };

    public OperationResult SaveGameFilter(GameFilterSettings settings)
    {
        if (!IsValid)
            return OperationResult.Fail("Папка zapret не найдена.");
        if (!IsValidPortRange(settings.TcpRange) || !IsValidPortRange(settings.UdpRange))
            return OperationResult.Fail("Укажи корректные TCP/UDP порты (1–65535).");

        try
        {
            Directory.CreateDirectory(UtilsPath);
            var path = Path.Combine(UtilsPath, "game_filter.enabled");
            if (File.Exists(path)) File.Copy(path, path + ".bak", true);
            File.WriteAllText(path,
                $"mode={settings.Mode.ToString().ToLowerInvariant()}\r\ntcp={settings.TcpRange}\r\nudp={settings.UdpRange}\r\n",
                new UTF8Encoding(false));
            return OperationResult.Ok("Настройки Game Filter сохранены.");
        }
        catch (Exception ex)
        {
            return OperationResult.Fail("Не удалось сохранить Game Filter: " + ex.Message);
        }
    }

    public static (string Name, string? ExtraArgs) GetYoutubeWsModeInfo(string mode) => mode switch
    {
        "ws-fake" => ("ws-fake", "--blob=gz:0x00000000"),
        "ws-disorder" => ("ws-disorder", null),
        "ws-disorder2" => ("ws-disorder2", null),
        "disabled" => ("disabled", null),
        _ => ("ws-disorder", null)
    };

    public static string[] YoutubeWsModes => new[] { "disabled", "ws-disorder", "ws-fake", "ws-disorder2" };

    public OperationResult SaveYoutubeWsMode(string mode)
    {
        var supported = new[] { "disabled", "ws-fake", "ws-disorder", "ws-disorder2" };
        if (!supported.Contains(mode, StringComparer.OrdinalIgnoreCase))
            return OperationResult.Fail("Неизвестный режим YouTube WS.");
        if (!IsValid)
            return OperationResult.Fail("Папка zapret не найдена.");

        try
        {
            Directory.CreateDirectory(UtilsPath);
            var path = Path.Combine(UtilsPath, "youtube_ws.enabled");
            if (File.Exists(path)) File.Copy(path, path + ".bak", true);
            File.WriteAllText(path, "mode=" + mode.ToLowerInvariant() + Environment.NewLine, new UTF8Encoding(false));
            return OperationResult.Ok("Настройки YouTube WS сохранены.");
        }
        catch (Exception ex)
        {
            return OperationResult.Fail("Не удалось сохранить YouTube WS: " + ex.Message);
        }
    }

    private GameFilterSettings ReadGameFilter()
    {
        var result = new GameFilterSettings();
        try
        {
            var path = Path.Combine(UtilsPath, "game_filter.enabled");
            if (!File.Exists(path)) return result;
            foreach (var raw in File.ReadLines(path))
            {
                var line = raw.Trim();
                if (line.Length == 0 || line.StartsWith('#')) continue;
                var equals = line.IndexOf('=');
                var key = equals < 0 ? line : line[..equals].Trim();
                var value = equals < 0 ? "" : line[(equals + 1)..].Trim();
                if (key.Equals("mode", StringComparison.OrdinalIgnoreCase) || equals < 0)
                    result.Mode = ParseGameMode(value);
                else if (key.Equals("tcp", StringComparison.OrdinalIgnoreCase) && IsValidPortRange(value))
                    result.TcpRange = value;
                else if (key.Equals("udp", StringComparison.OrdinalIgnoreCase) && IsValidPortRange(value))
                    result.UdpRange = value;
            }
        }
        catch { }
        return result;
    }

    public string GameFilterTcpValue =>
        GameFilterSettings.Mode is GameFilterMode.All or GameFilterMode.Tcp
            ? GameFilterSettings.TcpRange
            : "12";

    public string GameFilterUdpValue =>
        GameFilterSettings.Mode is GameFilterMode.All or GameFilterMode.Udp
            ? GameFilterSettings.UdpRange
            : "12";

    /// <summary>
    /// Раскрытые значения переменных YouTube WS (те же строки, что уходят в winws2).
    /// </summary>
    public (string Options, string Profile) YoutubeWsVariables => BuildYoutubeWsVariables();

    private string ReadYoutubeWsMode()
    {
        try
        {
            var path = Path.Combine(UtilsPath, "youtube_ws.enabled");
            if (!File.Exists(path)) return "ws-disorder";
            foreach (var raw in File.ReadLines(path))
            {
                var line = raw.Trim();
                if (line.StartsWith("mode=", StringComparison.OrdinalIgnoreCase))
                    return line[5..].Trim().ToLowerInvariant();
            }
        }
        catch { }
        return "disabled";
    }

    public string ExpandVariables(string command)
    {
        var filter = GameFilterSettings;
        var tcp = filter.Mode is GameFilterMode.All or GameFilterMode.Tcp ? filter.TcpRange : "12";
        var udp = filter.Mode is GameFilterMode.All or GameFilterMode.Udp ? filter.UdpRange : "12";
        var youtube = BuildYoutubeWsVariables();
        return command
            .Replace("%~dp0", RootPath + "\\", StringComparison.OrdinalIgnoreCase)
            .Replace("%BIN%", BinPath + "\\", StringComparison.OrdinalIgnoreCase)
            .Replace("%LISTS%", ListsPath + "\\", StringComparison.OrdinalIgnoreCase)
            .Replace("%LUA%", LuaPath + "\\", StringComparison.OrdinalIgnoreCase)
            .Replace("%UTILS%", UtilsPath + "\\", StringComparison.OrdinalIgnoreCase)
            .Replace("%GameFilterTCP%", tcp, StringComparison.OrdinalIgnoreCase)
            .Replace("%GameFilterUDP%", udp, StringComparison.OrdinalIgnoreCase)
            .Replace("%GameFilter%", filter.Mode == GameFilterMode.Disabled ? "12" : "1024-65535", StringComparison.OrdinalIgnoreCase)
            .Replace("%YoutubeWSOptions%", youtube.Options, StringComparison.OrdinalIgnoreCase)
            .Replace("%YoutubeWSProfile%", youtube.Profile, StringComparison.OrdinalIgnoreCase)
            .Replace("%CD%", RootPath, StringComparison.OrdinalIgnoreCase);
    }

    private (string Options, string Profile) BuildYoutubeWsVariables()
    {
        var mode = YoutubeWsMode;
        if (mode == "disabled") return ("", "");
        var actions = mode switch
        {
            "ws-fake" => "--lua-desync=fake:blob=gz:tcp_seq=-10000:tcp_ack=-66000:ip_id=zero:repeats=5 --lua-desync=multidisorder:pos=1,midsld:ip_id=zero",
            "ws-disorder2" => "--lua-desync=multidisorder:pos=1,sld+2,midsld+2,endhost-3:ip_id=zero",
            _ => "--lua-desync=multidisorder:pos=1,midsld-1:ip_id=zero"
        };
        var options = "--wf-tcp-empty=1 --ipcache-hostname=1 --lua-init=@\"..\\lua\\wssize-compensate.lua\" --lua-init=@\"..\\lua\\wssize-retry.lua\"";
        if (mode == "ws-fake") options += " --blob=gz:0x00000000";
        var profile = "--name=GooglevideoWS --filter-tcp=443 --hostlist-domains=googlevideo.com --payload=all --in-range=-s1 --lua-desync=wssize_first_retry --lua-desync=wssize_compensate --in-range=x --lua-desync=wssize:wsize=1:scale=1 --payload=tls_client_hello " + actions + " --new";
        return (options, profile);
    }

    public static bool IsValidPortRange(string value)
    {
        if (string.IsNullOrWhiteSpace(value)) return false;
        foreach (var item in value.Replace(" ", "").Split(',', StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = item.Split('-');
            if (parts.Length is < 1 or > 2 || !int.TryParse(parts[0], out var start) || start is < 1 or > 65535)
                return false;
            var end = start;
            if (parts.Length == 2 && (!int.TryParse(parts[1], out end) || end is < 1 or > 65535 || end < start))
                return false;
        }
        return true;
    }

    private static GameFilterMode ParseGameMode(string value) => value.Trim().ToLowerInvariant() switch
    {
        "all" => GameFilterMode.All,
        "tcp" => GameFilterMode.Tcp,
        "udp" => GameFilterMode.Udp,
        _ => GameFilterMode.Disabled
    };

    public static string ReadText(string path)
    {
        try { return File.Exists(path) ? File.ReadAllText(path, Encoding.UTF8) : ""; }
        catch { return ""; }
    }
}

public sealed class GameFilterSettings
{
    public GameFilterMode Mode { get; set; } = GameFilterMode.Disabled;
    public string TcpRange { get; set; } = "1024-65535";
    public string UdpRange { get; set; } = "1024-65535";
}
