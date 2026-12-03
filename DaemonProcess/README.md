# 集群健康检查，自动启动服务

程序会每隔 10s 会自动检查并更新配置文件

- 配置缺失/损坏时会打日志并自动重试，不会退出守护进程
- `EnvironmentVariables` 通过进程 API 直传子进程，不再生成临时 bat
- 未配置 `Port` 时按进程检测存活：`Path` 为绝对路径则比对可执行文件完整路径，否则比对进程名

# publish

    dotnet publish -r win-x64 -c Release
