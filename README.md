# 按键麦克风（PushToTalk-Mic）

> **当前版本：`v1.0.1`** · [快速使用说明 (USAGE.md)](USAGE.md) · [开发者文档 (docs/DEVELOPMENT.md)](docs/DEVELOPMENT.md) · [发布版本与下载 (Releases)](https://github.com/Dva-NO1/PushToTalk-Mic/releases) · [MIT License](LICENSE)

**PushToTalk-Mic** 是一款面向 Windows 10 / 11 的轻量级系统级「按键说话（Push-to-Talk）」托盘小工具。它在 Windows Core Audio 音频端点层直接控制系统麦克风静音状态——**默认把麦克风硬静音，按住指定按键才解除静音出声，松开立刻恢复静音**（整批切换延迟约 1~2 ms）。

单文件绿色运行（约 98 KB），零第三方依赖、不装系统服务、不写注册表；任务管理器实测 **待机 CPU 0%、内存约 22 MB**，放托盘常驻后台完全无感。

---

## 解决什么痛点

写这个小工具，纯粹是因为平时开麦踩过太多实在忍不了的坑：

1. **语音软件各管各的，切来切去烦死人**：Discord 设一套按键说话、游戏里又是一套、会议软件再一套，偏偏像网页 AI 语音通话、微信语音这类软件压根就没有按键说话功能。开个电脑聊个天，还要满世界找开关、记不同软件的热键，实在折腾。
2. **开自由麦太容易社死**：宿舍或者办公室里一开自由麦，敲键盘的啪啪声、风扇和环境杂音、室友/同事在旁边聊的天，全会被一字不落播出去——轻则吵到对面、让 AI 语音误以为你在说话，重则直接现场社死。
3. **麦克风常开心里没底**：麦一直亮着总让人没有安全感，干点啥、自言自语一句都要提心吊胆，生怕哪点不该播出去的声音被收进去了。
4. **最坑的「假静音」——软件自己挑副麦，背着你漏音**（亲身踩过的大坑）：
   以为装个静音工具把 Windows「默认麦克风」一关就万事大吉了？实际踩下来根本不是这样——我明明把系统默认录音设备设成了耳麦，结果 **Chrome 自己挑了笔记本自带的 Senary 副麦**。普通只静音默认麦克风的工具，界面图标看着明明已经静音了、微信里也确实没声，结果 Chrome 里的语音通话一直在背后疯狂漏音！这也是 `v1.0.1` 改成**同步硬静音全部活动录音端点**要彻底根治的问题。
5. **我真正想要的效果其实特别简单**：就一个全局按键，管住电脑上所有软件——平时默认静音、按住才说话、松开立刻断。Discord、游戏、会议软件、网页语音全都直接开自由麦就行，由 PushToTalk-Mic 在系统音频层统一把关，不用再挨个软件折腾。

> 常驻成本也压得很低：任务管理器实测 **待机 CPU 0%、内存约 22 MB**，打开往系统托盘一丢就不用管它了。

---

## 核心机制：为什么能彻底解决浏览器 / Muse 漏音（v1.0.1 关键修复）

在真实多麦克风环境（例如同时连着 USB 耳麦和笔记本自带麦克风阵列）中，旧版 `v1.0.0` 仅静音 Windows「默认录音设备（`eConsole`）」，实测就复现了上面第 4 条的坑——「微信语音静音有效，但 Chrome / Muse 网页语音照样漏音」：

- **定位到的真实根因**：Chrome 等浏览器会按照自身的 `media.audio_input.user_preference_ranking` 挑选麦克风，**忽略 Windows 系统的默认录音设备设置**。例如系统默认麦已设为外接耳麦，Chrome 实际打开的却是笔记本内置麦克风阵列；若工具只静音系统默认端点，副麦仍会全程直通收音。
- **`v1.0.1` 的彻底修法**：
  1. **默认同步硬静音全部活动录音端点（`AllActiveMicrophones`）**：通过 `IMMDeviceEnumerator.EnumAudioEndpoints(eCapture, DEVICE_STATE_ACTIVE)` 预缓存本机所有活动麦克风，在按键按放时统一调用 `IAudioEndpointVolume.SetMute` 同步开关（实测 5 个活动端点整批切换均值仅 **~1.3 ms**）。无论 Chrome / Muse / Discord / OBS 选中哪一支麦，均受统一把关；若需要，也可在设置或托盘菜单随时切回「仅控制系统默认麦克风（覆盖 `eConsole / eMultimedia / eCommunications` 三角色）」。
  2. **绝不修改麦克风音量标量**：实测部分 USB 耳机驱动的硬件音量范围极窄（如 `[-0.176, 0] dB`），拉低音量标量既无法真正静音又会破坏用户原始增益设置；本工具全程仅操作纯端点 `SetMute`，不触碰任何端点的音量百分比。
  3. **外部反静音自动纠偏**：对受控端点注册 `IAudioEndpointVolumeCallback`（带程序专属 `EventContext` 区分自身与外部事件），静音态下若有外部软件尝试强行取消静音，后台线程会在约 1–2 ms 内自动纠偏回静音（带防震荡限频保护）。
  4. **实时录音来源可视化**：设置窗口通过 `IAudioSessionManager2` 只读展示当前正在录音的实际设备与进程名（例如 `当前正在录音：麦克风阵列 (Senary Audio) [chrome]`），一眼看清每个软件究竟占用了哪支麦。

```mermaid
flowchart LR
    KEY["全局低级钩子\nWH_MOUSE_LL / WH_KEYBOARD_LL\n(零 IO / 零 UI 阻塞)"]
    CTRL["PushToTalkController\n按住说话 / 按一下切换\n防长按重复 / 成对吞键"]
    WORKER["高优先级 MTA 音频线程\n状态合并队列\n+ 外部反静音纠偏"]
    EP["全部活动 eCapture 端点\nIAudioEndpointVolume.SetMute\n(零音量标量修改 / ~1.3 ms)"]
    APPS["所有语音软件\nMuse(Chrome) / Discord / 微信 / 会议\n全部设为自由麦即可"]

    KEY --> CTRL --> WORKER --> EP --> APPS
```

---

## 功能清单

- **系统级硬静音控制**：直调 Windows Core Audio `IAudioEndpointVolume.SetMute`，切换延迟约 1–2 ms（远低于 50 ms 目标），零音量污染。
- **全活动麦克风同步控制（默认）**：一键防住浏览器/语音软件自选非默认副麦造成的漏音；支持随时切回「仅默认麦克风」，切回或退出时自动恢复副麦未静音。
- **自定义按键捕获**：支持鼠标侧键 1（Mouse4，默认）、鼠标侧键 2（Mouse5）、鼠标中键及任意键盘按键（区分左/右 Ctrl、Shift、Alt 与 F1~F24，自动屏蔽左/右键防误锁）；点击捕获框直接按键绑定，无需手填键码。
- **双工作模式**：
  - **按住说话（默认）**：Discord 风格，按住开麦，松开立即静音；
  - **按一下切换**：按一下开麦、再按一下静音（自动过滤键盘长按重复，绝不误翻转）。
- **可选拦截原功能**：默认**不拦截**（保留鼠标侧键在浏览器中的前进/后退）；勾选后仅在总开关开启时成对吞掉绑定键的按下与松开事件。
- **清晰三态反馈**：
  - 系统托盘动态高分屏图标（红底斜杠 = 静音中 / 绿底声波 = 正在说话 / 灰底 = 已关闭）；
  - 可选屏幕角落小悬浮胶囊（默认关闭，支持四角定位、置顶、鼠标穿透、永不抢焦点）。
- **总开关与安全恢复**：关闭总开关、正常通过托盘退出或 Windows 关机/注销时，自动将全部受控麦克风恢复为未静音状态。
- **动态热插拔与设备跟随**：监听 Windows 音频设备插拔与默认设备切换，自动同步接管新设备、释放旧设备静音。
- **绿色常驻，零注册表**：单文件 `.exe`（约 98 KB），任务管理器实测待机 **CPU 0%、内存约 22 MB**，配置以 JSON 原子写入本地，开机自启通过用户启动文件夹 `.lnk` 快捷方式实现。

---

## 典型用法

推荐将所有常用语音软件的麦克风模式设为**自由麦（语音活动 / 始终开启）**，由 **PushToTalk-Mic** 在系统音频层统一做按键把关：

- **AI 语音通话（如 Muse / ChatGPT / Gemini 网页语音）**：网页端无需寻找或等待官方按键麦功能，直接开着通话，平时安静静音、想说时按住鼠标侧键即可。
- **Discord / KOOK / TeamSpeak / 游戏内置语音**：全部保持自由麦，省去在每个客户端分别设热键、分别记键位的麻烦。
- **微信语音 / 腾讯会议 / Zoom**：同样直接受控，室友突然说话或敲键盘时绝不漏音。

---

## 安装与使用方法

### 1. 下载与运行
1. 前往 [Releases](https://github.com/Dva-NO1/PushToTalk-Mic/releases) 下载最新版本的 **`PushToTalk-Mic.exe`**。
2. 将其放到任意常用文件夹，双击即可运行（无需安装，仅依赖 Windows 10 / 11 系统自带的 `.NET Framework 4.8`）。
3. 再次双击 `PushToTalk-Mic.exe` 会直接唤出已运行实例的设置窗口（单实例保护）。

可选命令行参数：
- `--open-settings`：启动后直接弹出设置窗口；
- `--minimized`：静默驻留托盘不弹气泡（开机自启默认使用）；
- `--config=<路径>`：指定自定义配置文件路径。

### 2. 按键绑定
1. 双击系统托盘图标（或右键菜单点击 **设置...**）打开设置窗口。
2. 点击 **「点击此处，然后按任意键或鼠标键完成绑定」**，待按钮高亮后直接按下目标键盘键或鼠标侧键/中键即可自动保存（按 `Esc` 取消）。
3. 如不希望鼠标侧键在浏览器中同时触发前进/后退，可勾选 **「拦截按键原功能」**（默认不勾选）。

### 3. 工作模式与总开关
- **工作模式**：在设置窗口或托盘右键菜单随时切换 **按住说话** / **按一下切换**。
- **控制范围**：默认勾选 **「控制全部活动麦克风」**；在设置窗口或托盘菜单取消勾选即可切换为仅控制系统默认麦克风（副麦会立即自动取消静音）。
- **总开关**：关闭总开关后，所有受控麦克风立即恢复未静音（自由麦）且不再拦截按键。
- **隐藏与退出**：点设置窗口右上角 `×` 仅隐藏到托盘继续运行；彻底退出请右键托盘图标选择 **「退出（恢复麦克风）」**。

### 4. 三态图标与悬浮指示含义

| 状态 | 托盘图标 | 悬浮胶囊指示 | 含义 |
| --- | --- | --- | --- |
| **静音中** | 红底麦克风 + 斜杠 | 红色圆点 `静音中` | 工具已开启，当前未开麦，受控麦克风处于静音状态 |
| **正在说话** | 绿底麦克风 + 声波 | 绿色圆点 `正在说话` | 工具已开启，当前正在开麦收音（麦克风已解除静音） |
| **已关闭** | 灰底麦克风 | 灰色圆点 `已关闭` | 总开关已关闭，麦克风已恢复正常自由麦状态 |

悬浮指示默认关闭，可在设置窗口或托盘菜单随时开关，并选择 `右下角` / `右上角` / `左上角` / `左下角`。

### 5. 开机自启与配置保存
- **配置文件位置**：默认保存于 `PushToTalk-Mic.exe` 同目录的 `config.json`（若所在目录只读，自动回退至 `%APPDATA%\PushToTalk-Mic\config.json`），采用临时文件原子替换写入防止损坏。
- **开机自启（默认关闭）**：勾选后仅在当前用户启动文件夹创建快捷方式 `%APPDATA%\Microsoft\Windows\Start Menu\Programs\Startup\PushToTalk-Mic.lnk`，取消勾选即删除，**不写任何注册表**。

更详细的操作指引请参阅 [USAGE.md](USAGE.md)。

---

## 项目构成

```text
PushToTalk-Mic/
├── app.manifest                        # 应用清单（v1.0.1.0、asInvoker、PerMonitorV2 高 DPI）
├── build.ps1                           # 一键构建脚本（调用系统内置 .NET Framework 4.8 csc.exe）
├── LICENSE                             # MIT 许可证
├── README.md                           # 本项目说明
├── USAGE.md                            # 简体中文使用说明与异常恢复指引
├── docs/
│   └── DEVELOPMENT.md                  # 架构、Core Audio / 钩子原理、发布流程与版本历史
├── src/
│   ├── AssemblyInfo.cs                 # 程序集元数据与版本号（1.0.1.0 / v1.0.1）
│   ├── Program.cs                      # 单实例互斥、广播唤醒、命令行参数与未捕获异常兜底
│   ├── Core/
│   │   ├── Contracts.cs                # 共享枚举、AppConfig 数据契约与 IMicrophoneService 接口
│   │   └── PushToTalkController.cs     # 核心状态机（按住/切换、长按防重入、延迟统计、生命周期）
│   ├── Audio/
│   │   ├── CoreAudioInterop.cs         # 纯 COM P/Invoke 声明（MMDevice / EndpointVolume / Session）
│   │   └── MicrophoneService.cs        # 高优先级 MTA 音频线程、全端点同步静音、热插拔与反静音纠偏
│   ├── Input/
│   │   ├── GlobalInputHook.cs          # WH_KEYBOARD_LL / WH_MOUSE_LL 低级钩子、捕获与成对吞键
│   │   └── KeyNameHelper.cs            # 鼠标/键盘 VK 码规范化与中文可读名称映射
│   ├── Config/
│   │   ├── ConfigStore.cs              # DataContractJsonSerializer 原子持久化与只读回退
│   │   └── StartupShortcutManager.cs   # 纯 COM IShellLinkW 用户启动文件夹 .lnk 管理
│   └── UI/
│       ├── TrayApplicationContext.cs   # 系统托盘、右键菜单、跨线程 BeginInvoke 与关机/退出清理
│       ├── TrayIconFactory.cs          # 纯 GDI+ 抗锯齿三态图标动态绘制与句柄释放
│       ├── SettingsForm.cs             # 高 DPI 卡片式设置窗口（按键捕获与活动录音监控）
│       └── StatusOverlayForm.cs        # UpdateLayeredWindow 鼠标穿透不抢焦点悬浮胶囊
└── tests/
    └── static_check.ps1                # 静态合规（零注册表/COM/钩子安全）与零警告编译自检脚本
```

---

## 从源码构建

本项目的核心设计目标之一是**在一台普通 Windows 10 / 11 机器上无需安装 Visual Studio、.NET SDK 或任何 NuGet 包即可直接编出单文件产物**：

```powershell
# 1. 克隆仓库
git clone https://github.com/Dva-NO1/PushToTalk-Mic.git
cd PushToTalk-Mic

# 2. 直接编译（调用系统内置 C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe）
.\build.ps1

# 3. 可选：运行静态合规与严格零警告检查
.\tests\static_check.ps1
```

构建成功后将在项目根目录生成单文件可执行程序 `PushToTalk-Mic.exe`（默认 `/warn:4 /warnaserror+` 零警告零错误）。

---

## 已知限制

与 [USAGE.md](USAGE.md) 保持完全一致：

1. **异常崩溃或被强杀后需手动恢复麦克风静音**：正常关闭总开关、通过托盘退出或系统关机/注销时均会自动恢复全部受控麦克风为未静音。若程序因极端崩溃或在任务管理器中被强行结束进程，受控麦克风可能保持静音状态。恢复方式：
   - **最快捷**：重新打开一次 `PushToTalk-Mic.exe`，再通过托盘右键菜单点击 **「退出（恢复麦克风）」** 即可一次性全部恢复；
   - **系统设置**：`Win + I` → 系统 → 声音 → 输入，或 `Win + R` 运行 `mmsys.cpl` → 录制 → 属性 → 级别，手动取消静音。
2. **Windows UIPI 管理员窗口前景隔离**：工具默认以普通用户权限（`asInvoker`）运行；当「以管理员身份运行」的游戏或系统工具处于前台焦点时，Windows 安全隔离会阻止普通权限低级钩子收到按键事件，此时右键 `PushToTalk-Mic.exe` 选择 **「以管理员身份运行」** 即可。
3. **部分虚拟声卡驱动忽略系统端点 Mute**：如 `CABLE Output (VB-Audio Virtual Cable)` 在驱动层不会按 Windows Core Audio 端点 Mute 标志截断虚拟回环音频流，此类虚拟声卡需在虚拟调音台或源软件侧单独静音。
4. **WASAPI 独占模式在纯软件静音端点上的限制**：日常语音软件（Chrome / Edge WebRTC、Muse、微信、Discord、会议软件、OBS 等）均工作在 WASAPI 共享模式，受本工具完全控制；少数专业 DAW 以 WASAPI 独占模式独占无硬件 `KSNODETYPE_MUTE` 节点的 USB 麦克风时，会绕过系统音频引擎软件静音层。

---

## 许可证

本项目基于 [MIT License](LICENSE) 开源。
