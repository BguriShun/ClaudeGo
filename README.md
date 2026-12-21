# ClaudeGo

Windows 上使用 Claude Code 的小工具：启动前检查代理，检测网络环境，一键切换系统地区。

## 下载

在 [Releases](../../releases/latest) 下载 `ClaudeGo.exe`，双击即可运行。

- 单个文件，已自带 .NET 运行环境，无需安装。
- 支持 64 位 Windows 10 / 11，普通权限运行。
- 首次运行时，Windows 可能提示“已保护你的电脑”：点“更多信息” → “仍要运行”。

## 功能

### 启动 Claude

- 启动前检查 v2rayN：TUN 模式、全局路由、系统代理必须开启，否则不启动。
- 核对本机时区、语言与出口 IP 所在地；不一致时提示切换地区。
- 在 Windows Terminal（没有时用 PowerShell）中打开 Claude Code，工作目录可自选。
- 托盘菜单可直接启动；可创建桌面快捷方式。
- Claude Code、Windows Terminal、v2rayN 的位置均自动检测，也可在「高级设置」中手动指定。

### 网络环境检测

参考 [ip.net.coffee/claude](https://ip.net.coffee/claude/) 的检测项，共 12 项：

| 分组 | 检测项 |
|---|---|
| 代理与出口 | 代理客户端、出口 IP、IP 类型（住宅 / 数据中心）、风险标记 |
| Claude 服务 | 地区支持、服务连通与延迟、官方状态 |
| 环境一致性 | 时区、语言 |
| 泄露检测 | DNS、WebRTC、IPv6 |

- WebRTC 检测使用本机 Edge（或 Chrome）的无头模式，不会打开窗口。
- 浏览器指纹需在浏览器中检测，界面提供在线检测链接。

### 切换地区

支持中国大陆、美国、日本、韩国、香港、台湾、西班牙七个地区，一次切换显示语言、时区、区域格式、国家/地区和键盘。

- 默认切换只改当前用户的设置，不需要管理员权限。显示语言需注销后生效。
- 「完整切换」会同时更改非 Unicode 程序语言，需要管理员权限并重启。
- 「同步 Chrome 语言」将 Chrome 网页语言一并改为所选地区语言。
- 「语言包」检查各地区的显示语言与键盘是否已安装，缺少的可由 Windows 从微软下载。
- 切换前自动备份原设置，原有语言和输入法保留。

## 数据位置

- 启动设置：`ClaudeLauncher.ini`，与 `ClaudeGo.exe` 放在同一目录。
- 日志与备份：`%LOCALAPPDATA%\RegionSwitcher`。

## 从源码编译

需要 [.NET 10 SDK](https://dotnet.microsoft.com/download)：

```powershell
dotnet publish ClaudeToolbox.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -o publish
```

生成的 `publish\ClaudeGo.exe` 即可单独分发。

## 命令行参数

| 参数 | 作用 |
|---|---|
| `--claude` | 不打开主窗口，检查代理后直接启动 Claude |
| `--claude-settings` | 先打开「高级设置」再启动 |
| `--region` | 打开主窗口并显示「切换地区」 |
| `--network` | 打开主窗口并立即运行网络检测 |
| `--tray` | 启动后只显示托盘图标 |
