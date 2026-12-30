using System.Collections.ObjectModel;
using System.ComponentModel;

namespace ZapretControl.Core;

public enum GameFilterMode
{
    Disabled,
    All,
    Tcp,
    Udp
}

public enum CheckStatus
{
    Ok,
    Warn,
    Fail,
    Info
}

public enum LogLevel
{
    Info,
    Warn,
    Error,
    Success
}

public sealed class StrategyProfile : INotifyPropertyChanged
{
    public string Name { get; init; } = "";
    public string FileName { get; init; } = "";
    public string FilePath { get; init; } = "";
    public List<string> Arguments { get; init; } = new();
    public string DesyncSummary { get; init; } = "";
    public string PortsSummary { get; init; } = "";
    public string RawCommand { get; init; } = "";
    public bool IsZapret2 { get; init; }
    public List<string> GlobalArguments { get; init; } = new();
    public List<StrategyInstance> Instances { get; init; } = new();
    public bool IsKnownGood { get; set; }
    public bool IsRecommended { get; set; }
    public string? Warning { get; set; }

    private double? _ratingScore;
    public double? RatingScore
    {
        get => _ratingScore;
        set
        {
            if (_ratingScore == value) return;
            _ratingScore = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(RatingScore)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(RatingText)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(HasRating)));
        }
    }

    public string RatingText => RatingScore is double score ? $"{score:F1}" : "—";
    public bool HasRating => RatingScore is not null;

    private bool _isTopRated;
    public bool IsTopRated
    {
        get => _isTopRated;
        set
        {
            if (_isTopRated == value) return;
            _isTopRated = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsTopRated)));
        }
    }

    private double? _lastCloudflare;
    private double? _lastYoutube;
    public string RatingDetail => HasRating
        ? $"Cloudflare {_lastCloudflare ?? 0:F1} · YouTube {_lastYoutube ?? 0:F1} Мбит/с"
        : "замер не выполнялся";

    public void SetRating(double score, double cloudflareMbps, double youtubeMbps)
    {
        _lastCloudflare = cloudflareMbps;
        _lastYoutube = youtubeMbps;
        _ratingScore = score;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(RatingScore)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(RatingText)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(HasRating)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(RatingDetail)));
    }

    private bool _isSelected;
    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (_isSelected == value)
                return;

            _isSelected = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsSelected)));
        }
    }

    private bool _isFavorite;
    public bool IsFavorite
    {
        get => _isFavorite;
        set
        {
            if (_isFavorite == value)
                return;

            _isFavorite = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsFavorite)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(FavoriteGlyph)));
        }
    }

    public string FavoriteGlyph => IsFavorite ? "★" : "☆";

    public event PropertyChangedEventHandler? PropertyChanged;

    public string BadgeText => IsKnownGood ? "ПРОВЕРЕНА" : "НЕ ПРОВЕРЕНА";
    public string WarningText => Warning ?? "";
    public bool HasWarning => !string.IsNullOrWhiteSpace(Warning);
    public bool HasInstances => Instances.Count > 0;
    public string InstancesSummary => Instances.Count == 0
        ? "Инстансы не распознаны"
        : $"{Instances.Count} инстанс(ов): {string.Join(", ", Instances.Select(i => i.Name).Take(4))}" +
          (Instances.Count > 4 ? $" +{Instances.Count - 4}" : "");
    public string Tooltip =>
        $"{Name}\n\n{DesyncSummary}\n{PortsSummary}\n\n{InstancesSummary}\n\n{FilePath}";
}

public sealed class StrategyInstance : INotifyPropertyChanged
{
    private string _name = "";
    private string _filters = "";
    private string _payload = "";
    private string _actions = "";
    private string _rawArgs = "";

    public string Name { get => _name; set { if (_name == value) return; _name = value; Raise(); } }
    public string Filters { get => _filters; set { if (_filters == value) return; _filters = value; Raise(); } }
    public string Extra { get; set; } = "";
    public string Payload { get => _payload; set { if (_payload == value) return; _payload = value; Raise(); } }
    public string Actions { get => _actions; set { if (_actions == value) return; _actions = value; Raise(); } }
    public string RawArgs { get => _rawArgs; set { if (_rawArgs == value) return; _rawArgs = value; Raise(); } }
    public List<string> Arguments { get; set; } = new();
    public List<string> ExtraArgs { get; set; } = new();
    public bool IsGlobalSegment { get; set; }

    public string DisplayText => IsGlobalSegment ? "(общие опции)" : string.IsNullOrWhiteSpace(Name) ? "(без имени)" : Name;
    public string Summary => IsGlobalSegment
        ? RawArgs
        : string.Join(" · ", new[] { Filters, Payload, Actions }.Where(s => !string.IsNullOrWhiteSpace(s)));

    public event PropertyChangedEventHandler? PropertyChanged;
    private void Raise()
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
    }
}

public sealed class CheckResult
{
    public string Name { get; init; } = "";
    public string Detail { get; init; } = "";
    public CheckStatus Status { get; init; } = CheckStatus.Info;
    public long DurationMs { get; init; }
    public string DurationText => DurationMs > 0 ? $"{DurationMs} мс" : "";
}

public sealed class LogEntry
{
    public DateTime Time { get; init; } = DateTime.Now;
    public string Message { get; init; } = "";
    public LogLevel Level { get; init; } = LogLevel.Info;
    public string TimeText => Time.ToString("HH:mm:ss");
    public string FullTimeText => Time.ToString("dd.MM HH:mm:ss");
}

public sealed class StatusEvent
{
    public DateTime Time { get; init; }
    public string State { get; init; } = "";
    public string Profile { get; init; } = "";
    public string Pid { get; init; } = "";
    public string Detail { get; init; } = "";
    public string TimeText => Time.ToString("dd.MM HH:mm:ss");
    public string Summary => string.IsNullOrWhiteSpace(Profile) ? State : $"{State} · {Profile}";
}

public sealed class WinwsProcessDetails
{
    public int Pid { get; init; }
    public int ParentPid { get; init; }
    public DateTime? StartTime { get; init; }
    public string WindowTitle { get; init; } = "";
    public string CommandLine { get; init; } = "";

    public string DisplayText
    {
        get
        {
            var lines = new List<string>
            {
                $"PID: {Pid}",
                $"Родитель: {(ParentPid > 0 ? ParentPid.ToString() : "—")}",
                $"Старт: {(StartTime is DateTime time ? time.ToString("dd.MM.yyyy HH:mm:ss") : "—")}",
                $"Заголовок: {(string.IsNullOrWhiteSpace(WindowTitle) ? "—" : WindowTitle)}",
                "Командная строка:",
                string.IsNullOrWhiteSpace(CommandLine) ? "—" : CommandLine
            };
            return string.Join(Environment.NewLine, lines);
        }
    }
}

public sealed class SpeedSample
{
    public DateTime Time { get; init; }
    public double CloudflareMbps { get; init; }
    public double YouTubeMbps { get; init; }
    public string TimeText => Time.ToString("dd.MM HH:mm");
}

public sealed class SiteCheckResult
{
    public string Domain { get; init; } = "";
    public string Url { get; init; } = "";
    public string Summary { get; init; } = "";
    public string Detail { get; init; } = "";
    public bool Ok { get; init; }
    public bool CanAddDomain { get; init; }
}

public sealed class RunningInfo
{
    public bool IsRunning { get; init; }
    public int[] Pids { get; init; } = Array.Empty<int>();
    public int? ManagedPid { get; init; }
    public DateTime? StartTime { get; init; }
    public string WindowTitle { get; init; } = "";
    public string PidsText => Pids.Length == 0 ? "—" : string.Join(", ", Pids);
}

public sealed record OperationResult(bool Success, string Message)
{
    public static OperationResult Ok(string message) => new(true, message);
    public static OperationResult Fail(string message) => new(false, message);
}

public sealed class AppConfig
{
    public string ZapretPath { get; set; } = "";
    public string SelectedProfile { get; set; } = "general (ALT)";
    public bool AutoStartApp { get; set; }
    public bool UseWallpaperBackground { get; set; } = true;
    public bool Scanlines { get; set; } = true;
    public bool MinimizeToTray { get; set; } = true;
    public bool AutoLockControl { get; set; } = true;
    public bool LockOnMinimize { get; set; } = true;
    public bool NotificationsEnabled { get; set; } = true;
    public bool ScheduledSpeedTests { get; set; }
    public List<string> FavoriteProfiles { get; set; } = new();
    public double? WindowLeft { get; set; }
    public double? WindowTop { get; set; }
    public double? WindowWidth { get; set; }
    public double? WindowHeight { get; set; }
    public bool WindowMaximized { get; set; }
    public List<string> KnownGoodProfiles { get; set; } = new() { "general (ALT)", "general (ALT5)" };
    public List<SpeedSample> SpeedHistory { get; set; } = new();
    public bool RestartBypassOnProfileChange { get; set; } = true;
}

public sealed class ListFileInfo
{
    public string Title { get; init; } = "";
    public string Path { get; init; } = "";
    public string Description { get; init; } = "";
    public string Content { get; init; } = "";
    public int LineCount { get; init; }
}
