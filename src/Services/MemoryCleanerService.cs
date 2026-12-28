using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security;
using System.Security.Principal;
using System.Text;
using System.Text.Json;

namespace MyDesktopWife.Services;

public readonly record struct MemorySnapshot(int UsagePercent, long TotalMb, long AvailableMb, long UsedMb);

public sealed class MemoryCleanReport
{
    public string Timestamp { get; set; } = "";
    public bool Skipped { get; set; }
    public string? Reason { get; set; }
    public long FreedMb { get; set; }
    public int BeforePercent { get; set; }
    public int AfterPercent { get; set; }
    public bool PurgedStandby { get; set; }
}

/// <summary>
/// Deep RAM cleaner mirroring MSI Center's "Free up memory" (Working Set trim + NT Standby List purge)
/// with zero-footprint CLI mode (`MyDesktopWife.exe --clean-ram`) scheduled via Windows Task Scheduler.
/// </summary>
public static class MemoryCleanerService
{
    public const string TaskName = "MyDesktopWife_AutoCleanRam";
    private const int TASK_CREATE_OR_UPDATE = 6;
    private const int TASK_LOGON_INTERACTIVE_TOKEN = 3;
    private const string TaskSddl = "D:(A;;FA;;;BA)(A;;FA;;;SY)(A;;GRGX;;;AU)";

    private const uint PROCESS_SET_QUOTA = 0x0100;
    private const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;
    private const uint TOKEN_ADJUST_PRIVILEGES = 0x0020;
    private const uint TOKEN_QUERY = 0x0008;
    private const uint SE_PRIVILEGE_ENABLED = 0x00000002;
    private const int SystemMemoryListInformation = 80;
    private const int MemoryEmptyWorkingSets = 2;
    private const int MemoryFlushModifiedList = 3;
    private const int MemoryPurgeStandbyList = 4;

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    private static string ReportPath => Path.Combine(AppContext.BaseDirectory, "Data", "ram_clean_last.json");
    private static string ForceFlagPath => Path.Combine(AppContext.BaseDirectory, "Data", "ram_clean_force.flag");

    private static void WriteForceFlag()
    {
        try
        {
            var dir = Path.GetDirectoryName(ForceFlagPath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            File.WriteAllText(ForceFlagPath, "1");
        }
        catch { }
    }

    private static void ClearForceFlag()
    {
        try { if (File.Exists(ForceFlagPath)) File.Delete(ForceFlagPath); } catch { }
    }

    public static bool ConsumeForceFlag()
    {
        try
        {
            if (!File.Exists(ForceFlagPath)) return false;
            var age = DateTime.UtcNow - File.GetLastWriteTimeUtc(ForceFlagPath);
            File.Delete(ForceFlagPath);
            return age.TotalSeconds <= 20;
        }
        catch
        {
            return false;
        }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
    private struct MEMORYSTATUSEX
    {
        public uint dwLength;
        public uint dwMemoryLoad;
        public ulong ullTotalPhys;
        public ulong ullAvailPhys;
        public ulong ullTotalPageFile;
        public ulong ullAvailPageFile;
        public ulong ullTotalVirtual;
        public ulong ullAvailVirtual;
        public ulong ullAvailExtendedVirtual;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct LUID { public uint LowPart; public int HighPart; }

    [StructLayout(LayoutKind.Sequential)]
    private struct TOKEN_PRIVILEGES
    {
        public uint PrivilegeCount;
        public LUID Luid;
        public uint Attributes;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX lpBuffer);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint dwDesiredAccess, [MarshalAs(UnmanagedType.Bool)] bool bInheritHandle, int dwProcessId);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr hObject);

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentProcess();

    [DllImport("psapi.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EmptyWorkingSet(IntPtr hProcess);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool OpenProcessToken(IntPtr ProcessHandle, uint DesiredAccess, out IntPtr TokenHandle);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool LookupPrivilegeValue(string? lpSystemName, string lpName, out LUID lpLuid);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AdjustTokenPrivileges(
        IntPtr TokenHandle,
        [MarshalAs(UnmanagedType.Bool)] bool DisableAllPrivileges,
        ref TOKEN_PRIVILEGES NewState,
        uint BufferLength,
        IntPtr PreviousState,
        IntPtr ReturnLength);

    [DllImport("ntdll.dll")]
    private static extern int NtSetSystemInformation(int SystemInformationClass, ref int SystemInformation, int SystemInformationLength);

    public static MemorySnapshot GetMemorySnapshot()
    {
        try
        {
            var ms = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
            if (GlobalMemoryStatusEx(ref ms) && ms.ullTotalPhys > 0)
            {
                long totalMb = (long)(ms.ullTotalPhys / (1024 * 1024));
                long availMb = (long)(ms.ullAvailPhys / (1024 * 1024));
                return new MemorySnapshot((int)ms.dwMemoryLoad, totalMb, availMb, Math.Max(0, totalMb - availMb));
            }
        }
        catch { }
        return new MemorySnapshot(0, 0, 0, 0);
    }

    public static bool IsProcessElevated()
    {
        try
        {
            using var id = WindowsIdentity.GetCurrent();
            return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch
        {
            return false;
        }
    }

    private static void EnablePrivilege(string name)
    {
        IntPtr token = IntPtr.Zero;
        try
        {
            if (!OpenProcessToken(GetCurrentProcess(), TOKEN_ADJUST_PRIVILEGES | TOKEN_QUERY, out token))
                return;
            if (!LookupPrivilegeValue(null, name, out var luid))
                return;
            var tp = new TOKEN_PRIVILEGES
            {
                PrivilegeCount = 1,
                Luid = luid,
                Attributes = SE_PRIVILEGE_ENABLED
            };
            AdjustTokenPrivileges(token, false, ref tp, 0, IntPtr.Zero, IntPtr.Zero);
        }
        catch { }
        finally
        {
            if (token != IntPtr.Zero) CloseHandle(token);
        }
    }

    public static MemoryCleanReport ExecuteDeepClean(bool skipFullscreen, int minUsagePercent)
    {
        if (skipFullscreen && FullscreenDetector.IsAnotherAppFullscreen())
        {
            return new MemoryCleanReport
            {
                Timestamp = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
                Skipped = true,
                Reason = "fullscreen"
            };
        }

        var before = GetMemorySnapshot();
        if (minUsagePercent > 0 && before.UsagePercent < minUsagePercent)
        {
            return new MemoryCleanReport
            {
                Timestamp = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
                Skipped = true,
                Reason = "below_threshold",
                BeforePercent = before.UsagePercent,
                AfterPercent = before.UsagePercent
            };
        }

        // Enable privileges needed for system-wide Working Set trim & Standby List purge
        EnablePrivilege("SeProfileSingleProcessPrivilege");
        EnablePrivilege("SeIncreaseQuotaPrivilege");
        EnablePrivilege("SeDebugPrivilege");

        uint fgPid = 0;
        try
        {
            var fgHwnd = GetForegroundWindow();
            if (fgHwnd != IntPtr.Zero) GetWindowThreadProcessId(fgHwnd, out fgPid);
        }
        catch { }

        int selfPid = Environment.ProcessId;
        foreach (var proc in Process.GetProcesses())
        {
            using (proc)
            {
                int pid = proc.Id;
                if (pid <= 4 || pid == selfPid || (fgPid != 0 && pid == (int)fgPid)) continue;
                IntPtr hProc = IntPtr.Zero;
                try
                {
                    hProc = OpenProcess(PROCESS_SET_QUOTA | PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
                    if (hProc != IntPtr.Zero) EmptyWorkingSet(hProc);
                }
                catch { }
                finally
                {
                    if (hProc != IntPtr.Zero) CloseHandle(hProc);
                }
            }
        }

        bool purgedStandby = false;
        try
        {
            int cmdEmptyWs = MemoryEmptyWorkingSets;
            NtSetSystemInformation(SystemMemoryListInformation, ref cmdEmptyWs, sizeof(int));

            int cmdFlushMod = MemoryFlushModifiedList;
            NtSetSystemInformation(SystemMemoryListInformation, ref cmdFlushMod, sizeof(int));

            int cmdPurgeStandby = MemoryPurgeStandbyList;
            int st = NtSetSystemInformation(SystemMemoryListInformation, ref cmdPurgeStandby, sizeof(int));
            purgedStandby = (st == 0);
        }
        catch { }

        try { EmptyWorkingSet(GetCurrentProcess()); } catch { }
        Thread.Sleep(120);

        var after = GetMemorySnapshot();
        var report = new MemoryCleanReport
        {
            Timestamp = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
            Skipped = false,
            FreedMb = Math.Max(0, after.AvailableMb - before.AvailableMb),
            BeforePercent = before.UsagePercent,
            AfterPercent = after.UsagePercent,
            PurgedStandby = purgedStandby
        };
        SaveLastReport(report);
        return report;
    }

    public static MemoryCleanReport? LoadLastReport()
    {
        try
        {
            var path = ReportPath;
            if (!File.Exists(path)) return null;
            return JsonSerializer.Deserialize<MemoryCleanReport>(File.ReadAllText(path), JsonOpts);
        }
        catch
        {
            return null;
        }
    }

    private static void SaveLastReport(MemoryCleanReport report)
    {
        try
        {
            var dir = Path.GetDirectoryName(ReportPath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            File.WriteAllText(ReportPath, JsonSerializer.Serialize(report, JsonOpts));
        }
        catch { }
    }

    public static bool IsScheduledTaskInstalled()
    {
        try
        {
            var t = Type.GetTypeFromProgID("Schedule.Service");
            if (t != null)
            {
                dynamic svc = Activator.CreateInstance(t)!;
                svc.Connect();
                dynamic root = svc.GetFolder("\\");
                _ = root.GetTask(TaskName);
                return true;
            }
        }
        catch { }

        try
        {
            var psi = new ProcessStartInfo("schtasks.exe", $"/Query /TN \"{TaskName}\"")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            using var p = Process.Start(psi);
            if (p == null) return false;
            p.WaitForExit(3000);
            return p.ExitCode == 0;
        }
        catch
        {
            return false;
        }
    }

    private static string BuildTaskXml(int intervalMinutes)
    {
        intervalMinutes = Math.Clamp(intervalMinutes, 5, 240);
        string exePath = Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "MyDesktopWife.exe");
        string workDir = AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar);
        string userId = WindowsIdentity.GetCurrent().Name;
        string startBoundary = DateTime.Now.AddMinutes(1).ToString("yyyy-MM-dd'T'HH:mm:ss");

        return $@"<?xml version=""1.0"" encoding=""UTF-16""?>
<Task version=""1.2"" xmlns=""http://schemas.microsoft.com/windows/2004/02/mit/task"">
  <RegistrationInfo>
    <Description>MyDesktopWife Auto Deep RAM Cleaner</Description>
  </RegistrationInfo>
  <Triggers>
    <LogonTrigger>
      <Repetition>
        <Interval>PT{intervalMinutes}M</Interval>
        <StopAtDurationEnd>false</StopAtDurationEnd>
      </Repetition>
      <Enabled>true</Enabled>
    </LogonTrigger>
    <TimeTrigger>
      <Repetition>
        <Interval>PT{intervalMinutes}M</Interval>
        <StopAtDurationEnd>false</StopAtDurationEnd>
      </Repetition>
      <StartBoundary>{SecurityElement.Escape(startBoundary)}</StartBoundary>
      <Enabled>true</Enabled>
    </TimeTrigger>
  </Triggers>
  <Principals>
    <Principal id=""Author"">
      <UserId>{SecurityElement.Escape(userId)}</UserId>
      <LogonType>InteractiveToken</LogonType>
      <RunLevel>HighestAvailable</RunLevel>
    </Principal>
  </Principals>
  <Settings>
    <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
    <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
    <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
    <AllowHardTerminate>true</AllowHardTerminate>
    <StartWhenAvailable>true</StartWhenAvailable>
    <RunOnlyIfNetworkAvailable>false</RunOnlyIfNetworkAvailable>
    <AllowStartOnDemand>true</AllowStartOnDemand>
    <Enabled>true</Enabled>
    <Hidden>true</Hidden>
    <ExecutionTimeLimit>PT1M</ExecutionTimeLimit>
  </Settings>
  <Actions Context=""Author"">
    <Exec>
      <Command>{SecurityElement.Escape(exePath)}</Command>
      <Arguments>--clean-ram</Arguments>
      <WorkingDirectory>{SecurityElement.Escape(workDir)}</WorkingDirectory>
    </Exec>
  </Actions>
</Task>";
    }

    public static bool InstallOrUpdateScheduledTaskElevatedCore(int intervalMinutes)
    {
        try
        {
            var xml = BuildTaskXml(intervalMinutes);
            var t = Type.GetTypeFromProgID("Schedule.Service");
            if (t == null) return false;
            dynamic svc = Activator.CreateInstance(t)!;
            svc.Connect();
            dynamic root = svc.GetFolder("\\");
            root.RegisterTask(TaskName, xml, TASK_CREATE_OR_UPDATE, null, null, TASK_LOGON_INTERACTIVE_TOKEN, TaskSddl);
            return true;
        }
        catch
        {
            return false;
        }
    }

    public static bool RemoveScheduledTaskElevatedCore()
    {
        try
        {
            var t = Type.GetTypeFromProgID("Schedule.Service");
            if (t == null) return false;
            dynamic svc = Activator.CreateInstance(t)!;
            svc.Connect();
            dynamic root = svc.GetFolder("\\");
            root.DeleteTask(TaskName, 0);
            return true;
        }
        catch
        {
            return false;
        }
    }

    public static bool InstallOrUpdateScheduledTask(int intervalMinutes)
    {
        intervalMinutes = Math.Clamp(intervalMinutes, 5, 240);
        if (IsProcessElevated())
            return InstallOrUpdateScheduledTaskElevatedCore(intervalMinutes);

        try
        {
            string exePath = Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "MyDesktopWife.exe");
            var psi = new ProcessStartInfo(exePath, $"--install-ram-task {intervalMinutes}")
            {
                UseShellExecute = true,
                Verb = "runas",
                WorkingDirectory = AppContext.BaseDirectory,
                WindowStyle = ProcessWindowStyle.Hidden
            };
            using var p = Process.Start(psi);
            if (p == null) return false;
            p.WaitForExit(15000);
            return p.ExitCode == 0;
        }
        catch (Win32Exception)
        {
            return false; // User cancelled UAC
        }
        catch
        {
            return false;
        }
    }

    public static bool RemoveScheduledTask()
    {
        if (IsProcessElevated())
            return RemoveScheduledTaskElevatedCore();

        try
        {
            string exePath = Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "MyDesktopWife.exe");
            var psi = new ProcessStartInfo(exePath, "--remove-ram-task")
            {
                UseShellExecute = true,
                Verb = "runas",
                WorkingDirectory = AppContext.BaseDirectory,
                WindowStyle = ProcessWindowStyle.Hidden
            };
            using var p = Process.Start(psi);
            if (p == null) return false;
            p.WaitForExit(15000);
            return p.ExitCode == 0;
        }
        catch (Win32Exception)
        {
            return false;
        }
        catch
        {
            return false;
        }
    }

    private static bool TryTriggerScheduledTaskNoUac()
    {
        try
        {
            var t = Type.GetTypeFromProgID("Schedule.Service");
            if (t != null)
            {
                dynamic svc = Activator.CreateInstance(t)!;
                svc.Connect();
                dynamic root = svc.GetFolder("\\");
                dynamic task = root.GetTask(TaskName);
                task.Run(null);
                return true;
            }
        }
        catch { }

        try
        {
            var psi = new ProcessStartInfo("schtasks.exe", $"/Run /TN \"{TaskName}\"")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            using var p = Process.Start(psi);
            if (p != null)
            {
                p.WaitForExit(4000);
                return p.ExitCode == 0;
            }
        }
        catch { }

        return false;
    }

    private static async Task<MemoryCleanReport?> PollNewReportAsync(string? prevTs, int maxMs = 3500)
    {
        int waited = 0;
        while (waited < maxMs)
        {
            await Task.Delay(180);
            waited += 180;
            var r = LoadLastReport();
            if (r != null && !string.Equals(r.Timestamp, prevTs, StringComparison.Ordinal))
                return r;
        }
        return null;
    }

    public static async Task<MemoryCleanReport> RunCleanNowAsync(int fallbackIntervalMinutes = 20)
    {
        if (IsProcessElevated())
        {
            return await Task.Run(() => ExecuteDeepClean(skipFullscreen: false, minUsagePercent: 0));
        }

        string? prevTs = LoadLastReport()?.Timestamp;
        WriteForceFlag();

        // 1. Trigger already-installed SDDL task (Admin Standby purge, ZERO UAC popup!)
        if (await Task.Run(IsScheduledTaskInstalled) && await Task.Run(TryTriggerScheduledTaskNoUac))
        {
            var rep = await PollNewReportAsync(prevTs, 3500);
            if (rep != null) return rep;
        }

        // 2. Task not installed yet -> ask UAC ONCE to register the zero-UAC SDDL task, then run it
        bool installed = await Task.Run(() => InstallOrUpdateScheduledTask(fallbackIntervalMinutes));
        if (installed && await Task.Run(TryTriggerScheduledTaskNoUac))
        {
            var rep = await PollNewReportAsync(prevTs, 3500);
            if (rep != null) return rep;
        }

        // 3. Fallback only if user declined UAC: clean Working Set safely without Admin
        ClearForceFlag();
        return await Task.Run(() => ExecuteDeepClean(skipFullscreen: false, minUsagePercent: 0));
    }
}
