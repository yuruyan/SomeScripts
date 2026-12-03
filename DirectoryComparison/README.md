# 目录结构比对

保存目录结构快照为 JSON，并比较两份快照，列出新增、删除的目录与文件，以及修改过的文件。

## 使用

命令不区分大小写，参数格式为 `Name=Value`。

### 保存目录结构

```powershell
DirectoryComparison.exe SaveStructure Directory='D:/temp' SavePath='E:/struct.json'
```

| 参数 | 说明 |
| --- | --- |
| `Directory` | 要扫描的目录，绝对路径、相对路径均可，也可以是盘符根（`G:\`）或 UNC 共享根 |
| `SavePath` | 结构文件的保存路径 |

### 比较目录结构

```powershell
DirectoryComparison.exe CompareDirectories StructFile1='E:/temp/struct1.json' StructFile2='E:/struct2.json'
```

| 参数 | 说明 |
| --- | --- |
| `StructFile1` | 基准（旧）结构文件 |
| `StructFile2` | 对比（新）结构文件 |

输出分五组，每组一行一个路径：

```
Deleted Files:          # StructFile1 有、StructFile2 没有
Deleted Directories:
New Files:              # StructFile2 有、StructFile1 没有
New Directories:
Modified Files:         # 两侧都有、最后写入时间不同
```

删除项按 `StructFile1` 的根路径拼接输出，新增/修改项按 `StructFile2` 的根路径拼接输出。

## 比对规则

- 文件名、目录名按大小写不敏感匹配（`OrdinalIgnoreCase`，Windows 语义）。
- 两次快照的根路径**不需要相同**，可以直接比较备份目录和原目录；根路径本身不参与差异输出。
- “修改”只比较文件最后写入时间，不比较大小或内容。
- 新增/删除的目录只输出目录本身，不展开其内部条目。
- 结构文件中的时间带时区偏移，跨时区生成的快照仍按绝对时间比较。

## 保存时的行为

- 符号链接、junction 等重解析点只记录目录条目，不递归，避免目录环导致无限递归。
- 无权限访问的目录或文件：记录警告并跳过，其余结构仍会写入，快照不会因此整体失败；这类目录在比对时可能显示差异。

## 结构文件格式

单行 JSON，使用 source generation 序列化，兼容 AOT：

```json
{
  "Files": [{ "ModifyTime": "2026-12-03T21:53:03.511815+08:00", "Name": "a.txt" }],
  "Directories": [{ "Files": [], "Directories": [], "Name": "sub" }],
  "Name": "D:\\temp"
}
```

根节点的 `Name` 保存生成快照时的目录路径，仅用于拼接输出路径。

## 构建

```powershell
dotnet build -c Release
dotnet publish -r win-x64 -c Release
```

项目启用了 `PublishAot`，发布产物为原生可执行文件。