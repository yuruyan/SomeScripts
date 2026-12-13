using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;
using DaemonProcess;

const string LockFilePath = "LockFile.lock";
const string ConfigFilePath = "ServerConfig.json";

// 只有加锁失败才是"已在运行",其他异常(如配置问题)不能误报后退出
FileStream lockFile;
try {
    lockFile = File.Open(LockFilePath, FileMode.Create, FileAccess.Write, FileShare.None);
} catch (IOException) {
    Console.Error.WriteLine("Process is already running.");
    Environment.Exit(1);
    return;
}
using (lockFile) {
    Console.WriteLine("Process started.");
    Start();
}

static ServerConfig GetServerConfig() {
    return JsonSerializer.Deserialize(
        File.ReadAllText(ConfigFilePath),
        MyGenerationContext.Default.ServerConfig
    )!;
}

static void Start() {
    var configLock = new object();
    var InfoList = new List<ServerInfo>();
    var CheckInterval = TimeSpan.FromMilliseconds(Tools.DefaultCheckingInterval);
    var CheckConfigInterval = TimeSpan.FromMilliseconds(10000);
    var AppStartTimeDict = new ConcurrentDictionary<int, DateTime>();

    // 先补齐启动时间字典，再原子换入新列表，主循环不会读到缺 key 的状态
    void ReloadConfig() {
        var config = GetServerConfig();
        foreach (var info in config.Apps) {
            AppStartTimeDict.TryAdd(info.GetCode(), DateTime.MinValue);
        }
        lock (configLock) {
            InfoList = config.Apps;
            CheckInterval = TimeSpan.FromMilliseconds(config.CheckingInterval);
        }
    }

    // 定时检查配置文件，如果有更新则重新读取；失败不影响主循环，下个周期重试
    Task.Run(() => {
        while (true) {
            Thread.Sleep(CheckConfigInterval);
            try {
                ReloadConfig();
            } catch (Exception e) {
                Console.Error.WriteLine($"{DateTime.Now} Reload config failed: {e.Message}");
            }
        }
    });

    try {
        ReloadConfig();
    } catch (Exception e) {
        // 启动时配置缺失/非法不退出，等待 watcher 重试
        Console.Error.WriteLine($"{DateTime.Now} Failed to load config, will retry: {e.Message}");
    }

    // 主循环：任何异常只终止本轮检查，不能退出循环杀死守护
    while (true) {
        var sleepFor = CheckInterval;
        try {
            List<ServerInfo> snapshot;
            lock (configLock) {
                snapshot = InfoList;
                sleepFor = CheckInterval;
            }
            var running = Tools.GetRunningProcesses();
            foreach (var info in snapshot) {
                // 检查上次启动时间
                var lastStart = AppStartTimeDict.GetOrAdd(info.GetCode(), DateTime.MinValue);
                if ((DateTime.Now - lastStart).TotalMilliseconds < info.CheckingInterval) {
                    continue;
                }
                // 如果设置了端口
                if (info.Port > 0) {
                    if (Tools.IsPortInUse(info.Port)) {
                        continue;
                    }
                } else {
                    // Path 含目录时按可执行文件完整路径匹配，纯 exe 名时按进程名匹配
                    var rooted = Path.IsPathRooted(info.Path);
                    var target = rooted ? Path.GetFullPath(info.Path) : Path.GetFileNameWithoutExtension(info.Path);
                    if (rooted ? running.Paths.Contains(target) : running.Names.Contains(target)) {
                        continue;
                    }
                }
                _ = StartAppAsync(info, AppStartTimeDict);
            }
        } catch (Exception e) {
            Console.Error.WriteLine(e);
        }
        Thread.Sleep(sleepFor);
    }
}

static Task StartAppAsync(ServerInfo serverInfo, ConcurrentDictionary<int, DateTime> AppStartTimeDict) {
    return Task.Factory.StartNew(state => {
        var info = (ServerInfo)state!;
        try {
            var workingDirectory = string.IsNullOrEmpty(info.WorkingDirectory) ? Path.GetDirectoryName(info.Path) : info.WorkingDirectory;
            if (!string.IsNullOrEmpty(info.UserName)) {
                Tools.StartProcessAsUser(
                    info.UserName,
                    info.Password,
                    info.Path,
                    workingDirectory!,
                    info.Args,
                    info.ShowWindow,
                    info.EnvironmentVariables ?? []
                );
            } else {
                var startInfo = new ProcessStartInfo {
                    FileName = info.Path,
                    WorkingDirectory = workingDirectory,
                    Arguments = info.Args,
                    CreateNoWindow = !info.ShowWindow,
                    UseShellExecute = info.ShowWindow,
                };
                // UseShellExecute = true 时无法传环境变量，改走 CreateProcess 直传，
                // 避免生成临时 bat 带来的 GBK 乱码、cmd 转义与行尾问题
                if (info.EnvironmentVariables != null && info.EnvironmentVariables.Count > 0) {
                    startInfo.UseShellExecute = false;
                    foreach (var env in info.EnvironmentVariables) {
                        startInfo.Environment[env.Key] = env.Value;
                    }
                }
                Process.Start(startInfo);
            }
            AppStartTimeDict[info.GetCode()] = DateTime.Now;
            Console.WriteLine($"{DateTime.Now} Started {info.Path} with args {info.Args}");
        } catch (Exception e) {
            Console.Error.WriteLine($"{DateTime.Now} Failed to start {info.Path} with args {info.Args}: {e.Message}");
        }
    }, serverInfo);
}