# 集群健康检查，自动启动服务

程序会每隔 10s 会自动检查并更新配置文件

- 配置缺失/损坏时会打日志并自动重试，不会退出守护进程
- `EnvironmentVariables` 通过进程 API 直传子进程，不再生成临时 bat
- `UserName` + `Password` 设置后通过 `CreateProcessWithLogonW` 以该用户身份启动，支持 `DOMAIN\user` 与 `user@domain`；密码明文保存在配置中，注意文件权限
- 以指定用户运行时，未配置 `EnvironmentVariables` 则使用目标用户的配置文件环境，配置后则使用守护进程环境叠加配置项
- 未配置 `Port` 时按进程检测存活：`Path` 为绝对路径则比对可执行文件完整路径，否则比对进程名

# publish

    dotnet publish -r win-x64 -c Release
