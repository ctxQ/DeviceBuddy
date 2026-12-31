# 组件与分发说明

设备助手使用 YolingOS.Avalonia、YolingOS.Core 2.0.0 的已编译包。项目中只附带运行和构建所需的版本，不包含设计系统源码。各组件的权利归各自权利人。仓库未为设备助手或 YolingOS 另行指定开源许可证。

Windows 发行包的 THIRD-PARTY-NOTICES.txt 包含下列使用 MIT 许可的组件的版权声明、许可文本，以及 .NET、ANGLE、SkiaSharp、HarfBuzzSharp 软件包附带的许可和第三方声明。具体版本由项目文件和构建时还原的包确定。

- Avalonia UI、Avalonia.Controls.DataGrid 与相关组件，Copyright 2013–2026 © The AvaloniaUI Project
- MicroCom.Runtime，Copyright 2021 © Nikita Tsukanov
- Tmds.DBus.Protocol，Copyright © Tom Deseyn
- Microsoft.Windows.SDK.NET、WinRT.Runtime，Copyright © Microsoft Corporation
- .NET Runtime、Windows Desktop Runtime，Copyright © .NET Foundation and Contributors
- SkiaSharp、HarfBuzzSharp，Copyright © Microsoft Corporation

触摸板面板使用 Microsoft.Web.WebView2 SDK 1.0.2792.45。构建时会将 SDK 随附的 LICENSE.txt 合并到发行包的 THIRD-PARTY-NOTICES.txt。面板使用本机的 Microsoft Edge WebView2 运行时。

安装向导使用 Inno Setup 7 构建。项目主页为 https://jrsoftware.org/isinfo.php 。
