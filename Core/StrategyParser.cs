using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace ZapretControl.Core;

public static class StrategyParser
{
    private static readonly string[] WinwsTokens = { "winws2.exe", "winws.exe" };

    public static List<StrategyProfile> ParseAll(
        ZapretEnvironment env,
        IReadOnlyCollection<string> knownGood,
        Action<string, LogLevel>? log = null)
    {
        var result = new List<StrategyProfile>();
        if (!Directory.Exists(env.RootPath))
            return result;

        IEnumerable<string> files;
        try
        {
            files = Directory.EnumerateFiles(env.RootPath, "*.bat", SearchOption.TopDirectoryOnly)
                .Where(f => !Path.GetFileName(f).Equals("service.bat", StringComparison.OrdinalIgnoreCase))
                .OrderBy(f => f, StringComparer.CurrentCultureIgnoreCase);
        }
        catch (Exception ex)
        {
            log?.Invoke($"Не удалось прочитать папку стратегий: {ex.Message}", LogLevel.Error);
            return result;
        }

        foreach (var file in files)
        {
            try
            {
                var profile = ParseFile(env, file, knownGood);
                if (profile is not null)
                    result.Add(profile);
            }
            catch (Exception ex)
            {
                log?.Invoke($"Стратегия {Path.GetFileName(file)} пропущена: {ex.Message}", LogLevel.Warn);
            }
        }

        return result
            .OrderByDescending(p => p.IsKnownGood)
            .ThenByDescending(p => p.IsRecommended)
            .ThenBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    public static StrategyProfile? ParseFile(
        ZapretEnvironment env,
        string filePath,
        IReadOnlyCollection<string> knownGood)
    {
        var lines = File.ReadAllLines(filePath, Encoding.UTF8);
        var rawCommand = ExtractWinwsCommand(lines);
        if (string.IsNullOrWhiteSpace(rawCommand))
            return null;

        var rawTokens = Tokenize(rawCommand);
        var expanded = Tokenize(env.ExpandVariables(rawCommand));
        var args = expanded.Where(t => !IsExecutableToken(t)).ToList();
        if (args.Count == 0)
            return null;

        var isZapret2 = rawTokens.Any(t => t.Contains("winws2.exe", StringComparison.OrdinalIgnoreCase)) ||
                        File.Exists(env.Winws2Exe);

        var desync = new List<string>();
        foreach (var arg in args)
        {
            foreach (var prefix in new[] { "--lua-desync=", "--dpi-desync=" })
            {
                if (!arg.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    continue;

                var action = arg[prefix.Length..].Split(':', 2)[0].Trim();
                if (action.Length > 0 && !desync.Contains(action, StringComparer.OrdinalIgnoreCase))
                    desync.Add(action);
            }
        }

        var wfTcp = args.FirstOrDefault(a => a.StartsWith("--wf-tcp-out=", StringComparison.OrdinalIgnoreCase))
                    ?? args.FirstOrDefault(a => a.StartsWith("--wf-tcp=", StringComparison.OrdinalIgnoreCase));
        var wfUdp = args.FirstOrDefault(a => a.StartsWith("--wf-udp-out=", StringComparison.OrdinalIgnoreCase))
                    ?? args.FirstOrDefault(a => a.StartsWith("--wf-udp=", StringComparison.OrdinalIgnoreCase));

        var ports = new List<string>();
        if (wfTcp is not null) ports.Add("TCP " + Shorten(ValueOf(wfTcp), 48));
        if (wfUdp is not null) ports.Add("UDP " + Shorten(ValueOf(wfUdp), 48));

        var instances = ParseInstances(args, env);
        var name = Path.GetFileNameWithoutExtension(filePath);
        var isKnownGood = knownGood.Any(k => k.Equals(name, StringComparison.OrdinalIgnoreCase));
        // Рекомендуем то, что пользователь сам отметил рабочим. Жёсткое «general»
        // для zapret 2 неверно: это multisplit+seqovl, который TSPU давно
        // разбирает, — обход стартует, но трафик не пробивает.
        var recommendedName = knownGood.FirstOrDefault()
                              ?? (isZapret2 ? "general (ALT)" : "general");
        var profile = new StrategyProfile
        {
            Name = name,
            FileName = Path.GetFileName(filePath),
            FilePath = filePath,
            Arguments = args,
            GlobalArguments = instances.GlobalArguments,
            RawCommand = rawCommand,
            IsZapret2 = isZapret2,
            Instances = instances.Instances,
            DesyncSummary = desync.Count > 0 ? string.Join(" + ", desync) : "без desync",
            PortsSummary = string.Join(" · ", ports),
            IsKnownGood = isKnownGood,
            IsRecommended = name.Equals(recommendedName, StringComparison.OrdinalIgnoreCase),
            Warning = name.Contains("ALT5", StringComparison.OrdinalIgnoreCase) || name.Contains("EXP", StringComparison.OrdinalIgnoreCase)
                ? "Возможны просадки скорости и ретрансмиссии."
                : null
        };

        return profile;
    }

    private static (List<string> GlobalArguments, List<StrategyInstance> Instances) ParseInstances(
        IReadOnlyList<string> args,
        ZapretEnvironment env)
    {
        var newIndex = IndexOfNew(args);
        if (newIndex < 0)
        {
            // zapret 1: инстансов нет, все аргументы глобальные.
            return (args.ToList(), new List<StrategyInstance>());
        }

        // В v2 глобальные аргументы — всё до первого --new.
        // Внимание: в .bat они идут и после --new («--template=h --import=i --new»),
        // поэтому первый сегмент до --new — это общие настройки запуска.
        var global = args.Take(newIndex).ToList();
        var instances = new List<StrategyInstance>();
        var current = new List<string>();

        for (var i = newIndex; i < args.Count; i++)
        {
            var arg = args[i];
            if (arg.Equals("--new", StringComparison.OrdinalIgnoreCase))
            {
                Flush(current, instances);
                current = new List<string>();
                continue;
            }
            current.Add(arg);
        }
        Flush(current, instances);

        return (global, instances);
    }

    private static void Flush(List<string> tokens, List<StrategyInstance> instances)
    {
        if (tokens.Count == 0)
            return;

        // Сегмент без имени и фильтров — это не инстанс, а общие шаблоны/импорты
        // между --new (--template=h --import=i). Его нужно приклеить к глобальным
        // аргументам, чтобы winws2 получил его как в исходном .bat.
        var hasName = tokens.Any(t => t.StartsWith("--name=", StringComparison.OrdinalIgnoreCase));
        var hasFilter = tokens.Any(t => t.StartsWith("--filter-", StringComparison.OrdinalIgnoreCase));
        if (!hasName && !hasFilter)
        {
            instances.Add(new StrategyInstance { Arguments = tokens.ToList(), IsGlobalSegment = true });
            return;
        }

        var instance = new StrategyInstance { Arguments = tokens.ToList() };
        var filters = new List<string>();
        var extra = new List<string>();
        var payload = new List<string>();
        var actions = new List<string>();

        foreach (var token in tokens)
        {
            if (token.StartsWith("--name=", StringComparison.OrdinalIgnoreCase))
                instance.Name = token["--name=".Length..].Trim('"');
            else if (token.StartsWith("--filter-", StringComparison.OrdinalIgnoreCase))
                filters.Add(token);
            else if (token.StartsWith("--payload=", StringComparison.OrdinalIgnoreCase))
                payload.Add(token);
            else if (token.StartsWith("--lua-desync=", StringComparison.OrdinalIgnoreCase) ||
                     token.StartsWith("--dpi-desync=", StringComparison.OrdinalIgnoreCase))
                actions.Add(token);
            else
                extra.Add(token);
        }

        instance.Filters = string.Join(" ", filters);
        instance.Extra = string.Join(" ", extra);
        instance.Payload = string.Join(" ", payload);
        instance.Actions = string.Join(" ", actions);
        instance.RawArgs = string.Join(" ", tokens);
        instances.Add(instance);
    }

    private static int IndexOfNew(IReadOnlyList<string> args)
    {
        for (var i = 0; i < args.Count; i++)
        {
            if (args[i].Equals("--new", StringComparison.OrdinalIgnoreCase))
                return i;
        }
        return -1;
    }

    private static bool IsExecutableToken(string token)
    {
        var trimmed = token.Trim('"');
        if (trimmed.Length == 0)
            return false;
        if (trimmed.StartsWith("--", StringComparison.Ordinal))
            return false;
        return trimmed.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ||
               trimmed.Contains("winws", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Собирает аргументы winws2 из глобальных аргументов и сегментов-инстансов
    /// в исходном порядке (каждый сегмент отделяется --new).
    /// </summary>
    public static List<string> BuildArguments(
        IReadOnlyList<string> globalArguments,
        IReadOnlyList<StrategyInstance> instances)
    {
        var result = new List<string>(globalArguments);
        foreach (var instance in instances)
        {
            result.Add("--new");
            if (instance.IsGlobalSegment)
                result.AddRange(instance.Arguments);
            else
                result.AddRange(BuildInstanceArguments(instance));
        }
        return result;
    }

    private static IEnumerable<string> BuildInstanceArguments(StrategyInstance instance)
    {
        var args = new List<string>();
        if (!string.IsNullOrWhiteSpace(instance.Name))
            args.Add($"--name={instance.Name.Trim('"')}");

        args.AddRange(Tokenize(instance.Filters ?? ""));
        args.AddRange(Tokenize(instance.Extra ?? ""));
        args.AddRange(Tokenize(instance.Payload ?? ""));
        args.AddRange(Tokenize(instance.Actions ?? ""));
        return args;
    }

    /// <summary>
    /// Перезаписывает .bat профиля, сохраняя служебную часть (шапку) нетронутой.
    /// </summary>
    public static OperationResult SaveProfile(
        ZapretEnvironment env,
        StrategyProfile profile,
        IReadOnlyList<string> globalArguments,
        IReadOnlyList<StrategyInstance> instances)
    {
        try
        {
            if (!File.Exists(profile.FilePath))
                return OperationResult.Fail("Файл стратегии не найден на диске.");

            var lines = File.ReadAllLines(profile.FilePath, Encoding.UTF8).ToList();
            var (prefix, suffix) = SplitAroundCommand(lines);
            var arguments = RestoreServiceVariables(
                env,
                BuildArguments(globalArguments, instances)
                    .Select(arg => Relativize(env, arg))
                    .ToList());

            if (arguments.Count == 0)
                return OperationResult.Fail("Пустая стратегия: нет аргументов winws2.");

            var validation = ValidateArguments(env, arguments);
            if (!validation.Ok)
                return OperationResult.Fail(validation.Message);

            var sb = new StringBuilder();
            foreach (var line in prefix)
                sb.AppendLine(line);

            var exe = profile.IsZapret2 || env.IsZapret2 ? "winws2.exe" : "winws.exe";
            sb.AppendLine($"start \"zapret: %~n0\" /min \"%BIN%{exe}\" ^");
            var rootHasSpaces = env.RootPath.Contains(' ');
            for (var i = 0; i < arguments.Count; i++)
                sb.AppendLine("  " + QuoteForBat(arguments[i], rootHasSpaces) + (i < arguments.Count - 1 ? " ^" : ""));

            foreach (var line in suffix)
                sb.AppendLine(line);

            File.Copy(profile.FilePath, profile.FilePath + ".bak", overwrite: true);
            File.WriteAllText(profile.FilePath, sb.ToString(), new UTF8Encoding(false));
            return OperationResult.Ok($"Стратегия сохранена: {profile.FileName}.");
        }
        catch (Exception ex)
        {
            return OperationResult.Fail("Не удалось сохранить стратегию: " + ex.Message);
        }
    }

    public static OperationResult EditToDraft(
        ZapretEnvironment env,
        StrategyProfile profile,
        IReadOnlyList<string> globalArguments,
        IReadOnlyList<StrategyInstance> instances)
    {
        var arguments = BuildArguments(globalArguments, instances)
            .Select(arg => Relativize(env, arg))
            .ToList();
        if (arguments.Count == 0)
            return OperationResult.Fail("Пустая стратегия: нет аргументов winws2.");
        var validation = ValidateArguments(env, arguments);
        return validation.Ok ? OperationResult.Ok("OK") : OperationResult.Fail(validation.Message);
    }

    private static (bool Ok, string Message) ValidateArguments(ZapretEnvironment env, IEnumerable<string> arguments)
    {
        foreach (var argument in arguments)
        {
            if (!argument.StartsWith("--lua-init=", StringComparison.OrdinalIgnoreCase) &&
                !argument.StartsWith("--hostlist=", StringComparison.OrdinalIgnoreCase) &&
                !argument.StartsWith("--hostlist-exclude=", StringComparison.OrdinalIgnoreCase) &&
                !argument.StartsWith("--hostlist-domains=", StringComparison.OrdinalIgnoreCase) &&
                !argument.StartsWith("--ipset=", StringComparison.OrdinalIgnoreCase) &&
                !argument.StartsWith("--ipset-exclude=", StringComparison.OrdinalIgnoreCase))
                continue;

            var equals = argument.IndexOf('=');
            if (equals < 0) continue;
            var value = argument[(equals + 1)..].Trim('"');
            if (value.StartsWith('@'))
                value = value[1..].Trim('"');
            if (value.Contains('%')) continue;

            if (value.StartsWith("..\\") || value.StartsWith("../"))
                value = Path.GetFullPath(Path.Combine(env.BinPath, value));

            var path = Path.IsPathRooted(value) ? value : Path.Combine(env.RootPath, value);
            var isLua = argument.StartsWith("--lua-init=", StringComparison.OrdinalIgnoreCase);
            if (isLua && !File.Exists(path))
                return (false, $"Не найден Lua-файл: {value}");
            if (isLua) continue;

            if (!File.Exists(path) && argument.Contains("hostlist-domains", StringComparison.OrdinalIgnoreCase))
                continue;
        }

        var sanitized = arguments.Where(a => !a.Contains('%')).ToArray();
        if (sanitized.Any(a => a.Contains('\n') || a.Contains('\r')))
            return (false, "Аргументы не должны содержать переносы строк.");

        return (true, "OK");
    }

    private static string QuoteForBat(string token, bool rootHasSpaces)
    {
        var equals = token.IndexOf('=');
        if (equals > 0 && token.StartsWith("--", StringComparison.Ordinal))
        {
            var key = token[..(equals + 1)];
            var value = token[(equals + 1)..].Trim('"');
            var isPath = value.Contains("%~dp0", StringComparison.OrdinalIgnoreCase) ||
                         value.Contains("%LISTS%", StringComparison.OrdinalIgnoreCase) ||
                         value.Contains("%LUA%", StringComparison.OrdinalIgnoreCase) ||
                         value.Contains("%BIN%", StringComparison.OrdinalIgnoreCase);
            if (value.Contains(' ') || isPath)
                return key + "\"" + value + "\"";
            return key + value;
        }

        return token;
    }

    /// <summary>
    /// Возвращает тумблеры Game Filter / YouTube WS в .bat символическими переменными
    /// (%GameFilterTCP%, %GameFilterUDP%, %YoutubeWSOptions%, %YoutubeWSProfile%),
    /// чтобы после сохранения профиля они продолжали влиять на запуск.
    /// </summary>
    private static List<string> RestoreServiceVariables(ZapretEnvironment env, List<string> arguments)
    {
        var result = new List<string>(arguments.Count);
        var tcp = env.GameFilterTcpValue;
        var udp = env.GameFilterUdpValue;

        foreach (var token in arguments)
        {
            var value = token;
            if (token.StartsWith("--wf-tcp-out=", StringComparison.OrdinalIgnoreCase) ||
                token.StartsWith("--wf-tcp=", StringComparison.OrdinalIgnoreCase) && !token.StartsWith("--wf-tcp-empty", StringComparison.OrdinalIgnoreCase))
            {
                if (value.EndsWith("," + tcp, StringComparison.OrdinalIgnoreCase))
                    value = value[..^(tcp.Length)] + "%GameFilterTCP%";
            }
            else if (token.StartsWith("--wf-udp-out=", StringComparison.OrdinalIgnoreCase) ||
                     token.StartsWith("--wf-udp=", StringComparison.OrdinalIgnoreCase))
            {
                if (value.EndsWith("," + udp, StringComparison.OrdinalIgnoreCase))
                    value = value[..^(udp.Length)] + "%GameFilterUDP%";
            }
            else if (token.StartsWith("--filter-tcp=", StringComparison.OrdinalIgnoreCase))
            {
                var equals = token.IndexOf('=');
                if (string.Equals(token[(equals + 1)..], tcp, StringComparison.OrdinalIgnoreCase))
                    value = token[..(equals + 1)] + "%GameFilterTCP%";
            }
            else if (token.StartsWith("--filter-udp=", StringComparison.OrdinalIgnoreCase))
            {
                var equals = token.IndexOf('=');
                if (string.Equals(token[(equals + 1)..], udp, StringComparison.OrdinalIgnoreCase))
                    value = token[..(equals + 1)] + "%GameFilterUDP%";
            }

            result.Add(value);
        }

        return RestoreYoutubeWsVariables(env, result);
    }

    private static List<string> RestoreYoutubeWsVariables(ZapretEnvironment env, List<string> arguments)
    {
        var (options, profile) = env.YoutubeWsVariables;
        if (string.IsNullOrWhiteSpace(options) || string.IsNullOrWhiteSpace(profile))
            return arguments;

        var result = CollapseRun(arguments, Tokenize(options), "%YoutubeWSOptions%");

        var profileTokens = Tokenize(profile).ToList();
        if (profileTokens.Count > 0 && profileTokens[^1].Equals("--new", StringComparison.OrdinalIgnoreCase))
            profileTokens.RemoveAt(profileTokens.Count - 1);
        if (profileTokens.Count == 0)
            return result;

        var collapsed = new List<string>(result.Count);
        var segment = new List<string>();
        foreach (var token in result)
        {
            if (token.Equals("--new", StringComparison.OrdinalIgnoreCase))
            {
                FlushSegment(collapsed, segment, profileTokens);
                segment.Clear();
                // %YoutubeWSProfile% уже содержит финальный --new — не дублируем разделитель.
                if (collapsed.Count > 0 && collapsed[^1] == "%YoutubeWSProfile%")
                    continue;
                collapsed.Add(token);
                continue;
            }
            segment.Add(token);
        }
        FlushSegment(collapsed, segment, profileTokens);
        return collapsed;
    }

    private static void FlushSegment(List<string> output, List<string> segment, List<string> profileTokens)
    {
        if (segment.Count == profileTokens.Count && SameMultiset(segment, profileTokens))
        {
            output.Add("%YoutubeWSProfile%");
            return;
        }
        output.AddRange(segment);
    }

    private static bool SameMultiset(List<string> left, List<string> right)
    {
        var a = left.Select(v => v.ToLowerInvariant()).OrderBy(v => v, StringComparer.Ordinal).ToList();
        var b = right.Select(v => v.ToLowerInvariant()).OrderBy(v => v, StringComparer.Ordinal).ToList();
        return a.SequenceEqual(b, StringComparer.Ordinal);
    }

    private static List<string> CollapseRun(IReadOnlyList<string> arguments, IReadOnlyList<string> run, string replacement)
    {
        if (run.Count == 0 || arguments.Count < run.Count)
            return arguments.ToList();

        var result = new List<string>();
        for (var i = 0; i < arguments.Count;)
        {
            if (i + run.Count <= arguments.Count && MatchesRun(arguments, i, run))
            {
                result.Add(replacement);
                i += run.Count;
                continue;
            }
            result.Add(arguments[i]);
            i++;
        }
        return result;
    }

    private static bool MatchesRun(IReadOnlyList<string> arguments, int start, IReadOnlyList<string> run)
    {
        for (var j = 0; j < run.Count; j++)
        {
            if (!string.Equals(arguments[start + j], run[j], StringComparison.OrdinalIgnoreCase))
                return false;
        }
        return true;
    }

    private static string Relativize(ZapretEnvironment env, string token)
    {
        if (string.IsNullOrWhiteSpace(env.RootPath))
            return token;

        var root = env.RootPath.TrimEnd('\\', '/') + "\\";
        var normalized = token.Replace('/', '\\');
        var index = normalized.IndexOf(root, StringComparison.OrdinalIgnoreCase);
        if (index < 0)
            return token;

        return normalized[..index] + "%~dp0" + normalized[(index + root.Length)..];
    }

    public static string? ExtractWinwsCommand(string[] lines)
    {
        var sb = new StringBuilder();
        var collecting = false;

        foreach (var raw in lines)
        {
            var line = raw.TrimEnd();
            if (!collecting)
            {
                var token = WinwsTokens.FirstOrDefault(t => line.Contains(t, StringComparison.OrdinalIgnoreCase));
                if (token is null)
                    continue;

                collecting = true;
                var idx = line.IndexOf(token, StringComparison.OrdinalIgnoreCase);
                var after = line[(idx + token.Length)..].TrimStart();
                if (after.StartsWith('"'))
                    after = after[1..];

                var continues = after.TrimEnd().EndsWith('^');
                if (continues)
                    after = after.TrimEnd()[..^1];

                sb.Append(after);
                if (!continues)
                    break;
                continue;
            }

            if (string.IsNullOrWhiteSpace(line))
            {
                // cmd.exe продолжает сборку команды после пустой строки — пропускаем её,
                // чтобы не обрезать стратегию на первом же отступе.
                sb.Append(' ');
                continue;
            }

            var cont = line.EndsWith('^');
            var part = cont ? line[..^1] : line;
            sb.Append(' ').Append(part);
            if (!cont)
                break;
        }

        return sb.ToString().Trim();
    }

    public static (List<string> Prefix, List<string> Suffix) SplitAroundCommand(List<string> lines)
    {
        var prefix = new List<string>();
        var suffix = new List<string>();
        var inCommand = false;
        var done = false;

        foreach (var raw in lines)
        {
            var line = raw.TrimEnd();
            if (done)
            {
                suffix.Add(raw);
                continue;
            }

            if (!inCommand)
            {
                var isCommandLine = WinwsTokens.Any(t => line.Contains(t, StringComparison.OrdinalIgnoreCase));
                if (!isCommandLine)
                {
                    prefix.Add(raw);
                    continue;
                }

                inCommand = line.EndsWith('^');
                if (!inCommand)
                    done = true;
                continue;
            }

            var continues = line.EndsWith('^');
            if (!continues && !string.IsNullOrWhiteSpace(line))
            {
                inCommand = false;
                done = true;
            }
        }

        return (prefix, suffix);
    }

    public static List<string> Tokenize(string command)
    {
        var result = new List<string>();
        var current = new StringBuilder();
        var inQuotes = false;

        foreach (var c in command)
        {
            if (c == '"')
            {
                inQuotes = !inQuotes;
                continue;
            }

            if (char.IsWhiteSpace(c) && !inQuotes)
            {
                if (current.Length > 0)
                {
                    result.Add(current.ToString());
                    current.Clear();
                }
                continue;
            }

            current.Append(c);
        }

        if (current.Length > 0)
            result.Add(current.ToString());

        return result;
    }

    private static string ValueOf(string arg)
    {
        var equals = arg.IndexOf('=');
        return equals < 0 ? arg : arg[(equals + 1)..];
    }

    public static string QuoteToken(string token)
    {
        if (token.Length == 0)
            return token;

        var equals = token.IndexOf('=');
        if (equals > 0 && token.StartsWith("--", StringComparison.Ordinal))
        {
            var key = token[..(equals + 1)];
            var value = token[(equals + 1)..];
            if (value.Contains(' ') || value.Contains('\t'))
                return key + "\"" + value.Trim('"') + "\"";
            return token;
        }

        return token.Contains(' ') ? "\"" + token + "\"" : token;
    }

    private static string Shorten(string value, int max)
    {
        value = value.Trim();
        return value.Length <= max ? value : value[..(max - 1)] + "…";
    }
}
