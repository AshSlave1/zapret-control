using System.Globalization;
using System.IO;
using System.Text;

namespace ZapretControl.Core;

public sealed class StrategyRating
{
    public DateTime Time { get; init; }
    public string Profile { get; init; } = "";
    public double CloudflareMbps { get; init; }
    public double YouTubeMbps { get; init; }
    public double Score { get; init; }
    public string TimeText => Time.ToString("dd.MM HH:mm");
}

public sealed class StrategyRatingService
{
    public static string RatingsPath { get; } = Path.Combine(ConfigService.AppDataDir, "strategy-ratings.csv");

    public void Append(StrategyRating rating)
    {
        try
        {
            Directory.CreateDirectory(ConfigService.AppDataDir);
            if (!File.Exists(RatingsPath))
                File.WriteAllText(RatingsPath, "timestamp;profile;cloudflare_mbps;youtube_mbps;score\r\n");

            var line = string.Join(';',
                rating.Time.ToString("O", CultureInfo.InvariantCulture),
                rating.Profile.Replace(';', ' '),
                rating.CloudflareMbps.ToString("F2", CultureInfo.InvariantCulture),
                rating.YouTubeMbps.ToString("F2", CultureInfo.InvariantCulture),
                rating.Score.ToString("F2", CultureInfo.InvariantCulture));
            File.AppendAllText(RatingsPath, line + "\r\n");
        }
        catch
        {
            // Рейтинг — вспомогательная функция, ошибки записи не критичны.
        }
    }

    public List<StrategyRating> LoadAll()
    {
        var result = new List<StrategyRating>();
        try
        {
            if (!File.Exists(RatingsPath))
                return result;

            foreach (var line in File.ReadLines(RatingsPath).Skip(1))
            {
                var parts = line.Split(';');
                if (parts.Length < 5) continue;
                if (!DateTime.TryParse(parts[0], CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var time)) continue;
                if (!double.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out var cf)) continue;
                if (!double.TryParse(parts[3], NumberStyles.Float, CultureInfo.InvariantCulture, out var yt)) continue;
                if (!double.TryParse(parts[4], NumberStyles.Float, CultureInfo.InvariantCulture, out var score)) continue;

                result.Add(new StrategyRating
                {
                    Time = time,
                    Profile = parts[1],
                    CloudflareMbps = cf,
                    YouTubeMbps = yt,
                    Score = score
                });
            }
        }
        catch
        {
            // Битый файл рейтинга не должен мешать запуску.
        }
        return result;
    }

    /// <summary>
    /// Лучший результат по каждому профилю: медиана не нужна — важен пик,
    /// потому что пользователь ищет стратегию, которая реально пробивает DPI.
    /// </summary>
    public Dictionary<string, double> LoadBestScores()
    {
        var result = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        foreach (var rating in LoadAll())
        {
            if (!result.TryGetValue(rating.Profile, out var best) || rating.Score > best)
                result[rating.Profile] = rating.Score;
        }
        return result;
    }

    public static double CalculateScore(double cloudflareMbps, double youtubeMbps) =>
        Math.Round(cloudflareMbps * 0.4 + youtubeMbps * 0.6, 2);
}
