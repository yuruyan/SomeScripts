# NTFSAuthCheckService

把「某个账号对某个文件/目录是否有 NTFS 读取权限」包装成 HTTP 接口。请求给出**绝对路径**和**用户名**，返回静态判权结果。

- 不需要目标账号的密码，不需要调用方提权：用 `AuthzInitializeContextFromSid(SID)` 让 LSA 为该账号做一次网络登录拿到完整组集合，再用 `AuthzAccessCheck` 对目标对象的 DACL 做与内核同源的访问检查。
- 判定对象：文件 = `FILE_READ_DATA`（读内容），目录 = `FILE_LIST_DIRECTORY`（列目录），两者都是访问位 `0x1`。
- 只评估 **NTFS DACL**。共享权限、AppLocker/WDAC、完整性级别、EDR、文件锁一律不评估（UNC 路径会在响应里给出 `warning`）。

底层判权代码与 `E:\vscode\tmp\FileAccessCheck` demo 同源（该 demo 已用「以目标用户身份真实打开文件」做过交叉验证）；本服务额外提供用户上下文缓存、HTTP 契约与错误映射。

## 1. 环境要求

| 项   | 要求                                                                                                                                        |
| ---- | ------------------------------------------------------------------------------------------------------------------------------------------- |
| OS   | Windows（`net10.0-windows`，依赖 `authz.dll`）                                                                                              |
| SDK  | .NET 10                                                                                                                                     |
| 账号 | 服务进程运行在**域账号**下时才能判域账号；非域成员机器只能用本地账号或 SID                                                                  |
| 权限 | 服务进程对目标对象需要 `READ_CONTROL`（是 owner 亦可）。判权本身不要求服务进程对目标有读内容的权限，但读不到安全描述符就无从判定 → 返回 403 |

## 2. 启动

```powershell
# 开发：使用 Properties\launchSettings.json（Development，http://localhost:5176）
dotnet run

# 运行已构建产物
dotnet build .\NTFSAuthCheckService.csproj
.\bin\Debug\net10.0-windows\NTFSAuthCheckService.exe --urls http://127.0.0.1:5176
```

启动时会**主动**初始化 `AuthzSession`（`AuthzInitializeResourceManager`）：配置或权限问题在启动阶段立刻抛错，而不是等第一个请求。

`AuthzInitializeResourceManager` 必须带 `AUTHZ_RM_FLAG_NO_AUDIT`；传 0 时普通进程会因缺少 `SeSecurityPrivilege` 失败（1314）。这一点已在代码里固化。

## 3. API

### `POST /api/access/check`

请求体：

```json
{ "path": "E:\\data\\report.xlsx", "user": "cst\\1094" }
```

| 字段   | 类型   | 说明                                                                               |
| ------ | ------ | ---------------------------------------------------------------------------------- |
| `path` | string | **绝对**路径：本地盘符（`C:\...`）或 UNC（`\\server\share\...`）。相对路径返回 400 |
| `user` | string | `域\账号`、`账号@域` 或 `S-1-5-…`；三种写法共享同一份缓存上下文                    |

响应（所有响应都是这个信封）：

```json
{
  "success": true,
  "code": 200,
  "data": {
    "path": "E:\\data\\report.xlsx",
    "user": "cst\\1094",
    "sid": "S-1-5-21-581565146-2611949248-986687369-1111",
    "isDirectory": false,
    "allowed": true,
    "grantedAccess": 1,
    "win32Error": 0,
    "warning": null
  }
}
```

| 信封字段  | 说明                                                                    |
| --------- | ----------------------------------------------------------------------- |
| `success` | 请求是否成功完成。**`allowed=false` 仍为 `true`**：判定完成、结论是拒绝 |
| `code`    | HTTP 状态码，与响应头一致                                               |
| `message` | 失败说明；成功时不出现                                                  |
| `data`    | 业务数据；失败时为 `null`                                               |
| `errors`  | 参数校验失败的字段错误 `{ "字段": ["说明"] }`；其他情况不出现           |

`data` 字段：

| 字段            | 类型    | 说明                                                                                                    |
| --------------- | ------- | ------------------------------------------------------------------------------------------------------- |
| `path`          | string  | 去空白后的路径                                                                                          |
| `user`          | string  | 请求中的用户名原文                                                                                      |
| `sid`           | string  | 解析出的 SID                                                                                            |
| `isDirectory`   | bool    | 目录（列目录判定）还是文件（读内容判定）                                                                |
| `allowed`       | bool    | 请求的访问位是否全部被授予                                                                              |
| `grantedAccess` | uint    | 实际授予的访问位；拒绝时为 0                                                                            |
| `win32Error`    | int     | 本次检查错误码：`0` 无错误，`5` = ERROR_ACCESS_DENIED                                                   |
| `warning`       | string? | 结论局限。UNC 路径固定为「仅评估 NTFS DACL；UNC 共享权限（share ACL）未检查，结果不代表最终可访问性。」 |

### 状态码

| 状态码 | `message` 示例                                             | 含义                                                                                              |
| ------ | ---------------------------------------------------------- | ------------------------------------------------------------------------------------------------- |
| 200    | —                                                          | 判定完成，看 `data.allowed`                                                                       |
| 400    | `path 必须是绝对路径（本地盘符或 UNC） (Parameter 'path')` | 相对路径、非法路径字符、非法 SID                                                                  |
| 400    | `Some or all identity references could not be translated.` | 账号无法解析成 SID                                                                                |
| 400    | `请求参数校验失败` + `errors`                              | 字段缺失/为空、JSON 语法错误、请求体无法解析                                                      |
| 400    | `请求体不能为空`                                           | 空 body 或 `null`                                                                                 |
| 403    | `Access to the path '...' is denied.`                      | 服务账户读不到安全描述符（缺 `READ_CONTROL`、非 owner）                                           |
| 404    | `Could not find file '...'.`                               | 路径不存在                                                                                        |
| 500    | `AuthzAccessCheck 失败` 等异常消息                         | `AuthzAccessCheck` 内部失败（异常消息随响应返回）；未处理异常统一为「服务内部错误」，细节只进日志 |
| 503    | `无法为 <user> 建立访问检查上下文：...`                    | 域不可达 / LSA 无法为该 SID 登录。**刻意不降级为 `allowed=false`**：结论是「未知」                |

### 调用示例

```powershell
$body = @{ path = 'E:\SomeScripts\NTFSAuthCheckService\NTFSAuthCheckService.csproj'; user = 'cst\1094' } |
    ConvertTo-Json -Compress
Invoke-RestMethod -Uri 'http://127.0.0.1:5176/api/access/check' -Method Post `
    -ContentType 'application/json; charset=utf-8' -Body $body | ConvertTo-Json -Depth 5
```

```bash
curl -s -X POST http://127.0.0.1:5176/api/access/check \
  -H 'Content-Type: application/json' \
  -d '{"path":"C:\\Windows\\win.ini","user":"cst\\1094"}'
```

仓库根的 `NTFSAuthCheckService.http` 是等价的 VS Code REST Client 片段。

## 4. 请求生命周期

```mermaid
flowchart TD
    A["POST /api/access/check"] --> B{"字段非空 / JSON 可解析"}
    B -->|否| B1["400 信封 + errors"]
    B -->|是| C["Path.IsPathFullyQualified"]
    C -->|否| C1["400"]
    C -->|是| D["File.GetAttributes<br/>存在性 + 类型 + 可访问性"]
    D -->|不存在| D1["404"]
    D -->|拒绝| D2["403"]
    D --> E["ClientContextCache.Acquire(user)<br/>SID → 上下文租约"]
    E -->|LSA 失败| E1["503 无法建立用户上下文"]
    E --> F["FileAccessChecker.ReadSecurityDescriptor<br/>DACL + Owner（必需）"]
    F --> G["FileAccessChecker.Check<br/>AuthzAccessCheck 请求 0x1"]
    G --> H["200 信封 + data.allowed"]
```

## 5. 缓存与并发

| 对象                 | 生命周期     | 说明                                                                       |
| -------------------- | ------------ | -------------------------------------------------------------------------- |
| `AuthzSession`       | 单例，进程级 | 资源管理器；启动时初始化，DI 在进程退出时释放                              |
| `ClientContextCache` | 单例         | `SID → AuthzClientContext`，默认 TTL 15 分钟（组成员变更靠 TTL 兜底刷新）  |
| 安全描述符           | **不缓存**   | 单次读取本地约 0.18 ms、SMB 约 2.4 ms；缓存 ACL 会返回陈旧权限结论，不值得 |

缓存项带**引用计数**：正在执行 `AuthzAccessCheck` 的请求即使遇到 TTL 到期或服务关闭，也不会拿到已释放的原生句柄 —— 过期/移除的上下文会在最后一个租约 `Dispose` 后才释放。并发未命中时，只有 `TryAdd` 成功的那个上下文被保留，竞争失败者销毁自己刚建的那个再重试。

实测本机（`cst\1094`，本地 NTFS）：首个请求约 14–21 ms（含一次上下文创建），后续约 0.8–1.1 ms。

配置（`appsettings.json`）：

```json
"AccessCheck": { "ClientContextTtlMinutes": 15 }
```

`ClientContextTtlMinutes < 1` 会在启动时校验失败。

## 6. 边界与已知限制

1. **只判 NTFS DACL**：不含共享权限（UNC 的 share ACL 普通用户读不到）、FAT/exFAT（无 ACL = 全权）、AppLocker/WDAC、完整性级别、EDR、文件被独占锁定等运行时因素。
2. **UNC 路径**的 `warning` 固定提示共享权限未知；不要让调用方把 `allowed=true` 当成「一定能打开」。
3. **`BUILTIN\*` 别名按客户端解析**：判远端对象时，服务器上的 `BUILTIN\Administrators` 与客户端本地管理员组不是同一批人；域组不受影响。
4. **UAC deny-only 差异**：非提权交互令牌里 `BUILTIN\Administrators` 是 deny-only，真实打开会被拒，而 Authz 用完整组展开会判「允许」。本服务对应的是**网络登录**语义（与 SMB 访问一致）。
5. **空 DACL ≠ NULL DACL**：空 DACL（无 ACE）拒绝所有人，NULL DACL 允许所有人，`AuthzAccessCheck` 按文档遵守该语义。
6. **目录判定**只检查 `FILE_LIST_DIRECTORY`；穿过多级父目录所需的 `FILE_TRAVERSE` 默认被 `SeChangeNotifyPrivilege` 绕过，通常不构成拦截。
7. **本服务没有认证/授权**：谁都能查询任意账号对任意路径的读权限，且响应会暴露 SID 与路径存在性。对外暴露前必须由网关/内网策略限制访问来源。

## 7. 自测

```powershell
dotnet build .\NTFSAuthCheckService.csproj
$exe = '.\bin\Debug\net10.0-windows\NTFSAuthCheckService.exe'
$proc = Start-Process $exe -ArgumentList '--urls','http://127.0.0.1:5176' -PassThru
```

允许用例（文件与目录分别应 `allowed=true`、`win32Error=0`、`warning=null`）：

```powershell
$body = @{ path = 'C:\Windows\win.ini'; user = 'cst\1094' } | ConvertTo-Json -Compress
Invoke-RestMethod -Uri 'http://127.0.0.1:5176/api/access/check' -Method Post `
    -ContentType 'application/json; charset=utf-8' -Body $body | ConvertTo-Json -Depth 5
```

拒绝用例（服务账户是 owner，因此仍能读安全描述符）：

```powershell
$p = Join-Path $env:TEMP 'ntfs-authcheck-deny.txt'
Set-Content -LiteralPath $p -Value 'x'
$sid = ([System.Security.Principal.NTAccount]'cst\1094').Translate([System.Security.Principal.SecurityIdentifier])
$acl = Get-Acl -LiteralPath $p
$acl.SetAccessRuleProtection($true, $false)
$acl.AddAccessRule([System.Security.AccessControl.FileSystemAccessRule]::new(
    $sid,
    [System.Security.AccessControl.FileSystemRights]::Read,
    [System.Security.AccessControl.AccessControlType]::Deny))
Set-Acl -LiteralPath $p -AclObject $acl
# 期望：HTTP 200、success=true、data.allowed=false、data.win32Error=5
```

清理：

```powershell
icacls $p /reset
Remove-Item -LiteralPath $p -Force
Stop-Process -Id $proc.Id -Force
```

错误用例：不存在的绝对路径 → 404；`foo.txt` → 400；`user='cst\definitely-no-such-user-9999'` → 400；`path=''` → 400（带 `errors`）。全部响应都应是同一信封，`application/json`。

## 8. 项目结构

| 路径                                                      | 内容                                                                            |
| --------------------------------------------------------- | ------------------------------------------------------------------------------- |
| `Authz/Native.cs`                                         | `authz.dll` P/Invoke 声明与结构体                                               |
| `Authz/FileAccessRights.cs`                               | NTFS 访问位枚举（`Read`/`ReadFull`/`WriteFull`/`All`）                          |
| `Authz/AuthzSession.cs`                                   | `AuthzSession`（资源管理器）、`AuthzClientContext`（用户上下文）、`SidResolver` |
| `Authz/FileAccessChecker.cs`                              | 读安全描述符（`path, isDirectory`）+ `AuthzAccessCheck`（栈上内存，0 分配）     |
| `Services/ClientContextCache.cs`                          | SID 缓存 + TTL + 引用计数租约                                                   |
| `Services/AccessCheckService.cs`                          | 路径校验 → 类型判定 → 取租约 → 读 SD → 判权                                     |
| `Services/UserContextUnavailableException.cs`             | 「未知」结论（→ 503），与「无权限」区分                                         |
| `Models/ApiResponse.cs`                                   | 统一响应信封与 `ModelState` 转换                                                |
| `Models/AccessCheckRequest.cs` / `AccessCheckResponse.cs` | HTTP 契约                                                                       |
| `Controllers/AccessCheckController.cs`                    | 端点、异常 → 状态码映射、请求日志                                               |
| `Program.cs`                                              | DI、选项校验、启动即初始化 Authz、统一 400/500 出口                             |

日志：`Information` 记录 `path/user/sid/allowed/elapsedMs`，失败记录 `Warning`（含 `status` 与 `detail`），未处理异常记录 `Error`（不带堆栈给客户端）。
