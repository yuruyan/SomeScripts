using System.Collections;
using System.ComponentModel;
using System.Diagnostics;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Serialization;

namespace DaemonProcess;

public static class Tools {
    public const int DefaultCheckingInterval = 3000;

    public static bool IsPortInUse(int port) {
        var ipGlobalProperties = IPGlobalProperties.GetIPGlobalProperties();
        var tcpConnections = ipGlobalProperties.GetActiveTcpListeners();
        return tcpConnections.Any(t => t.Port == port);
    }

    public static (HashSet<string> Paths, HashSet<string> Names) GetRunningProcesses() {
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var process in Process.GetProcesses()) {
            using (process) {
                if (!string.IsNullOrEmpty(process.ProcessName)) {
                    names.Add(process.ProcessName);
                }
                try {
                    var filename = process.MainModule?.FileName;
                    if (!string.IsNullOrEmpty(filename)) {
                        paths.Add(filename);
                    }
                } catch { }
            }
        }
        return (paths, names);
    }

    // CreateProcessWithLogonW: 以指定账户启动进程，调用方不需要 SeAssignPrimaryTokenPrivilege
    private const int LOGON_WITH_PROFILE = 0x00000001;
    private const int CREATE_UNICODE_ENVIRONMENT = 0x00000400;
    private const int CREATE_NO_WINDOW = 0x08000000;
    private const int STARTF_USESHOWWINDOW = 0x00000001;
    private const short SW_HIDE = 0;
    private const short SW_SHOWNORMAL = 1;

    [StructLayout(LayoutKind.Sequential)]
    private struct STARTUPINFO {
        public int cb;
        public IntPtr lpReserved;
        public IntPtr lpDesktop;
        public IntPtr lpTitle;
        public int dwX;
        public int dwY;
        public int dwXSize;
        public int dwYSize;
        public int dwXCountChars;
        public int dwYCountChars;
        public int dwFillAttribute;
        public int dwFlags;
        public short wShowWindow;
        public short cbReserved2;
        public IntPtr lpReserved2;
        public IntPtr hStdInput;
        public IntPtr hStdOutput;
        public IntPtr hStdError;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PROCESS_INFORMATION {
        public IntPtr hProcess;
        public IntPtr hThread;
        public int dwProcessId;
        public int dwThreadId;
    }

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CreateProcessWithLogonW(
        string userName,
        string? domain,
        string password,
        int logonFlags,
        string? applicationName,
        string? commandLine,
        int creationFlags,
        IntPtr environment,
        string? currentDirectory,
        ref STARTUPINFO startupInfo,
        out PROCESS_INFORMATION processInformation
    );

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr handle);

    public static void StartProcessAsUser(
        string userName,
        string password,
        string path,
        string workingDirectory,
        string arguments,
        bool showWindow,
        Dictionary<string, string> environmentVariables
    ) {
        if (string.IsNullOrEmpty(password)) {
            throw new InvalidOperationException("Password is required when UserName is set.");
        }
        // 支持 DOMAIN\user 与 UPN(user@domain)；UPN 时 domain 必须为 null
        string? domain = null;
        var separator = userName.IndexOf('\\');
        if (separator > 0) {
            domain = userName[..separator];
            userName = userName[(separator + 1)..];
        }
        // lpApplicationName 负责定位 exe，命令行首项按惯例仍是 exe 路径
        var commandLine = $"\"{path}\" {arguments}".TrimEnd();
        // 有自定义环境变量时才传环境块；否则由系统按目标用户配置文件生成
        var environment = environmentVariables.Count > 0 ? CreateEnvironmentBlock(environmentVariables) : IntPtr.Zero;
        // 新进程默认拿不到调用方的桌面，需要显式指定才能显示窗口
        var desktop = showWindow ? Marshal.StringToHGlobalUni("winsta0\\default") : IntPtr.Zero;
        var startupInfo = new STARTUPINFO {
            cb = Marshal.SizeOf<STARTUPINFO>(),
            lpDesktop = desktop,
            dwFlags = STARTF_USESHOWWINDOW,
            wShowWindow = showWindow ? SW_SHOWNORMAL : SW_HIDE,
        };
        try {
            var created = CreateProcessWithLogonW(
                userName,
                domain,
                password,
                LOGON_WITH_PROFILE,
                path,
                commandLine,
                CREATE_UNICODE_ENVIRONMENT | (showWindow ? 0 : CREATE_NO_WINDOW),
                environment,
                workingDirectory,
                ref startupInfo,
                out var processInformation
            );
            if (!created) {
                throw new Win32Exception(Marshal.GetLastWin32Error());
            }
            CloseHandle(processInformation.hProcess);
            CloseHandle(processInformation.hThread);
        } finally {
            if (environment != IntPtr.Zero) {
                Marshal.FreeHGlobal(environment);
            }
            if (desktop != IntPtr.Zero) {
                Marshal.FreeHGlobal(desktop);
            }
        }
    }

    // 环境块必须按名称排序、以 '\0' 分隔并以两个 '\0' 结尾，且为 Unicode
    private static IntPtr CreateEnvironmentBlock(Dictionary<string, string> overrides) {
        var variables = new SortedDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (DictionaryEntry entry in Environment.GetEnvironmentVariables()) {
            variables[(string)entry.Key] = (string?)entry.Value ?? string.Empty;
        }
        foreach (var pair in overrides) {
            variables[pair.Key] = pair.Value;
        }
        var builder = new StringBuilder();
        foreach (var pair in variables) {
            builder.Append(pair.Key).Append('=').Append(pair.Value).Append('\0');
        }
        builder.Append('\0');
        return Marshal.StringToHGlobalUni(builder.ToString());
    }
}

public record ServerInfo {
    public int Port { get; set; }
    public string Path { get; set; } = string.Empty;
    public string WorkingDirectory { get; set; } = string.Empty;
    public string Args { get; set; } = string.Empty;
    public bool ShowWindow { get; set; }
    public Dictionary<string, string> EnvironmentVariables { get; set; } = [];
    public int CheckingInterval { get; set; } = Tools.DefaultCheckingInterval;
    // 设置 UserName 后以该账户身份启动；支持 "DOMAIN\user" 与 "user@domain"
    public string UserName { get; set; } = string.Empty;
    public string Password { get; set; } = string.Empty;

    private int Code;
    public int GetCode() {
        if (Code != 0) {
            return Code;
        }
        var bytes = MD5.HashData(Encoding.UTF8.GetBytes(ToString()));
        Code = BitConverter.ToInt32(bytes, 0);
        return Code;
    }
}

public record ServerConfig {
    public int CheckingInterval { get; set; } = Tools.DefaultCheckingInterval;
    public List<ServerInfo> Apps { get; set; } = [];
}

[JsonSerializable(typeof(List<ServerInfo>))]
[JsonSerializable(typeof(ServerConfig))]
public partial class MyGenerationContext : JsonSerializerContext { }
