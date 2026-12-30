# 眼睛疲劳提醒助手（Eye Fatigue Reminder）

中文 | [English](README_EN.md)

一只透明置顶的桌面“小眼睛”：每 1–3 秒缓慢眨一次眼，用余光提醒你跟着眨眼；同时用固定的 40 分钟倒计时，逐步表现出从轻微疲劳到极限疲惫的状态，并在适合的时候引导你休息 5 分钟。纯本地运行，不联网、无第三方依赖。

![各状态效果预览](docs/preview.png)

## 功能特点

- **跟着眨眼**：眼睛每 1–3 秒缓慢眨一次，透明、无边框、始终置顶，放在屏幕角落用余光就能看到。
- **固定 40 分钟倒计时**：不检测鼠标键盘，也不会因为你停手思考几秒就误判成休息；只要不暂停，计时按真实时间稳定推进。
- **递进的疲劳表现**：
  - **0–30 分钟**：每 5 分钟加重一级——整只小球逐渐压扁下沉、歪头、上眼皮斜垂、眼白发灰、眼角出现细淡血丝、眼袋和黑眼圈加深、眼神光变暗，眨眼也慢慢变沉。
  - **30 分钟**：非常疲惫，眼皮发沉、强忍酸痛，开始不停眨眼；眼睛旁出现「开始休息」按钮。不休息的话，倒计时会继续走向 35 / 40 分钟。
  - **35 分钟**：眼眶里饱含泪水，眼球控制不住地发抖，眼皮也跟着轻轻打颤。
  - **40 分钟（极限）**：整只眼睛瘫软趴在地上，两道泪痕和泪滴止不住地流，身下积起一小滩水，抽泣似地急促眨眼。
- **5 分钟休息恢复**：点「开始休息」后，上方出现横向恢复条（血条），外圈恢复环同步填充；眼睛也会随休息进度慢慢收住眼泪、从地上起身、消肿、变精神。恢复条走满后点「休息好了」，疲劳清零并开始下一轮 40 分钟。
- **随机小动作**：平时会随机左右晃动、歪头，瞳孔偶尔东张西望，每隔 3–5 分钟来一次“史莱姆”式大动作（蓄力挤压、拉长滑行、果冻回弹）；越疲劳动作越慢越沉，30 分钟后自动停下这些玩耍动作。
- **低打扰、轻量**：窗口不抢焦点，不影响在其他程序里打字或拖动文件；静置时几乎不重绘，CPU 占用接近 0，非动画时段定时器自动降频。

## 快速使用

1. 前往 [Releases](https://github.com/Sifu1982ADS/eye-fatigue-reminder/releases/latest) 下载 `EyeFatigueReminder.exe`，双击运行（Windows 10/11，系统自带 .NET Framework 4.x，无需安装）。
2. **换位置**：按住鼠标左键拖动，松手后自动记住位置，保存到同目录的 `EyeFatigueReminder.ini`。
3. **右键菜单**：
   - 顶部状态栏：显示距休息提醒还剩多久、已工作时间、是否到 40 分钟极限、休息剩余时间等。
   - 暂停眨眼提醒 / 继续眨眼提醒（暂停时眼睛闭合并变灰，倒计时一起冻结）。
   - 现在休息 / 开始休息 / 休息好了（随当前阶段自动变化，也可点击眼睛旁的小按钮）。
   - 大小：小（84）/ 中（112，默认）/ 大（144）。
   - 开机自动启动（勾选后随 Windows 登录自动运行）。
   - 退出。
4. 只允许运行一个实例，重复双击不会出现第二只眼睛。

> 小提示：程序没有做代码签名，Windows 首次运行可能弹出 SmartScreen 提示；如果是从本仓库获取并信任源码，可选择“更多信息 → 仍要运行”，也可以按下方说明自行编译。

## 隐私说明

- 不联网、不上传任何数据。
- 不读取摄像头、麦克风，不监听或记录鼠标、键盘输入内容。
- 只在本地保存两类设置：同目录的 `EyeFatigueReminder.ini`（位置与大小），以及你主动勾选“开机自动启动”时写入的 Windows 当前用户启动项。

## 从源码编译

```powershell
powershell -ExecutionPolicy Bypass -File .\build.ps1
```

脚本使用 Windows 自带的 .NET Framework 4.x `csc.exe`，不需要安装 Visual Studio 或 .NET SDK；会生成 `EyeFatigueReminder.exe`、程序图标和 `docs/preview.png` 预览图。

隐藏测试参数：设置环境变量 `EYE_FATIGUE_REMINDER_TIME_SCALE=120` 后启动，可把 40 分钟压缩为 20 秒、休息 5 分钟压缩为 2.5 秒，快速演示完整流程（正常使用不要设置）。

## 文件说明

| 文件 | 说明 |
|---|---|
| `EyeFatigueReminder.cs` | 完整 C# 源码（WinForms + GDI+ 分层窗口，无第三方依赖） |
| `build.ps1` | 一键重新编译脚本，并生成图标与预览图 |
| `docs/preview.png` | 各状态效果预览图（由程序自身生成） |
| `README.md` / `README_EN.md` | 中文 / 英文说明 |
| `LICENSE` | MIT License |

Windows 成品程序 `EyeFatigueReminder.exe` 通过 [Releases](https://github.com/Sifu1982ADS/eye-fatigue-reminder/releases/latest) 提供下载，不直接放在源码目录中。

运行时会在 exe 同目录生成 `EyeFatigueReminder.ini`，保存窗口位置与大小；删除该文件即可恢复默认位置和大小。

## 参考与致谢

本项目的界面、动画和交互为独立实现的 C# WinForms 程序，设计阶段仅参考了以下开源项目的**思路与交互方式**，未复制其源代码：

| 参考项目 | 仓库 | 参考内容 |
|---|---|---|
| augenblick | [x71c9/augenblick](https://github.com/x71c9/augenblick) | 用“上下眼皮合拢”表现眨眼，以及缓入缓出的眨眼节奏 |
| mimo（发布名 `mimo-pet`） | [thaleoo/mimo](https://github.com/thaleoo/mimo) | 纯眼睛桌宠的东张西望、发呆犯困、随机小动作与灵动感 |
| Screen Fatigue Mirror（Fatigue Mirror） | [calebandcode/screen-fatigue-mirror](https://github.com/calebandcode/screen-fatigue-mirror) | 用连续疲劳状态驱动角色表情逐步变蔫 |
| BlinkGuard | [xpogx-org/BlinkGuard](https://github.com/xpogx-org/BlinkGuard) | 休息提醒提供可点击按钮，而不是强制打断 |
| Desk Health Web | [VeniVeci/desk-health-web](https://github.com/VeniVeci/desk-health-web) | 休息流程中的用户自主选择与确认完成 |

本项目与上述项目作者无关联，也未获得其背书。感谢这些项目提供的设计灵感。

## 免责声明

本工具仅用于提醒用眼休息，不构成医疗建议，也不能替代专业诊疗。如出现持续眼痛、视力变化等不适，请及时就医。

## License

本项目基于 [MIT License](LICENSE) 开源。