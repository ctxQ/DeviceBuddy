# 设备助手 3.4.0 · YolingOS 2.0

目标框架为 `net10.0-windows10.0.19041.0`，发布架构为 Windows x64。使用现有自启键 `DeviceBuddy`、单实例互斥量和 `%APPDATA%\BthBuddy\settings.ini`。首次使用默认深色，完成偏好设置才启动监听。已有用户沿用自动扫描偏好。再次运行会通过当前会话的事件通知已有实例显示设备列表。

## 触摸板

托盘开关控制当前会话。`--touchpad` 打开光轨面板，已有实例时通知它显示面板。`--touchpad-on` 供已完成首次设置的用户启动程序时直接开启后台遥控，不改保存的启动偏好。命令行 `--preview touchpad` 禁止真实遥控，供打包验证使用。

`BthBuddy.Touchpad` 共享 `PulsePad` 的手势、桌面截取和光轨代码。用户打开面板或启用遥控后，主程序在独立 STA 线程上运行 WPF 和 WebView2。托盘图标和应用退出流程统一由 AppHost 管理。独立版与内嵌模块共用会话事件，防止同时接管。需要修改 Windows 外接鼠标联动选项时，同一可执行文件的恢复助手先启动并等待退出信号。

可运行 `dotnet run --project BthBuddy.Checks -c Release -- --touchpad-panel ./work/pad.png` 验证单实例保护、托管窗口和五指绘制。使用 `dotnet run --project PulsePad/Checks -c Release` 验证触点分包、旋转、三指和五指捏合、选框及模拟剪贴板内容。

`GestureProfile` 统一定义可绑定手势、兼容动作和默认值。主程序读取 `%APPDATA%\BthBuddy\gestures.json`，独立版读取 `%APPDATA%\PulsePad\gestures.json`。编辑器通过本地 WebView 消息提交完整草稿，校验后原子写入，下一次手势生效。命令行预览不写用户文件。导航动作只允许 `PadShortcuts` 内置的按键组合。

## 在线更新验证

- `BthBuddy.Checks.exe --github` 查询 GitHub 最新正式版及其便携包元数据。
- `BthBuddy.Checks.exe --github-download` 实际下载并校验最新便携包，在临时目录检查程序版本和摘要，不安装或运行下载的文件。
- `BthBuddy.Checks.exe --mirror-download` 在相同的 GitHub 元数据检查后，优先从 GH-Proxy 下载。每次换站输出线路名，末尾的 `Mirror=True` 表示最终通过校验的文件来自加速站。此检查不安装下载的程序。
- `BthBuddy.Checks.exe --installed-updates "当前程序完整路径"` 在已运行的托盘实例中检查更新。存在恢复助手时按 Avalonia 窗口归属定位主进程。
- `BthBuddy.Checks.exe --rehearse-update "旧版本程序" "本地新版本便携包.zip"` 只在临时副本上验证替换和回退。成功路径启动本地构建的触摸板预览，失败路径核对旧程序能否逐字节恢复。

下载大于或等于 16 MiB 的更新包时，最多使用四个并行字节范围。若首个请求返回完整包，使用单路下载。GH-Proxy 等待响应头最多 18 秒，分段读取空闲超时 25 秒，GitHub 的读取空闲超时为 90 秒。分段断线允许在原站从写入位置续传两次。仅通过预设的 `https://gh-proxy.org/` 前缀下载，拒绝加速站重定向。下载或校验失败时清空临时包，再按相同的官方版本和摘要从 GitHub 获取。用户取消时不切换线路。写入临时文件后依次检查总长度、整包 SHA-256、可执行文件名、产品名和版本。

## 桌面壁纸

- 右击托盘图标，选择「壁纸设置」。命令行 `设备助手.exe --wallpaper` 也可以打开同一个设置窗口，已有的未保存编辑会保留。
- 浅色和深色各用一张图。支持选择文件、拖放、使用当前桌面、互换、取消和恢复已有雪山图。固定模式只需选择对应的一张。暂停后只保存图片，不改桌面。保存时验证位图并复制原图，支持 JPG、JPEG、PNG 和 BMP。
- `WallpaperService` 在独立 STA 线程串行处理保存、系统颜色更新和失败重试。通过 `RegNotifyChangeKeyValue` 订阅当前用户的 `Themes\Personalize`，按 `SystemUsesLightTheme` 选择图片。连续通知等待 550 ms 再取值。设备助手自身的界面主题与壁纸独立。
- `WindowsWallpaper` 通过 `IDesktopWallpaper` 更新所有显示器。默认保留 Windows 的图片布局。用户可指定填充、适应、拉伸、居中、平铺或跨区。沿用系统布局且 COM 服务不可用时，保留旧版的系统参数接口作为备用。
- 编辑数据在 `%LOCALAPPDATA%\BthBuddy\Wallpapers`。配置文件 `settings.json` 使用相对文件名和字符串枚举，原子替换。用户选择的图片副本保存在 `Images`。新电脑无配置时默认暂停。仅在有 `Images\Light.png` 和 `Images\Dark.jpg` 时提供「恢复雪山」。两个发布版和源码包均不携带个人图片。
- 不要让旧的独立壁纸工具与设备助手同时切换桌面。如需关闭集成功能，可在「切换方式」选择「暂停切换」再保存。

## 更新与验证

- `GitHubUpdates` 仅查询 `ctxQ/DeviceBuddy` 的最新正式版。发布标签使用 `v主.次.修订`，便携 ZIP 需位于该标签下，文件名使用 `DeviceBuddy-版本号-win-x64-portable.zip`，并提供 GitHub 的 SHA-256 资产摘要。仅接受根目录唯一的「设备助手.exe」。摘要用于发现下载错误，不能替代发布者签名。
- `UpdateService` 负责后台检查、手动检查、取消及下载进度。自动检查默认开启，首次设置完成后生效。仅单文件发行版可一键更新。更新期间其他文件保持原样，随附文档以新版发布页为准。
- `UpdateInstaller` 使用旧程序的备份副本等待主进程正常退出。重新检查两个文件的摘要，再在原目录原子替换主程序。新版初始化托盘后必须确认启动成功，否则尝试回退。后续版本须保留 `--updated` 确认协议。用户备份位于 `%LOCALAPPDATA%\BthBuddy\Backups`。
- `BthBuddy.Checks` 默认用模拟响应验证版本、下载、校验、取消和回退。`--github` 只读查询线上正式版。`--verify-update-package <ZIP 路径>` 用成品包和同目录的校验文件验证更新器。发布工作流会执行这项检查。

## 构建和发布

在含 `BthBuddy` 和 `BthBuddy.Checks` 的父目录运行。需要 .NET 10 SDK 及 Windows 桌面目标包。首次构建需从 NuGet 还原缺少的 Avalonia 和微软依赖。YolingOS.Avalonia 和 YolingOS.Core 的正式 2.0.0 本地包在 `BthBuddy/packages`，无需单独安装 UI 库。

~~~powershell
dotnet build .\BthBuddy -c Release
dotnet publish .\BthBuddy -c Release -r win-x64 --self-contained false -o .\release\本机版
dotnet publish .\BthBuddy -c Release -r win-x64 --self-contained true -o .\release\便携版
~~~

本机版要求 .NET 10 Desktop Runtime x64。便携版包括 .NET 运行时。公开分发请从项目根目录运行 `pwsh -File .\packaging\build.ps1`，将程序、隐私说明、使用说明和第三方声明一起打包。手动更新前，请先从托盘退出正在运行的实例，保留原程序副本。不要同时运行两个版本。

## 设计系统接入

- `DeviceApp.axaml` 引用 YolingOS.Avalonia 2.0.0 的 `Themes/Desktop.axaml`，使用 Avalonia Desktop 12.2.2 及 Skia 渲染。通过主题库的 `Theme.SetTheme` 切换深浅色。托盘和壁纸卡片采用 GlassBorder、ContinuousBorder、状态徽章和设计系统的图标与语义画刷。
- `DeviceNotices.cs` 负责设备内容。正式运行与测试分别使用 YolingOS 的 NoticeIsland.Desktop 和 IslandHost。贴顶刘海由组件库提供，排队消息在下方显示。DesktopIsland 为单条纯提示启用鼠标穿透，出现交互卡片或候选消息时恢复操作。
- 发现新设备后 10 秒自动关闭，悬停或切到其他消息不延长时限。点击配对时取消倒计时，配对失败会重新计时 10 秒。关闭、替换或移出队列时会取消旧任务，过期回调不能关闭新消息。
- OverviewPanel 根据设备快照更新列表，保留折叠和滚动状态。BatteryMeter 只显示已连接 BLE 设备的有效电量。TrayPanel 按光标所在显示器定位，系统托盘继续使用 Windows Forms 的 NotifyIcon。

## 蓝牙扫描

经典蓝牙查询返回 Windows 错误码 1238 时，在原扫描线程中等待 1.5 秒后重试一次。重试成功不弹窗。再次返回 1238 时，优先使用本轮 WinRT 读取到的记录，均为空则保留上一份设备列表。重复警告至少间隔 5 分钟。备用列表不能证明发现新设备成功。该分支将搜索模式、数量、错误码和重试结果记录到 `%LOCALAPPDATA%\BthBuddy\Logs\devicebuddy.log`，不附带设备名称或地址。

## 验证

~~~powershell
dotnet run --project .\BthBuddy.Checks -c Release -- .\work\final-review
dotnet run --project .\BthBuddy.Checks -c Release -- --desktop
dotnet run --project .\BthBuddy.Checks -c Release -- --probe
dotnet run --project .\BthBuddy.Checks -c Release -- --test-window
dotnet run --project .\BthBuddy.Checks -c Release -- --test-colors
dotnet run --project .\BthBuddy.Checks -c Release -- --probe-wallpaper
dotnet run --project .\BthBuddy.Checks -c Release -- --new-timeout
~~~

第一条命令用 Avalonia.Headless 与 Skia 在 100%、125%、150%、200% 下渲染示例数据和深浅主题，模拟验证 1238 的重试、取消及保留列表，检查控件密度、键盘焦点、按钮、低电量、长名称、长列表、配对重试、自动扫描开关、USB 插拔及防抖。第二条短暂展示真实桌面刘海和托盘，检查贴顶定位、纯提示鼠标穿透、交互恢复和面板重新打开。第三条只读枚举本机蓝牙和串口，启动并停止蓝牙状态监听，不发起配对。需要验证已运行的同版本程序时，可将 `--probe` 替换成 `--installed "设备助手.exe 的完整路径"`。它会再次启动应用，验证原进程显示列表后关闭这次打开的列表。

普通检查还覆盖壁纸设置和导入、取消、文件失效、主题变化、通知合并与暂停恢复。默认使用 Windows 自带示例图，输出目录后可附带一个含 `Light.png` 和 `Dark.jpg` 的测试目录。`--test-window` 在真实窗口验证编辑流程，用临时文件和模拟桌面写入。`--test-colors` 在独立的临时注册表键上验证系统通知，完成后删除测试键。`--probe-wallpaper` 只读检查当前系统模式、壁纸和保存配置。以上检查均不改真实桌面和配色。使用 `--installed-wallpaper "设备助手.exe 的完整路径"` 可验证安装后的设置窗口能重入并取消。

`--new-timeout` 运行真实计时器，验证超时、同设备替换、排队消息、模拟配对窗口和失败重试。`--preview-new "设备助手.exe 的完整路径"` 会运行发布版的示例刘海并测量桌面显示时间。

可单独运行 `设备助手.exe --preview dots` 或 `设备助手.exe --preview overview --light` 查看离线示例。预览还支持 `new`、`paired`、`connected`、`remembered`、`usb`、`empty`、`island`、`tray`、`wallpaper`。预览不会发起真实配对、启动自动扫描、保存偏好或修改桌面。
