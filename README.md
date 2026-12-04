<p align="center"><strong>ShareX Streamline</strong></p>
<p align="center">ShareX 二次开发版 · 截图 / 录屏 / 视频剪辑流程精简</p>

<div align="center">

[![License: GPL-3.0](https://img.shields.io/badge/License-GPL--3.0-brightgreen.svg)](./LICENSE.txt)
[![Base](https://img.shields.io/badge/Base-ShareX%2022.4.0-blue.svg)](https://github.com/ShareX/ShareX)
[![UI](https://img.shields.io/badge/UI-Avalonia%2012-purple.svg)](https://github.com/AvaloniaUI/Avalonia)
[![.NET](https://img.shields.io/badge/.NET-10-512BD4.svg)](https://github.com/dotnet/runtime)

</div>

---

## 这是什么

**ShareX Streamline** 基于开源项目 [ShareX](https://github.com/ShareX/ShareX) 22.4.0（Avalonia 分支）二次开发，目标是把「截图 → 标注 → 复制/保存/贴图」和「录屏 → 剪辑 → 复制/导出」这两条最常用的链路做短、做顺手。

原版 ShareX 功能非常全，但很多操作要经过多层确认；这个分支删掉了区域截图和区域录屏里多余的步骤，把常用动作直接放到选区旁边，并重做了录屏后进入视频剪辑器的流程。

> **操作手感借鉴了 [Snipaste](https://zh.snipaste.com/)**：截图后工具条贴在选区旁边、复制/保存/贴图一键完成、贴图直接落在原选区位置。这个交互范式最早由 Snipaste 普及，本项目只是把它搬到 ShareX 的截图/录屏流程里。

## 新增 / 改造的功能

### 区域截图

- **工具条重排**：标注工具在前，`复制图像` / `保存图像` / `固定到屏幕` 三项移到工具条**最右侧**并带分隔线。
- **未选中时隐藏工具条**：刚打开选区层只是移动鼠标（预选）时不显示工具条；开始拖拽框选或单击选中窗口后才出现。
- **贴在原处**：点「固定到屏幕」后，贴图直接出现在刚才框选的位置，而不是屏幕角落。
- **点一下就结束**：点「复制 / 保存 / 贴图」等同双击完成截图并退出选区层；保存对话框取消时保持选区层不关闭。
- **首帧不再卡顿**：缓存窗口类名/进程名的查询，去掉进程内 UI Automation 的残留调用，避免首次截图时 UI 线程被卡住几秒（Windows 报「程序无响应」）。

### 区域录屏

- **选择层 + 设置条同时出现**：按录屏快捷键后，弹出区域选择层的同时显示原来的录制设置条（音频/麦克风/摄像头/延迟等），不再先选完区域再弹一次确认。
- **选中即录**：框选/单击选中区域后，点设置条的「开始录制」**或直接在选区内双击**，立刻在所选区域开始录制，没有二次确认界面。
- **设置条位置自适应**：设置条跟随选区，优先放在选区下方，下方空间不足时自动放到上方；显示/隐藏带淡入淡出位移动效，未选中时不显示。
- **录制控制条**：录制中显示计时/暂停/重开/中止，控制条同样围绕选区摆放（下方优先，否则上方），并可按需要隐藏计时或按钮文字。
- **按键/鼠标输入浮层**：录制时可叠加显示实时按键与鼠标动作（按住时长、最多显示数量、背景/文字/高亮配色可调），**技术方案参考 [Keyviz](https://github.com/mulaRahul/keyviz)**。

### 录屏后的视频剪辑器

- **不再自动保存**：录完直接进入视频剪辑器，录像只写到临时目录；**只有点「保存/导出」并选择路径时才会真正落盘**。
- **复制到剪贴板 / 导出 GIF 照常可用**：这两项会在临时目录生成中间文件并复制到剪贴板，关闭剪辑器时自动清理，不在截图目录里留垃圾文件。
- **标注功能本地化**：标注工具条（选择 / 文字 / 方框、播放头对齐、删除、全部清除）以及样式区（内容 / 大小 / 粗细 / 颜色 / 填充）的所有文案和悬浮提示均已本地化。
- **粗细改为可选下拉**：边框粗细从自由输入改为 **1~10** 下拉，列表最多显示 5 行，其余用滚轮或右侧滚动条查找；选中文字标注时自动隐藏该行。
- **编辑器形态参考 [OpenCut](https://github.com/opencut-app/opencut-classic)**：时间轴 + 选区裁剪 + 预览播放 + 叠层标注 + FFmpeg 导出的整体结构，思路来自 OpenCut 这类「时间轴式视频编辑器」。

### 应用层

- **关闭上游更新检测**：不再访问 GitHub 检查新版本，设置页移除「自动检查更新 / 更新通道 / 安装开发版」入口。
- **默认值即常用配置**：把当前偏好的截图后任务、热键、录制参数、内置 ffmpeg 路径等写进代码默认值，新装即可用。
- **移除默认图像效果预设**：不再自带「文字水印」示例预设。
- **便携自带 ffmpeg**：安装包内附带 `ffmpeg.exe`，配置使用相对路径 `ffmpeg.exe`，解压即用。

## 默认快捷键

| 功能 | 快捷键 |
| --- | --- |
| 区域截图 | `Ctrl + Shift + X` |
| 全屏截图 | `PrintScreen` |
| 活动窗口截图 | `Alt + PrintScreen` |
| 区域录屏 | `Ctrl + Shift + C` |
| 录制 GIF | `Ctrl + Shift + PrintScreen` |

> 区域截图默认只把结果复制到剪贴板（不弹编辑器、不贴图）；录屏默认使用 **FFmpeg（gdigrab）** 录制——部分虚拟显示适配器（Todek / GameViewer / Mirage 等）上 Windows Graphics Capture 会交付不了帧，原生录制器可在设置里重新开启（「使用原生录制器」），卡住时会在 5 秒内报错并自动恢复，不会留下坏文件。

## 技术方案参考

| 项目 | 借鉴的方案 | 对应本项目实现 | 许可证 |
| --- | --- | --- | --- |
| [Keyviz](https://github.com/mulaRahul/keyviz) | 实时按键 / 鼠标动作可视化：键帽浮层、按住时长、同时按下的组合键并排展示、淡出动画与配色 | `ShareX.Tools/Tools/RecordingInputOverlay/`（录制时的输入浮层：`RecordingInputHook` 抓键鼠、`RecordingInputOverlayService` 管理显示、`RecordingInputOverlayOptions` 提供按住时长/最大数量/配色设置） | GPL-3.0 |
| [OpenCut (classic)](https://github.com/opencut-app/opencut-classic) | 时间轴式视频编辑器：轨道与播放头、入点/出点裁剪、实时预览、叠层（文字/方框）与导出管线 | `ShareX.Tools/Tools/VideoTrimmer/`（`VideoTrimmerTimeline` 时间轴、`WindowsMediaPlayer` 预览、`Annotations/` 叠层渲染、`VideoAnnotationOverlayFilter` 生成 FFmpeg `-filter_complex` 把标注烧进视频） | MIT |

> 两者都是**技术方案/交互形态上的参考**，代码为本项目按 ShareX 的技术栈（Avalonia + SkiaSharp + FFmpeg + Win32 钩子）重新实现，未直接引入其源码或依赖。Keyviz 与 OpenCut classic 均为 MIT/GPL 许可的开源项目，此处按原样致谢。

## 构建与运行时依赖

本项目是 ShareX 的衍生作品，完整继承了其依赖结构，并在其上增加了少量组件。下列项目均按其原始许可证分发，许可证原文见 [`Licenses/`](./Licenses) 目录与各项目主页。

### 基础项目

| 项目 | 用途 | 许可证 |
| --- | --- | --- |
| [ShareX](https://github.com/ShareX/ShareX) | 本项目的基础代码（截图/录屏/上传/工具集） | GPL-3.0 |
| [.NET 10](https://github.com/dotnet/runtime) | 运行时与基础类库（自包含发布） | MIT |

### UI 与 MVVM

| 项目 | 用途 | 许可证 |
| --- | --- | --- |
| [Avalonia](https://github.com/AvaloniaUI/Avalonia) | 跨平台 UI 框架（含 `Avalonia.Desktop`、`Avalonia.Themes.Fluent`、`Avalonia.Fonts.Inter`、`Avalonia.Controls.ColorPicker`） | MIT |
| [AvaloniaUI.DiagnosticsSupport](https://github.com/AvaloniaUI/AvaloniaUI.DiagnosticsSupport) | 开发期 UI 诊断 | MIT |
| [CommunityToolkit.Mvvm](https://github.com/CommunityToolkit/dotnet) | MVVM 源生成器（`ObservableProperty` / `RelayCommand`） | MIT |

### 图像、绘制与 OCR

| 项目 | 用途 | 许可证 |
| --- | --- | --- |
| [SkiaSharp](https://github.com/mono/SkiaSharp) | 图像渲染、绘制、编码（含 HarfBuzz 文本整形） | MIT |
| [Vortice.Windows](https://github.com/amerkoleci/Vortice.Windows) | Direct3D11 / Direct2D1 / DXGI / MediaFoundation 封装（原生录屏与视频预览） | MIT |
| [Microsoft.ML.OnnxRuntime.DirectML](https://github.com/microsoft/onnxruntime) | OCR 推理运行时（DirectML 加速） | MIT |
| [DirectML](https://github.com/microsoft/DirectML) | GPU 推理后端 | MIT |
| [PaddleOCR (PP-OCRv6)](https://github.com/PaddlePaddle/PaddleOCR) | OCR 模型（`Models/PP-OCRv6_small_det`、`PP-OCRv6_small_rec`） | Apache-2.0 |
| [ZXing.Net](https://github.com/micjahn/ZXing.Net) | 二维码识别/生成 | Apache-2.0 |

### 网络、存储与数据

| 项目 | 用途 | 许可证 |
| --- | --- | --- |
| [Newtonsoft.Json](https://github.com/JamesNK/Newtonsoft.Json) | 配置文件与 API 序列化 | MIT |
| [FluentFTP](https://github.com/robinrodricks/FluentFTP) | FTP/FTPS 上传 | MIT |
| [SSH.NET](https://github.com/sshnet/SSH.NET) | SFTP 上传 | MIT |
| [Microsoft.Data.Sqlite](https://github.com/dotnet/efcore) | 历史记录数据库（SQLite） | MIT |

### 音视频

| 项目 | 用途 | 许可证 |
| --- | --- | --- |
| [FFmpeg](https://github.com/FFmpeg/FFmpeg) | 视频转码、剪辑、GIF 导出、FFmpeg 录制（便携包内附带 `ffmpeg.exe`） | LGPL-2.1+ / GPL-2.0+（取决于构建配置） |
| [Windows Media Foundation](https://learn.microsoft.com/windows/win32/medfound/microsoft-media-foundation-sdk) | 系统原生 H.264/AAC 录制与解码 | 随 Windows 提供 |

### 其它

| 项目 | 用途 | 许可证 |
| --- | --- | --- |
| [Windows UI Automation](https://learn.microsoft.com/dotnet/framework/ui-automation/) | 区域选择时识别无窗口的子控件（通过 `UiaBridge` 助手调用 .NET Framework UIA 客户端） | 随 Windows 提供 |

> 说明：`UiaBridge` 的源码以嵌入式资源形式编译，首次运行时用系统自带的 .NET Framework `csc.exe` 在 `%LOCALAPPDATA%\ShareX\UiaBridge\` 下生成可执行文件，不额外分发二进制。

## 构建

环境要求：Windows 11、.NET SDK 10。

```powershell
dotnet build -c Release -p:Platform=x64 --self-contained true -p:NuGetAudit=false /m ShareX.sln
```

产物：`ShareX/bin/Release/win-x64/ShareX.exe`（自包含，可直接运行）。

## 打包便携版

```powershell
dotnet run --project ShareX.Setup -c Release -- -Job CreatePortable -Platform x64 -Silent
```

产物：`Output/ShareX-<版本>-portable-x64.zip`。解压后的目录结构：

```
ShareX.exe         启动器（.NET Framework，无额外依赖），单独放在最外层方便查找
请先读我.txt        简短说明
app\               程序全部文件（运行时、语言包、OCR 模型、ffmpeg、Portable 标记），不要删除或移动
```

双击 `ShareX.exe` 即可运行（便携模式，配置与日志写在 `app\ShareX\` 下）。启动器只是把参数转发给 `app\ShareX.exe`，程序本体仍在 `app` 目录内。

> 打包脚本会把 `ShareX/bin/Release/win-x64/` 下的 `ffmpeg.exe` 一起带上；如果没有该文件，请先把 ffmpeg 放到该目录。

## 许可证

本项目遵循 **GNU General Public License v3.0**，与上游 ShareX 一致，详见 [LICENSE.txt](./LICENSE.txt)。二次开发部分同样以 GPL-3.0 发布。

## 致谢

- [ShareX](https://github.com/ShareX/ShareX) 及其贡献者：提供了完整的截图/录屏/上传基础设施
- [Snipaste](https://zh.snipaste.com/)：本项目区域截图/录屏的交互流程（选区旁工具条、一键复制/保存/贴图、贴图落在原处）借鉴自它
- [Keyviz](https://github.com/mulaRahul/keyviz)：录制时的按键/鼠标输入可视化方案参考
- [OpenCut (classic)](https://github.com/opencut-app/opencut-classic)：视频剪辑器的时间轴/裁剪/叠层导出方案参考
- 以及上面列出的所有开源项目的作者
