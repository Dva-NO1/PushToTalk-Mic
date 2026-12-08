# PushToTalk-Mic 开发者文档

本文档面向参与维护、二次开发或审计代码质量的开发者，涵盖系统架构、Windows Core Audio 与低级输入钩子的实现原理、配置与自启机制、构建发布流程以及版本演进记录。

---

## 1. 总体架构

### 1.1 设计原则与语言约束
- **零第三方依赖、单文件分发**：直接面向 Windows 10 / 11 内置的 `.NET Framework 4.8` 运行时与系统自带编译器 `C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe`，仅引用 6 个系统内置程序集（`System`、`System.Core`、`System.Drawing`、`System.Windows.Forms`、`System.Runtime.Serialization`、`System.Xml`）。
- **严格 C# 5.0 语法兼容**：为确保任何普通 Windows 机器上的 `csc.exe` 均可零配置编译，全仓源码统一遵循 C# 5.0 语法（不使用 `?.`、`$""`、`nameof()`、`out var`、表达式体成员 `=>`、模式匹配等 C# 6+ 语法），并强制开启 `/warn:4 /warnaserror+`。
- **关键路径零阻塞**：低级输入钩子回调与 COM 音频通知回调严禁执行任何磁盘 IO、UI 刷新、同步 `Control.Invoke` 或同步 COM 调用，彻底消除钩子超时摘除与 AudioSrv 死锁风险。

### 1.2 分层与线程模型

```mermaid
flowchart TB
    subgraph UIThread["UI 线程 (STA / WinForms 消息循环)"]
        HOOK["GlobalInputHook\nWH_KEYBOARD_LL / WH_MOUSE_LL"]
        TRAY["TrayApplicationContext\nBroadcastMessageWindow / NotifyIcon"]
        SETTINGS["SettingsForm\n设置与 1.5s 活动会话刷新"]
        OVERLAY["StatusOverlayForm\nUpdateLayeredWindow 穿透胶囊"]
    end

    subgraph CoreLayer["核心编排层"]
        CTRL["PushToTalkController\n状态机 / 配置编排 / 延迟统计"]
        CFG["ConfigStore & StartupShortcutManager\n原子 JSON / IShellLinkW"]
    end

    subgraph AudioThread["音频专用后台线程 (MTA / ThreadPriority.AboveNormal)"]
        SVC["MicrophoneService\nAudioWorkerLoop / 状态合并队列\n+120/300/600ms 落地复核\n外部反静音限频纠偏"]
        COM["CoreAudioInterop\nIMMDeviceEnumerator / IAudioEndpointVolume\nIMMNotificationClient / IAudioEndpointVolumeCallback\nIAudioMeterInformation / IAudioSessionManager2"]
    end

    HOOK -->|"极轻量回调 OnBoundInputStateChanged"| CTRL
    CTRL -->|"RequestMute (AutoResetEvent 无阻塞唤醒)"| SVC
    SVC --> COM
    COM -.->|"IMMNotificationClient / VolumeCallback\n(仅置标志 + 唤醒, 零同步 COM)"| SVC
    SVC -.->|"ThreadPool 异步事件队列\nMuteApplied / DefaultDeviceChanged"| CTRL
    CTRL -.->|"BeginInvoke 切回 UI 线程"| TRAY
    TRAY --> SETTINGS
    TRAY --> OVERLAY
    CTRL <--> CFG
```

### 1.3 模块职责表

| 目录 / 文件 | 核心职责 |
| --- | --- |
| `src/Program.cs` | 进程入口、`Local\PushToTalkMic_SingleInstance_v1` 单实例互斥锁、`HWND_BROADCAST` 二次启动唤醒、命令行参数解析（`--minimized` / `--open-settings` / `--config`）、`ThreadException` / `UnhandledException` 应急恢复麦克风。 |
| `src/Core/Contracts.cs` | 跨层共享枚举（`InputBindingKind`、`PushToTalkMode`、`MicControlState`、`OverlayCorner`、`MicControlScope`）、`DataContract` 配置模型（`InputBinding`、`AppConfig`）、事件参数与 `IMicrophoneService` 接口。 |
| `src/Core/PushToTalkController.cs` | 状态机核心：管理 `Disabled / Muted / Talking` 三态、按住与切换双模式、长按自动重复抑制（`_isBindingHeld`）、延迟统计（最近/峰值/计数）与幂等 `Shutdown()`。 |
| `src/Audio/CoreAudioInterop.cs` | 手写纯 COM P/Invoke 接口与结构体定义，严格按 Windows SDK (`mmdeviceapi.h` / `endpointvolume.h` / `audiopolicy.h` / `propsys.h`) vtable 顺序对齐。 |
| `src/Audio/MicrophoneService.cs` | 独立 `AboveNormal` MTA 音频线程；预缓存受控录音端点、同步硬静音、热插拔与默认设备切换跟随、落地复核、外部反静音纠偏与活动录音会话只读查询。 |
| `src/Input/GlobalInputHook.cs` | `WH_KEYBOARD_LL` 与 `WH_MOUSE_LL` 全局钩子安装/卸载、委托强引用防 GC、按键捕获模式、成对吞键防孤儿 Up。 |
| `src/Input/KeyNameHelper.cs` | 键鼠键码校验（屏蔽左/右键）、左右修饰键规范化与中文可读名映射（含 `MapVirtualKeyW` + `GetKeyNameTextW` 兜底）。 |
| `src/Config/ConfigStore.cs` | 基于 `DataContractJsonSerializer` 的缩进 UTF-8 JSON 读写、`.tmp` + `File.Replace` 原子落盘、目录写探针与 `%APPDATA%` 自动回退、字段清洗与损坏兜底。 |
| `src/Config/StartupShortcutManager.cs` | 纯 COM `IShellLinkW` + `IPersistFile` 操作用户启动文件夹 `.lnk` 快捷方式，零注册表读写。 |
| `src/UI/TrayIconFactory.cs` | 纯 GDI+ 抗锯齿绘制 32×32 三态托盘图标与应用图标，克隆 `Icon` 后立即调用 `DestroyIcon` 释放原生句柄防泄漏。 |
| `src/UI/TrayApplicationContext.cs` | 托盘常驻控制器；持有无 Owner 顶层 `BroadcastMessageWindow` 接收单实例唤醒与 `WM_QUERYENDSESSION`/`WM_ENDSESSION`/`WM_CLOSE`；所有跨线程回调统一经隐藏同步控件 `BeginInvoke` 调度。 |
| `src/UI/SettingsForm.cs` | 卡片式高 DPI WinForms 设置界面；提供一键按键捕获框、作用域/模式/拦截/悬浮窗/自启控制，以及仅在窗口可见时启用的 1.5s 活动录音会话展示定时器。 |
| `src/UI/StatusOverlayForm.cs` | 无边框置顶圆角悬浮胶囊，采用 `UpdateLayeredWindow` 32bpp 每像素 Alpha 绘制，结合 `WS_EX_TRANSPARENT \| WS_EX_LAYERED \| WS_EX_TOOLWINDOW \| WS_EX_NOACTIVATE`、`ShowWithoutActivation=true` 与 `WM_NCHITTEST` / `WM_MOUSEACTIVATE` 实现全鼠标穿透且永不抢焦点。 |

---

## 2. 核心机制实现原理

### 2.1 Windows Core Audio 端点控制

#### COM 接口清单（`src/Audio/CoreAudioInterop.cs`）
| 接口 / CoClass | GUID | 用途 |
| --- | --- | --- |
| `MMDeviceEnumerator` (CLSID) | `BCDE0395-E52F-467C-8E3D-C4579291692E` | 创建设备枚举器实例 |
| `IMMDeviceEnumerator` | `A95664D2-9614-4F35-A746-DE8DB63617E6` | 枚举 `eCapture` 活动端点、获取三角色默认端点、注册/注销设备变更回调 |
| `IMMDeviceCollection` | `0BD7A1BE-7A1A-44DB-8397-CC5392387B5E` | 遍历活动录音端点集合 |
| `IMMDevice` | `D666063F-1587-4E43-81F1-B948E807363F` | 读取端点 ID/状态、打开属性表、`Activate` 激活音量/电平/会话接口 |
| `IMMNotificationClient` | `7991EEC9-7E89-4D85-8390-6C703CEC60C0` | 监听默认设备变更、热插拔与启用/禁用状态变更 |
| `IAudioEndpointVolume` | `5CDF2C82-841E-4546-9722-0CF74078229A` | `SetMute` / `GetMute` 与注册/注销 `IAudioEndpointVolumeCallback`（完整 18 个 vtable 槽位） |
| `IAudioEndpointVolumeCallback` | `657804FA-D6AD-4496-8A60-352752AF4F89` | 监听外部对受控端点静音状态的修改 |
| `IAudioMeterInformation` | `C02216F6-8C67-4B5B-9D00-D008E73E0064` | 采样受控端点实时峰值电平（全麦模式下取最大 Peak） |
| `IPropertyStore` | `886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99` | 读取 `PKEY_Device_FriendlyName`（`{a45c254e-df1c-4efd-8020-67d146a850e0}`, pid 14），读取后 `finally` 必调 `ole32.dll!PropVariantClear` |
| `IAudioSessionManager2` / `Enumerator` / `Control(2)` | `77AA99A0-...` / `E2F5BB11-...` / `F4B1A599-...` / `BFB7FF88-...` | 只读枚举 `AudioSessionStateActive` 录音会话并解析对应进程名，用于 UI 实时提示 |

#### 为什么采用「全活动端点纯 `SetMute`」而不是「拉低音量标量」
1. **解决多麦克风分流**：浏览器（Chrome / Edge）和部分通信软件会依据自身设备偏好列表选择非默认录音端点（如笔记本内置麦克风阵列），忽略 Windows 的默认录音设备设置。在 `AllActiveMicrophones` 模式下，音频线程启动及设备变更时一次性预缓存所有 `DEVICE_STATE_ACTIVE` 的 `eCapture` 端点；按键按放时循环对全部受控端点调用 `SetMute`，无需重复枚举设备，实测 5 个端点整批切换均值仅 **~1.3 ms**。
2. **避免音量标量陷阱**：实测部分 USB 耳机麦克风驱动的硬件音量范围极窄（例如 `[-0.176 dB, 0.000 dB]`），将 `SetMasterVolumeLevelScalar` 置为 `0.0f` 几乎没有任何衰减，仍会全量透传声音；在宽范围麦克风上归零音量标量也会破坏用户原有的增益配置或与 WebRTC AGC 冲突。因此 `MicrophoneService.cs` 全程禁止调用 `SetMasterVolumeLevelScalar`，只操作 `SetMute`。
3. **仅默认设备模式同样覆盖三角色**：当用户切换为 `DefaultDeviceOnly` 时，程序收集 `eConsole`、`eMultimedia`、`eCommunications` 三个角色对应的默认端点并按 ID 去重，一并解决「默认设备」与「默认通信设备」分离的问题。

#### 专用 MTA 音频线程、防死锁与竞态加固
- **单线程拥有 COM 对象**：全部 Core Audio COM 指针均在名为 `PushToTalk-AudioWorker` 的 `ThreadPriority.AboveNormal`、`ApartmentState.MTA` 线程内创建、调用和释放（`Marshal.ReleaseComObject`），彻底规避跨单元封送开销与并发释放崩溃。
- **状态合并队列**：外部（钩子线程）调用 `RequestMute(bool muted, long requestTimestampTicks)` 时仅在极短锁内更新 `_desiredMuted`、`_desiredRequestTicks`、`_mutePending` 并触发 `_wakeEvent.Set()`。高频连按 20+ 次时，工作线程始终按最新目标态收敛，绝不积压过时指令或发生状态翻转错乱。
- **防死锁回调**：`IMMNotificationClient` 回调（运行在 AudioSrv RPC 线程）与 `IAudioEndpointVolumeCallback.OnNotify` 回调内均**不执行任何 COM 调用**，只读 `AUDIO_VOLUME_NOTIFICATION_DATA` 结构体头并置标志唤醒工作线程。
- **设备切换非阻塞落地复核（`+120 / +300 / +600 ms`）**：实测发现部分软件静音端点（无硬件 `KSNODETYPE_MUTE` 节点）在系统切回默认设备约 30 ms 后会被 Windows AudioSrv 静默复位回 `Muted=False`。工作线程利用 `_wakeEvent.WaitOne(timeoutMs)`（绝不 `Thread.Sleep`）在切设备后的 `+120 ms`、`+300 ms`、`+600 ms` 复核最新期望态，既不阻塞用户按键唤醒，又能稳稳压住驱动延迟复位。
- **外部反静音限频纠偏**：每次本程序调用 `SetMute` 均传入实例专属非空 `Guid _appEventContext`。`OnNotify` 收到外部事件（`guidEventContext != _appEventContext`）且发现 `bMuted != _desiredMuted` 时唤醒工作线程纠偏；通过 2 秒滑动窗口最多纠偏 5 次的限频器（`ExternalCorrectionWindowMs = 2000`, `MaxExternalCorrectionsPerWindow = 5`），防止异常第三方驱动导致无限循环。
- **安全退出与范围切换还原**：当端点离开受控集合（切默认设备、由全麦切回单麦）、关闭总开关或 `Shutdown()` 时，先对离开集合/全部受控端点执行 `SetMute(false)` 恢复未静音，再依次注销 `UnregisterControlChangeNotify`、`UnregisterEndpointNotificationCallback` 并释放 COM 对象。

---

### 2.2 低级全局键鼠钩子与状态机

#### 低级钩子（`src/Input/GlobalInputHook.cs`）
- **钩子类型**：通过 `user32.dll!SetWindowsHookEx` 在 WinForms UI 消息泵线程安装 `WH_KEYBOARD_LL (13)` 与 `WH_MOUSE_LL (14)`。两个回调委托保存为实例 `readonly` 字段，防止被 .NET GC 回收触发 `CallbackOnCollectedDelegate` 崩溃。
- **事件解析**：
  - 鼠标：`WM_XBUTTONDOWN (0x020B)` / `WM_XBUTTONUP (0x020C)` 解析 `MSLLHOOKSTRUCT.mouseData` 高 16 位（`1 = XButton1 / Mouse4`，`2 = XButton2 / Mouse5`）；`WM_MBUTTONDOWN (0x0207)` / `WM_MBUTTONUP (0x0208)` 映射为中键（Code = `3`）。显式禁止绑定鼠标左键和右键。
  - 键盘：`WM_KEYDOWN (0x0100)`、`WM_SYSKEYDOWN (0x0104)`、`WM_KEYUP (0x0101)`、`WM_SYSKEYUP (0x0105)`，读取 `KBDLLHOOKSTRUCT.vkCode` 并区分左右修饰键。
  - 不过滤 `LLKHF_INJECTED` / `LLMHF_INJECTED`，保证游戏鼠标驱动宏重映射与自动化测试工具的输入事件均可正常触发。
- **成对吞键防孤儿 Up**：仅当总开关开启且勾选 `InterceptOriginalKey` 时，对匹配的按下事件返回 `(IntPtr)1` 并记录 `_swallowedKeyDown` + 键码；即使按住中途关闭总开关或更换绑定键，仍精确吞掉与那次已吞 Down 配对的 Up 事件，避免目标窗口收到孤儿按键事件。
- **异步按键捕获**：调用 `BeginCapture()` 后，下一次支持的键鼠按下会吞掉该次 Down/Up 配对（按 `Esc` 取消捕获），退出捕获态，并通过 `ThreadPool.QueueUserWorkItem` 异步触发 `KeyCaptured` 事件，绝不在钩子线程直接碰 UI。

#### 状态机（`src/Core/PushToTalkController.cs`）
- **键盘长按自动重复抑制**：维护 `_isBindingHeld` 布尔标志，已按下期间重复到达的 `WM_KEYDOWN` 直接忽略，保证按住说话模式不重复发音频请求、按一下切换模式绝不会因长按而反复翻转。
- **模式与绑定热切换**：切换工作模式或更换绑定键时立即复位 `_isBindingHeld = false`，若总开关开启则安全回归 `Muted` 状态，杜绝卡在开麦态的边界缺陷。
- **幂等 `Shutdown()`**：先卸载并释放全局钩子（阻止清理期再有输入进入），再同步 `RestoreUnmutedSync(1500)` 恢复全部受控麦克风未静音，最后持久化配置并释放服务。

---

### 2.3 配置存储与开机自启

#### 配置持久化（`src/Config/ConfigStore.cs`）
- **存储路径策略**：
  1. 若通过 `--config=<路径>` 指定，则严格使用自定义路径；
  2. 否则探测 `AppDomain.CurrentDomain.BaseDirectory`（即 `.exe` 同目录）是否可写（创建并立即删除临时探针文件），可写则存为同目录 `config.json`（绿色便携）；
  3. 若程序放在只读目录（如 `Program Files`），自动回退到 `%APPDATA%\PushToTalk-Mic\config.json`（保存期遇 `UnauthorizedAccessException` / `IOException` 亦自动回退）。
- **原子写入**：先用 `JsonReaderWriterFactory.CreateJsonWriter` + `DataContractJsonSerializer` 写入 UTF-8 缩进 JSON 到 `config.json.tmp` 并 `Flush(true)` 刷盘，再调用 `File.Replace` 原子替换目标文件，防止断电或异常退出留下半截损坏文件。
- **向前兼容与容错**：JSON 损坏或文件缺失时静默回退 `AppConfig.CreateDefault()`；枚举 `MicControlScope.AllActiveMicrophones = 0` 使 `v1.0.0` 升级读取旧版缺失该字段的 `config.json` 时自动默认启用全活动麦克风静音。

配置 JSON Schema 示例：
```json
{
  "AutoStart": false,
  "Binding": {
    "Code": 1,
    "DisplayName": "鼠标侧键 1 (Mouse4)",
    "Kind": 0
  },
  "ControlScope": 0,
  "InterceptOriginalKey": false,
  "MasterEnabled": true,
  "Mode": 0,
  "OverlayCorner": 0,
  "ShowOverlay": false
}
```

#### 开机自启（`src/Config/StartupShortcutManager.cs`）
- 全程**零注册表访问**（不触碰 `HKCU\Software\Microsoft\Windows\CurrentVersion\Run`）。
- 通过 COM `ShellLinkCoClass` (`00021401-0000-0000-C000-000000000046`) + `IShellLinkW` (`000214F9-0000-0000-C000-000000000046`) + `IPersistFile`，在 `Environment.SpecialFolder.Startup` 下创建/删除 `PushToTalk-Mic.lnk`，固定传入 `--minimized` 启动参数并设置工作目录与图标来源。

---

## 3. 构建、校验与发布流程

### 3.1 本地源码构建
在项目根目录执行：
```powershell
.\build.ps1
```
`build.ps1` 自动定位 `C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe`（兜底 32 位路径），以以下关键选项将 `src/` 下全部 `.cs` 文件编为根目录单文件 `PushToTalk-Mic.exe`：
- `/target:winexe /optimize+ /platform:anycpu`
- `/warn:4 /warnaserror+`（零警告门槛）
- `/codepage:65001 /utf8output`（防止非 UTF-8 系统代码页中文乱码）
- `/win32manifest:app.manifest`（嵌入 `asInvoker` 与 `PerMonitorV2` 清单）

### 3.2 静态合规检查
```powershell
.\tests\static_check.ps1
```
自动检查全部 19 项工程红线：零注册表 API 引用、`IShellLinkW` 启动文件夹快捷方式、`PropVariantClear` 与 COM 回调注销完整性、`MicrophoneService.cs` 零 `SetMasterVolumeLevelScalar` 调用、钩子无文件 IO/阻塞、`DestroyIcon` 防泄漏、悬浮窗鼠标穿透/不抢焦点属性、`BeginInvoke` 与 `SessionEnding`、`app.manifest` 与 PE 版本一致性，以及 `/warn:4 /warnaserror` 严格编译校验。

### 3.3 发版步骤（Version Bump & GitHub Release）
1. **同步递增版本号**：
   - `src/AssemblyInfo.cs`：`AssemblyVersion`、`AssemblyFileVersion`、`AssemblyInformationalVersion`；
   - `app.manifest`：`<assemblyIdentity version="..." />`；
   - `src/UI/SettingsForm.cs` 与 `src/UI/TrayApplicationContext.cs` 中的界面版本显示常量；
   - `USAGE.md`、`README.md` 与本文档版本历史。
2. **重新编译与核验**：
   ```powershell
   .\build.ps1
   .\tests\static_check.ps1
   (Get-Item .\PushToTalk-Mic.exe).VersionInfo | Select-Object FileVersion, ProductVersion
   (Get-FileHash .\PushToTalk-Mic.exe -Algorithm SHA256).Hash
   ```
3. **提交源码与打标签（`.exe` 不进源码树）**：
   ```powershell
   git status                  # 确认 PushToTalk-Mic.exe 与 config.json 未被跟踪
   git add -A
   git commit -m "release: vX.Y.Z ..."
   git tag -a vX.Y.Z -m "PushToTalk-Mic vX.Y.Z"
   git push origin main --tags
   ```
4. **创建 GitHub Release 并上传 `PushToTalk-Mic.exe` 附件**（在 Release 说明中写清变更内容、修复点及 EXE 的 SHA-256 校验值）。

---

## 4. 版本历史

### `v1.0.1`（2026-12-08）
- **核心修复：彻底解决 Chrome / Muse 网页语音「界面显示静音但对方仍听见声音」问题**
  - **根因**：多麦克风环境下，Chrome 依据自身 `media.audio_input.user_preference_ranking` 选中了非系统默认的副麦（如笔记本内置麦克风阵列），而 `v1.0.0` 仅静音单个 `eConsole` 系统默认录音端点，导致走系统默认麦的软件（如微信）有效而 Chrome WebRTC 全程漏音。同时实测证实部分 USB 耳机驱动的音量标量范围极窄（`[-0.176, 0] dB`），拉低音量标量无效且污染增益。
  - **修复**：
    - 默认控制范围升级为 **同步硬静音全部活动录音端点（`AllActiveMicrophones`）**，整批切换延迟 ~1.3 ms，零修改音量标量；同时保留在设置与托盘菜单切回「仅默认麦克风（覆盖 `eConsole / eMultimedia / eCommunications` 三角色）」的能力，旧版 `config.json` 升级自动默认生效全麦模式。
    - 新增 `IAudioEndpointVolumeCallback` 外部反静音监听与限频自动纠偏（2 秒窗 ≤5 次防震荡，实测纠偏约 1–2 ms）。
    - 新增 `IAudioSessionManager2` 只读监测，设置窗口顶部实时展示当前正在录音的设备与进程（如 `麦克风阵列 (Senary Audio) [chrome]`）。
    - 新增 `src/AssemblyInfo.cs`，将 PE 文件版本与 `app.manifest` 统一递增至 `1.0.1.0`，界面与文档同步更新至 `v1.0.1`。
  - **实测对比**：WASAPI 共享模式（标准与 RAW）及 WinMM 静音态 RMS 均降至 `0.000000`；真实 Chrome WebRTC 复现场景下 `rtcAudioLevel` 由 `0.0105~0.0503` 降至 `0.000000` 并触发 `track.onmute`，按住 Mouse4 即时恢复收音（延迟 ~1.3 ms），正常退出全部 5 麦恢复未静音且音量标量分毫不差。

### `v1.0.0`（2026-12-08）
- **首个完整版本**：
  - 纯 Core Audio COM 实现系统默认录音设备静音切换，专用 MTA 高优先级音频线程与状态合并队列（含切设备 `+120/300/600 ms` 无阻塞落地复核，解决软件静音端点被 Windows AudioSrv 延迟复位竞态）。
  - `WH_MOUSE_LL` / `WH_KEYBOARD_LL` 全局低级钩子，支持 Mouse4/Mouse5/中键及任意键盘键捕获、按住说话与按一下切换双模式、长按防重入与可选原功能成对拦截。
  - 纯 GDI+ 动态三态托盘图标、高 DPI 设置窗口、鼠标穿透不抢焦点角落悬浮指示、本地原子 JSON 持久化与零注册表启动文件夹 `.lnk` 开机自启。
