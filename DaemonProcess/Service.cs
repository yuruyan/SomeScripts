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

    // CreateProcessWithLogonW 自 XP 之后不会自动给目标账户授予窗口站/桌面权限，
    // 缺少 ACE 时子进程(及其 conhost/user32)初始化失败，弹出 0xc0000142
    private const int LOGON32_LOGON_INTERACTIVE = 2;
    private const int LOGON32_PROVIDER_DEFAULT = 0;
    private const int TOKEN_USER = 1;
    private const int SE_WINDOW_OBJECT = 7;
    private const int DACL_SECURITY_INFORMATION = 0x00000004;
    private const int GRANT_ACCESS = 1;
    private const int NO_INHERITANCE = 0;
    private const int TRUSTEE_IS_SID = 0;
    private const int TRUSTEE_IS_USER = 1;
    // 与 Microsoft "Starting an Interactive Client Process" 示例一致的客户端权限
    private const int WINSTA_CLIENT_ACCESS = 0x0000037F;
    private const int DESKTOP_CLIENT_ACCESS = 0x000001FF;

    [StructLayout(LayoutKind.Sequential)]
    private struct TRUSTEE_W {
        public IntPtr pMultipleTrustee;
        public int MultipleTrusteeOperation;
        public int TrusteeForm;
        public int TrusteeType;
        public IntPtr ptstrName;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct EXPLICIT_ACCESS_W {
        public int grfAccessPermissions;
        public int grfAccessMode;
        public int grfInheritance;
        public TRUSTEE_W Trustee;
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

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool LogonUserW(
        string userName,
        string? domain,
        string password,
        int logonType,
        int logonProvider,
        out IntPtr token
    );

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool GetTokenInformation(
        IntPtr token,
        int informationClass,
        IntPtr information,
        int informationLength,
        out int returnLength
    );

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern uint GetSecurityInfo(
        IntPtr handle,
        int objectType,
        int securityInfo,
        out IntPtr owner,
        out IntPtr group,
        out IntPtr dacl,
        out IntPtr sacl,
        out IntPtr securityDescriptor
    );

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern uint SetSecurityInfo(
        IntPtr handle,
        int objectType,
        int securityInfo,
        IntPtr owner,
        IntPtr group,
        IntPtr dacl,
        IntPtr sacl
    );

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern uint SetEntriesInAclW(
        int explicitEntryCount,
        ref EXPLICIT_ACCESS_W explicitEntries,
        IntPtr oldAcl,
        out IntPtr newAcl
    );

    [DllImport("user32.dll")]
    private static extern IntPtr GetProcessWindowStation();

    [DllImport("user32.dll")]
    private static extern IntPtr GetThreadDesktop(int threadId);

    [DllImport("kernel32.dll")]
    private static extern int GetCurrentThreadId();

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr handle);

    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr memory);

    // 同名账户只授权一次，进程反复重启不会不断追加 ACE
    private static readonly object DesktopSecurityLock = new();
    private static readonly HashSet<string> DesktopSecurityGranted = new(StringComparer.OrdinalIgnoreCase);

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
        // 支持 DOMAIN\user、.\user、user@domain；未指定域时按本机账户处理
        var (domain, account) = NormalizeAccount(userName);
        GrantWindowStationAndDesktopAccess(account, domain, password);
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
                account,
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

    private static (string? Domain, string User) NormalizeAccount(string userName) {
        var separator = userName.IndexOf('\\');
        if (separator > 0) {
            var domain = userName[..separator];
            return (domain == "." ? Environment.MachineName : domain, userName[(separator + 1)..]);
        }
        // UPN 必须把 domain 传 null；其余裸用户名默认按本地账户解析
        return userName.Contains('@') ? (null, userName) : (Environment.MachineName, userName);
    }

    private static void GrantWindowStationAndDesktopAccess(string userName, string? domain, string password) {
        var accountKey = domain == null ? userName : $"{domain}\\{userName}";
        lock (DesktopSecurityLock) {
            if (!DesktopSecurityGranted.Add(accountKey)) {
                return;
            }
            IntPtr token;
            try {
                if (!LogonUserW(userName, domain, password, LOGON32_LOGON_INTERACTIVE, LOGON32_PROVIDER_DEFAULT, out token)) {
                    throw new Win32Exception(Marshal.GetLastWin32Error(), $"Logon failed for {accountKey}.");
                }
            } catch {
                DesktopSecurityGranted.Remove(accountKey);
                throw;
            }
            try {
                GetTokenInformation(token, TOKEN_USER, IntPtr.Zero, 0, out var size);
                if (size <= 0) {
                    throw new Win32Exception(Marshal.GetLastWin32Error(), "GetTokenInformation failed.");
                }
                var buffer = Marshal.AllocHGlobal(size);
                try {
                    if (!GetTokenInformation(token, TOKEN_USER, buffer, size, out _)) {
                        throw new Win32Exception(Marshal.GetLastWin32Error(), "GetTokenInformation failed.");
                    }
                    var sid = Marshal.ReadIntPtr(buffer);
                    try {
                        AddAce(GetProcessWindowStation(), sid, WINSTA_CLIENT_ACCESS);
                        AddAce(GetThreadDesktop(GetCurrentThreadId()), sid, DESKTOP_CLIENT_ACCESS);
                    } catch (Exception e) {
                        throw new Win32Exception(
                            e is Win32Exception win32 ? win32.NativeErrorCode : Marshal.GetLastWin32Error(),
                            $"Granting window station/desktop access to {accountKey} failed, run the daemon as the logged-on interactive user. {e.Message}"
                        );
                    }
                } finally {
                    Marshal.FreeHGlobal(buffer);
                }
            } catch {
                // 失败时清掉缓存，下个检查周期可以重试
                DesktopSecurityGranted.Remove(accountKey);
                throw;
            } finally {
                CloseHandle(token);
            }
        }
    }

    private static void AddAce(IntPtr handle, IntPtr sid, int accessMask) {
        if (handle == IntPtr.Zero) {
            throw new Win32Exception(Marshal.GetLastWin32Error(), "GetProcessWindowStation/GetThreadDesktop failed.");
        }
        var error = GetSecurityInfo(handle, SE_WINDOW_OBJECT, DACL_SECURITY_INFORMATION,
            out _, out _, out var dacl, out _, out var securityDescriptor);
        if (error != 0) {
            throw new Win32Exception((int)error, "GetSecurityInfo failed.");
        }
        try {
            var entry = new EXPLICIT_ACCESS_W {
                grfAccessPermissions = accessMask,
                grfAccessMode = GRANT_ACCESS,
                grfInheritance = NO_INHERITANCE,
                Trustee = new TRUSTEE_W {
                    TrusteeForm = TRUSTEE_IS_SID,
                    TrusteeType = TRUSTEE_IS_USER,
                    ptstrName = sid,
                },
            };
            error = SetEntriesInAclW(1, ref entry, dacl, out var newDacl);
            if (error != 0) {
                throw new Win32Exception((int)error, "SetEntriesInAcl failed.");
            }
            try {
                error = SetSecurityInfo(handle, SE_WINDOW_OBJECT, DACL_SECURITY_INFORMATION,
                    IntPtr.Zero, IntPtr.Zero, newDacl, IntPtr.Zero);
                if (error != 0) {
                    throw new Win32Exception((int)error, "SetSecurityInfo failed.");
                }
            } finally {
                LocalFree(newDacl);
            }
        } finally {
            LocalFree(securityDescriptor);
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
