using CommonTools.Utils;
using Microsoft.Extensions.Logging;
using System.Text.Json;

namespace DirectoryComparison;

internal static class Service {
    private static readonly List<string> DeletedFiles = [];
    private static readonly List<string> DeletedDirectories = [];
    private static readonly List<string> NewFiles = [];
    private static readonly List<string> NewDirectories = [];
    private static readonly List<string> ModifiedFiles = [];

    /// <summary>
    /// 保存文件夹结构到文件
    /// </summary>
    /// <param name="directory"></param>
    /// <param name="savePath"></param>
    public static void SaveStructure(string directory, string savePath) {
        var dir = GetDirectoryStructure(directory);
        dir.Name = directory;
        var json = JsonSerializer.Serialize(dir, SourceGenerationContext.Default.DirectoryItem);
        File.WriteAllText(savePath, json);
    }

    /// <summary>
    /// 比对两个文件夹结构
    /// </summary>
    /// <param name="dir1DataPath"></param>
    /// <param name="dir2DataPath"></param>
    public static void CompareDirectories(string dir1DataPath, string dir2DataPath) {
        var dir1 = JsonSerializer.Deserialize(File.ReadAllText(dir1DataPath), SourceGenerationContext.Default.DirectoryItem)!;
        var dir2 = JsonSerializer.Deserialize(File.ReadAllText(dir2DataPath), SourceGenerationContext.Default.DirectoryItem)!;
        CompareDirectories(dir1, dir2, dir1.Name, dir2.Name);

        #region Print Result
        DeletedFiles.Sort();
        DeletedDirectories.Sort();
        NewFiles.Sort();
        NewDirectories.Sort();
        ModifiedFiles.Sort();

        Console.WriteLine("Deleted Files:");
        DeletedFiles.ForEach(item => Console.WriteLine("\t" + item));
        Console.WriteLine("Deleted Directories:");
        DeletedDirectories.ForEach(item => Console.WriteLine("\t" + item));
        Console.WriteLine("New Files:");
        NewFiles.ForEach(item => Console.WriteLine("\t" + item));
        Console.WriteLine("New Directories:");
        NewDirectories.ForEach(item => Console.WriteLine("\t" + item));
        Console.WriteLine("Modified Files:");
        ModifiedFiles.ForEach(item => Console.WriteLine("\t" + item));
        #endregion
    }

    /// <summary>
    /// 比较文件夹结构
    /// </summary>
    /// <param name="dir1"></param>
    /// <param name="dir2"></param>
    /// <param name="dir1Root">dir1 路径</param>
    /// <param name="dir2Root">dir2 路径</param>
    private static void CompareDirectories(DirectoryItem dir1, DirectoryItem dir2, string dir1Root, string dir2Root) {
        #region 比对文件
        var dir1Files = GetItemMap(dir1.Files);
        var dir2Files = GetItemMap(dir2.Files);
        foreach (var file in dir1.Files) {
            // 删除的文件
            if (!dir2Files.TryGetValue(file.Name, out var file2)) {
                DeletedFiles.Add(Path.Combine(dir1Root, file.Name));
            }
            // 修改的文件
            else if (file.ModifyTime != file2.ModifyTime) {
                ModifiedFiles.Add(Path.Combine(dir2Root, file2.Name));
            }
        }
        foreach (var file in dir2.Files) {
            // 新增的文件
            if (!dir1Files.ContainsKey(file.Name)) {
                NewFiles.Add(Path.Combine(dir2Root, file.Name));
            }
        }
        #endregion

        #region 比对文件夹
        var dir1Directories = GetItemMap(dir1.Directories);
        var dir2Directories = GetItemMap(dir2.Directories);
        // 删除的文件夹
        foreach (var directory in dir1.Directories) {
            if (!dir2Directories.ContainsKey(directory.Name)) {
                DeletedDirectories.Add(Path.Combine(dir1Root, directory.Name));
            }
        }
        // 新增的文件夹
        foreach (var directory in dir2.Directories) {
            if (!dir1Directories.ContainsKey(directory.Name)) {
                NewDirectories.Add(Path.Combine(dir2Root, directory.Name));
            }
        }
        // 递归比对相同文件夹
        foreach (var directory in dir2.Directories) {
            if (dir1Directories.TryGetValue(directory.Name, out var dir1Directory)) {
                CompareDirectories(
                    dir1Directory,
                    directory,
                    Path.Combine(dir1Root, dir1Directory.Name),
                    Path.Combine(dir2Root, directory.Name)
                );
            }
        }
        #endregion
    }

    /// <summary>
    /// 按名称（忽略大小写）建立索引
    /// </summary>
    /// <param name="items"></param>
    /// <returns></returns>
    private static Dictionary<string, T> GetItemMap<T>(IEnumerable<T> items) where T : CommonItem {
        var map = new Dictionary<string, T>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in items) {
            map[item.Name] = item;
        }
        return map;
    }

    /// <summary>
    /// 获取文件夹结构
    /// </summary>
    /// <param name="directory"></param>
    /// <returns></returns>
    /// <remarks>重解析点（符号链接、junction）只记录目录本身，不递归，避免目录环导致无限递归</remarks>
    private static DirectoryItem GetDirectoryStructure(string directory) {
        var item = new DirectoryItem(Path.GetFileName(directory));
        var directoryInfo = new DirectoryInfo(directory);

        try {
            item.Files = directoryInfo.EnumerateFiles()
                .Select(file => new FileItem(file.Name, file.LastWriteTime))
                .ToList();
        } catch (Exception error) when (error is UnauthorizedAccessException or IOException) {
            // 无权限访问时保留目录条目，记录警告后继续
            SharedLogging.Logger.LogWarning(error, "Failed to read files in directory '{Directory}'", directory);
        }

        try {
            foreach (var subDirectory in directoryInfo.EnumerateDirectories()) {
                item.Directories.Add(
                    (subDirectory.Attributes & FileAttributes.ReparsePoint) != 0
                        ? new DirectoryItem(subDirectory.Name)
                        : GetDirectoryStructure(subDirectory.FullName)
                );
            }
        } catch (Exception error) when (error is UnauthorizedAccessException or IOException) {
            SharedLogging.Logger.LogWarning(error, "Failed to read subdirectories in directory '{Directory}'", directory);
        }

        return item;
    }
}