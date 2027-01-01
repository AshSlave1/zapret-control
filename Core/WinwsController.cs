using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace ZapretControl.Core;

public sealed class WinwsController
{
    /// <summary>
    /// Маркер перезапуска от администратора. Новый экземпляр получает его
    /// и ждёт, пока старый освободит мьютекс, вместо того чтобы молча
    /// активировать старое окно и завершиться.
    /// </summary>
    public const string RelaunchArgument = "--elevated-relaunch";

    public const string SingleInstanceName = @"Local\ZapretControl.SingleInstance";

    private readonly Action<string, LogLevel> _log;
    private readonly object _gate = new();
    private Process? _managed;
    private int? _managedPid;

    public WinwsController(Action<string, LogLevel> log)
    {
        _log = log;
    }

    public int? ManagedPid
    {
        get
        {
            lock (_gate)
                return _managedPid;
        }
    }

    public static bool IsElevated
    {
        get
        {
            try
            {
                using var identity = WindowsIdentity.GetCurrent();
                var principal = new WindowsPrincipal(identity);
                return principal.IsInRole(WindowsBuiltInRole.Administrator);
            }
            catch
            {
                return false;
            }
        }
    }

    public RunningInfo GetRunningInfo(ZapretEnvironment? env = null)
    {
        var names = new List<string> { "winws2", "winws" };
        var processes = new List<Process>();
        foreach (var name in names)
        {
            try { processes.AddRange(Process.GetProcessesByName(name)); }
            catch { }
        }

        var pids = processes.Select(p => p.Id).OrderBy(id => id).ToArray();
        DateTime? startTime = null;
        var windowTitle = "";

        if (processes.Count > 0)
        {
            try { startTime = processes.Min(p => p.StartTime); }
            catch { }

            try
            {
                windowTitle = processes
                    .Select(p => p.MainWindowTitle)
                    .FirstOrDefault(t => !string.IsNullOrWhiteSpace(t)) ?? "";
            }
            catch { }
        }

        foreach (var process in processes)
            process.Dispose();

        int? managedPid = null;
        lock (_gate)
        {
            if (_managed is { HasExited: false })
                managedPid = _managed.Id;
            else
                _managedPid = null;
        }

        return new RunningInfo
        {
            IsRunning = pids.Length > 0,
            Pids = pids,
            ManagedPid = managedPid,
            StartTime = startTime,
            WindowTitle = windowTitle
        };
    }

    public WinwsProcessDetails? GetProcessDetails(int pid)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            if (!IsWinwsProcess(process.ProcessName))
                return null;

            DateTime? startTime = null;
            try { startTime = process.StartTime; } catch { }

            var title = "";
            try { title = process.MainWindowTitle; } catch { }

            var commandLine = "";
            var parentPid = 0;

            var cim = QueryViaCim(pid);
            if (cim is not null)
            {
                commandLine = cim.Value.CommandLine;
                parentPid = cim.Value.ParentPid;
            }
            else
            {
                QueryViaWmic(pid, out commandLine, out parentPid);
            }

            return new WinwsProcessDetails
            {
                Pid = pid,
                ParentPid = parentPid,
                StartTime = startTime,
                WindowTitle = title,
                CommandLine = commandLine
            };
        }
        catch
        {
            return null;
        }
    }

    private static (string CommandLine, int ParentPid)? QueryViaCim(int pid)
    {
        try
        {
            // wmic в Windows 11 упразднён, поэтому по умолчанию используем CIM.
            var script =
                $"$p = Get-CimInstance Win32_Process -Filter \"ProcessId={pid}\" | " +
                "Select-Object CommandLine,ParentProcessId; $p | ConvertTo-Json -Compress";
            var result = RunCapture(
                "powershell.exe",
                $"-NoProfile -NonInteractive -Command \"{script}\"");
            if (result.ExitCode != 0 || string.IsNullOrWhiteSpace(result.Output))
                return null;

            using var doc = JsonDocument.Parse(result.Output.Trim());
            var root = doc.RootElement;
            var commandLine = root.TryGetProperty("CommandLine", out var cl) && cl.ValueKind == JsonValueKind.String
                ? cl.GetString() ?? ""
                : "";
            var parentPid = root.TryGetProperty("ParentProcessId", out var pp) && pp.TryGetInt32(out var value)
                ? value
                : 0;
            return (commandLine, parentPid);
        }
        catch
        {
            return null;
        }
    }

    private static void QueryViaWmic(int pid, out string commandLine, out int parentPid)
    {
        commandLine = "";
        parentPid = 0;

        var wmic = Path.Combine(Environment.SystemDirectory, "wbem", "wmic.exe");
        if (!File.Exists(wmic))
            return;

        var result = RunCapture(
            wmic,
            $"process where processid={pid} get CommandLine,ParentProcessId /format:list");
        if (result.ExitCode != 0)
            return;

        foreach (var raw in result.Output.Split('\n'))
        {
            var line = raw.Trim();
            var equals = line.IndexOf('=');
            if (equals <= 0)
                continue;

            var key = line[..equals].Trim();
            var value = line[(equals + 1)..].Trim();
            if (key.Equals("CommandLine", StringComparison.OrdinalIgnoreCase))
                commandLine = value;
            else if (key.Equals("ParentProcessId", StringComparison.OrdinalIgnoreCase) &&
                     int.TryParse(value, out var parsedParent))
                parentPid = parsedParent;
        }
    }

    public async Task<OperationResult> StartAsync(ZapretEnvironment env, StrategyProfile profile)
    {
        if (!env.IsValid)
            return OperationResult.Fail(@"Папка zapret не найдена или в ней нет bin\winws2.exe.");

        var running = GetRunningInfo(env);
        if (running.IsRunning)
        {
            return OperationResult.Fail(
                $"Обход уже запущен (PID {running.PidsText}). Останови его кнопкой «ОСТАНОВИТЬ ОБХОД».");
        }

        var exe = env.WinwsExecutable;
        var psi = new ProcessStartInfo
        {
            FileName = exe,
            WorkingDirectory = env.BinPath,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };

        foreach (var argument in profile.Arguments)
            psi.ArgumentList.Add(argument);

        var process = new Process
        {
            StartInfo = psi,
            EnableRaisingEvents = true
        };

        var stderr = new StringBuilder();
        var exeName = Path.GetFileName(exe);

        process.OutputDataReceived += (_, e) =>
        {
            if (!string.IsNullOrWhiteSpace(e.Data))
                _log($"[{exeName}] " + e.Data, LogLevel.Info);
        };

        process.ErrorDataReceived += (_, e) =>
        {
            if (string.IsNullOrWhiteSpace(e.Data))
                return;

            stderr.AppendLine(e.Data);
            _log($"[{exeName}] " + e.Data, LogLevel.Warn);
        };

        process.Exited += (_, _) =>
        {
            _log($"{exeName} завершился (PID {process.Id}, код {SafeExitCode(process)}).", LogLevel.Warn);
            lock (_gate)
            {
                if (_managedPid == process.Id)
                {
                    _managedPid = null;
                    _managed = null;
                }
            }
        };

        try
        {
            if (!process.Start())
                return OperationResult.Fail($"Не удалось запустить {exeName}.");

            // Фиксируем PID сразу: иначе таймер статуса (1,5 с) успевает
            // увидеть живой winws2 до присвоения _managed и объявляет его
            // «внешним процессом».
            lock (_gate)
            {
                _managed = process;
                _managedPid = process.Id;
            }

            process.BeginOutputReadLine();
            process.BeginErrorReadLine();

            await Task.Delay(1300);

            if (process.HasExited)
            {
                lock (_gate)
                {
                    if (_managedPid == process.Id)
                    {
                        _managedPid = null;
                        _managed = null;
                    }
                }

                var error = stderr.ToString().Trim();
                var suffix = string.IsNullOrWhiteSpace(error) ? "" : $"\n{error}";
                return OperationResult.Fail(
                    $"{exeName} завершился сразу после запуска (код {process.ExitCode}).{suffix}");
            }

            _log($"Запущена стратегия «{profile.Name}» (PID {process.Id}).", LogLevel.Success);
            return OperationResult.Ok($"Обход запущен: {profile.Name} (PID {process.Id}).");
        }
        catch (Exception ex)
        {
            lock (_gate)
            {
                if (_managed is not null && _managed == process)
                {
                    _managedPid = null;
                    _managed = null;
                }
            }

            process.Dispose();
            return OperationResult.Fail(
                $@"Не удалось запустить {exeName}. Проверь права администратора и наличие файлов в bin." +
                "\n" + ex.Message);
        }
    }

    public async Task<OperationResult> StopManagedAsync()
    {
        Process? process;
        lock (_gate)
            process = _managed;

        if (process is null)
            return OperationResult.Fail("Этот процесс запущен не приложением. Остановка внешнего процесса заблокирована.");

        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));
            }

            _log("Обход остановлен приложением.", LogLevel.Success);
            return OperationResult.Ok("Обход остановлен.");
        }
        catch (Exception ex)
        {
            return OperationResult.Fail("Не удалось остановить winws2.exe: " + ex.Message);
        }
        finally
        {
            lock (_gate)
            {
                _managed = null;
                _managedPid = null;
            }
        }
    }

    public async Task<OperationResult> StopExternalAsync(int pid)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            if (!IsWinwsProcess(process.ProcessName))
                return OperationResult.Fail($"Процесс PID {pid} — не winws2.exe.");

            process.Kill(entireProcessTree: true);
            await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));
            _log($"Внешний процесс {process.ProcessName}.exe (PID {pid}) остановлен после подтверждения.", LogLevel.Warn);
            return OperationResult.Ok($"Процесс PID {pid} остановлен.");
        }
        catch (Exception ex)
        {
            return OperationResult.Fail($"Не удалось остановить PID {pid}: {ex.Message}");
        }
    }

    private static bool IsWinwsProcess(string processName) =>
        processName.Equals("winws2", StringComparison.OrdinalIgnoreCase) ||
        processName.Equals("winws", StringComparison.OrdinalIgnoreCase);

    public (bool? Enabled, string Raw) GetTcpTimestamps()
    {
        var result = RunCapture("netsh", "interface tcp show global");
        if (result.ExitCode != 0)
            return (null, string.IsNullOrWhiteSpace(result.Output) ? "не удалось прочитать" : result.Output.Trim());

        foreach (var line in result.Output.Split('\n'))
        {
            var lower = line.ToLowerInvariant();
            if (!lower.Contains("timestamps") && !lower.Contains("метки времени"))
                continue;

            if (lower.Contains("enabled") || lower.Contains("включен"))
                return (true, line.Trim());
            if (lower.Contains("disabled") || lower.Contains("отключен"))
                return (false, line.Trim());
        }

        return (null, result.Output.Trim());
    }

    public (bool Running, string Detail) GetWinDivertStatus()
    {
        var states = new List<string>();
        var running = false;

        foreach (var service in new[] { "WinDivert", "WinDivert14" })
        {
            var result = RunCapture("sc", $"query {service}");
            if (result.ExitCode != 0)
                continue;

            var match = Regex.Match(
                result.Output,
                @"\b(RUNNING|STOPPED|START_PENDING|STOP_PENDING|PAUSED|UNKNOWN)\b",
                RegexOptions.IgnoreCase);
            var state = match.Success ? match.Groups[1].Value.ToUpperInvariant() : "UNKNOWN";
            states.Add($"{service}: {state}");
            if (state == "RUNNING")
                running = true;
        }

        return states.Count == 0
            ? (false, "служба не установлена")
            : (running, string.Join(" · ", states));
    }

    public List<string> GetConflictingProcesses()
    {
        var names = new[] { "goodbyedpi", "GoodbyeDPI", "spoofdpi", "byedpi", "zapret" };
        var found = new List<string>();

        foreach (var name in names)
        {
            try
            {
                foreach (var process in Process.GetProcessesByName(name))
                {
                    found.Add($"{process.ProcessName} (PID {process.Id})");
                    process.Dispose();
                }
            }
            catch { }
        }

        return found.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    public static bool RelaunchElevated()
    {
        try
        {
            var exe = Environment.ProcessPath;
            if (string.IsNullOrWhiteSpace(exe) ||
                Path.GetFileName(exe).Equals("dotnet.exe", StringComparison.OrdinalIgnoreCase))
                return false;

            Process.Start(new ProcessStartInfo
            {
                FileName = exe,
                // Маркер нужен, чтобы новый экземпляр дождался освобождения
                // мьютекса, а не завершился как «второй экземпляр».
                Arguments = RelaunchArgument,
                UseShellExecute = true,
                Verb = "runas"
            });
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static int SafeExitCode(Process process)
    {
        try { return process.ExitCode; }
        catch { return -1; }
    }

    private static (int ExitCode, string Output) RunCapture(string fileName, string arguments)
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = fileName,
                Arguments = arguments,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = GetConsoleEncoding(),
                StandardErrorEncoding = GetConsoleEncoding()
            };

            using var process = Process.Start(psi);
            if (process is null)
                return (-1, "");

            var output = process.StandardOutput.ReadToEnd();
            var error = process.StandardError.ReadToEnd();
            process.WaitForExit(8000);
            return (process.ExitCode, string.Join('\n', new[] { output, error }.Where(s => !string.IsNullOrWhiteSpace(s))));
        }
        catch (Exception ex)
        {
            return (-1, ex.Message);
        }
    }

    private static Encoding GetConsoleEncoding()
    {
        try { return Encoding.GetEncoding(CultureInfo.CurrentCulture.TextInfo.OEMCodePage); }
        catch { return Encoding.UTF8; }
    }
}
