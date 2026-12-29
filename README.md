# 设备助手 · DeviceBuddy

一款在 Windows 系统托盘运行的小工具。蓝牙设备连接或 USB 串口接入时，屏幕顶部会显示一条刘海提示。你还可以给 Windows 浅色和深色模式各选一张壁纸。

[下载安装包和便携包](https://github.com/ctxQ/DeviceBuddy/releases/latest) · [更新记录](CHANGELOG.md) · [隐私与数据清理](PRIVACY.md) · [反馈问题](https://github.com/ctxQ/DeviceBuddy/issues)

<p>
  <img src="docs/tray.png" width="316" alt="设备助手托盘菜单">
  <img src="docs/overview.png" width="361" alt="设备列表中的蓝牙电量和 USB 串口">
</p>

## 下载与安装

适用于 **Windows 10 2004 及以上版本和 Windows 11 的 x64 电脑**。两个版本均包含 .NET 10 运行时，选择一个即可。

| 下载文件 | 如何使用 |
| --- | --- |
| [中文版安装包](https://github.com/ctxQ/DeviceBuddy/releases/download/v3.2.0/DeviceBuddy-3.2.0-win-x64-setup.exe) | 为当前用户安装，添加开始菜单入口，可在 Windows 设置中卸载 |
| [免安装 ZIP](https://github.com/ctxQ/DeviceBuddy/releases/download/v3.2.0/DeviceBuddy-3.2.0-win-x64-portable.zip) | 完整解压，运行「设备助手.exe」。如需开机启动，先把文件夹放到固定位置 |

本版未做代码签名。请从本仓库 Releases 下载，使用 PowerShell 的 `Get-FileHash 文件路径 -Algorithm SHA256` 与同版本的 [SHA256SUMS.txt](https://github.com/ctxQ/DeviceBuddy/releases/download/v3.2.0/SHA256SUMS.txt) 核对。安装版与便携版共享当前 Windows 用户的设置和壁纸副本。

## 检查与安装更新

**3.1.0 及更早版本需先手动升级一次。** 右击托盘图标退出旧版，再运行新版安装包。便携版请先备份旧程序，将新版解压到原位置，保留原程序路径。

从 3.2.0 起，右击托盘图标进入「偏好设置与关于」。默认在启动约 45 秒后及连续运行期间每 24 小时向 GitHub 查询正式版。可关闭「自动检查更新」并保存，也可以随时手动点击「检查更新」。

发现新版时，顶部刘海和托盘菜单会提示。先保存偏好、关闭壁纸设置，再点击「一键更新」。下载期间可以取消。设备助手会校验包大小、SHA-256、产品名与版本，备份原程序、偏好和壁纸，再替换当前程序并重启。新程序未通过启动检查时会尝试回退。若所在目录不可写或网络受限，可从上方链接手动升级。

## 第一次使用

1. 选择需要的通知，点击「开始使用」。默认不主动搜索附近设备，不开启开机启动或更改桌面。
2. 在任务栏右侧找到蓝牙图标。若看不到，请展开隐藏的托盘图标。双击打开列表，右击打开菜单。
3. 点击「立即扫描」搜索附近设备。打开「自动扫描」可约每 30 秒搜索一次。关闭后仍会刷新已配对设备的连接状态与串口列表。
4. 「偏好设置与关于」可以单独控制新设备、蓝牙连接、USB 串口和启动摘要提示。

<details><summary>查看首次设置界面</summary>
<img src="docs/welcome.png" width="510" alt="首次使用的隐私说明与通知选择">
</details>

## 通知和设备列表

- 发现新设备时显示 10 秒，超时不会配对。点击配对时暂停计时，失败后有新的 10 秒供重试。部分设备需要在 Windows 蓝牙设置中完成配对。
- 多条通知同时出现时，可点击下方图标切换。单条纯提示支持鼠标穿透。
- 设备列表按连接状态分组，支持滚动查看。仅部分已连接的 BLE 设备提供电量。串口信息取决于 Windows 驱动，设备助手不会占用串口或收发串口数据。
- Windows 返回蓝牙错误 1238 时会自动重试一次，并尽量保留可用列表。若搜索仍失败，稍后点击「立即扫描」。

## 让壁纸跟随系统

右击托盘图标进入「壁纸设置」，选取或拖入浅色和深色图片。支持 JPG、JPEG、PNG 和 BMP。选择「跟随系统颜色」，点击「保存并应用」。选择固定壁纸时只需选一张图，暂停切换时仅保存选图。

跟随的是 Windows 的系统颜色模式，托盘里的太阳和月亮只切换设备助手的外观。多屏会同时使用同一张壁纸。切换功能需要设备助手在后台运行。

## 卸载与反馈

退出后从「设置 → 应用」卸载安装版。免安装版请先关闭开机启动，再退出并移除程序文件。为避免误删正在使用的壁纸，默认保留用户数据。[查看存储位置和清理步骤](PRIVACY.md)。

反馈时请附上应用版本、Windows 版本、重现步骤和实际现象。上传截图或日志前请隐藏个人路径、设备名和蓝牙地址。

## 构建

在 Windows x64 上使用 .NET 10 SDK。项目随附 YolingOS 2.0 编译包，其他依赖来自 NuGet。生成中文安装包还需要 PowerShell 7 和 Inno Setup 7。

~~~powershell
dotnet build .\BthBuddy.Checks -c Release
dotnet run --project .\BthBuddy.Checks -c Release --no-build -- .\work\review
dotnet run --project .\BthBuddy.Checks -c Release --no-build -- --new-timeout
pwsh -File .\packaging\build.ps1
~~~

构建产物位于 `release\版本号`。更多细节见[开发说明](BthBuddy/README.md)和[第三方组件声明](THIRD-PARTY-NOTICES.md)。
