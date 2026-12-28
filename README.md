# MiuMIusc Box

[English](README.en.md) · **简体中文** · [繁體中文](README.zh-Hant.md)

Windows 上的 MIDI 编曲与演奏工具，附有实时绘制的 3D 舞台。导入乐谱，为每条音轨选择乐器，在钢琴卷帘里编辑音符，再打开舞台看它演出。

![编曲界面](docs/arrange.png)

## 下载

在 [Releases](../../releases/latest) 页面下载 `MusicBox.exe`，双击运行。需要 64 位 Windows 10 或 11（在 Windows 11 上测试），以及 [.NET 10 桌面运行时](https://dotnet.microsoft.com/download/dotnet/10.0)。

第一次运行时，Windows 可能会显示“Windows 已保护你的电脑”。原因是程序没有代码签名，下载的人也还不多，并不是查出了病毒。点“更多信息”，再点“仍要运行”。想先核对文件，可以对照下载页上的 SHA-256，也可以用源码自己编译。

## 舞台

按 `F11` 进入舞台，按 `M` 切换四种场景。画面由显卡实时绘制，光只来自正在演奏的声部。深色外观是夜晚，浅色是清晨。

音符盒、Fumo 和管弦舞台按声音的左右位置安排表演者。实时渲染时，如果乐谱让声音从左移到右，表演者也会跟着移动。静音和独奏不会打乱站位。钢琴舞台仍按音高排列。

| 音符盒 | Fumo |
| --- | --- |
| ![音符盒舞台](docs/stage-blocks.jpg) | ![Fumo 舞台](docs/stage-fumo.jpg) |
| **管弦** | **钢琴** |
| ![管弦舞台](docs/stage-orchestra.png) | ![钢琴舞台](docs/stage-piano.jpg) |

[下载版](https://github.com/Elephant-PP/MiuMIusc-Box/releases/latest)已内置 22 张 Fumo 玩偶图片。按 `F11` 进入舞台，再按 `M` 切换到 Fumo，无需另装图片。

## 功能

- **编曲**：多轨总览与钢琴卷帘。播放时也能增删音符、静音、独奏和换音色，声音不中断。
- **音色**：点右上角文件夹图标，进入「音源」，可以选择任意 SoundFont 音源库。内置音色由物理建模演奏，包含西洋管弦、国风民乐和世界民族乐器。
- **演奏**：按乐谱执行音量、表情、声像、弯音、踏板、混响、合唱和中途换音色。
- **混音**：48 kHz 浮点合成，带音乐厅混响。不同乐曲自动调到相近的响度，峰值不超过 −1 dB。
- **格式**：打开 MIDI、NBS、MusicXML、ABC 和文字简谱。导出 MIDI、NBS、MusicXML 和 48 kHz 24 位 WAV。

![钢琴卷帘](docs/roll.png)

### 让声音更好听

内置音色不含录音。想要真实乐器的声音，请准备一个 SoundFont（`.sf2`）。推荐免费的 [GeneralUser GS](https://github.com/mrbumpy409/GeneralUser-GS)，下载后在「音源 → 选择 SoundFont…」中载入，程序会记住选择。

## 快捷键

按 `F1` 打开[快捷键指南](docs/shortcut-guide.png)，按播放、工程、音符编辑等用途查找按键。菜单和悬停提示也会显示对应的按键图标。

| 键 | 作用 |
| --- | --- |
| `空格` | 播放或暂停 |
| `E` | 切换编曲和卷帘 |
| `F11` | 进入舞台 |
| `Ctrl+O` / `Ctrl+S` | 打开 / 保存 |
| `Ctrl+Z` / `Ctrl+Y` | 撤销 / 重做 |
| `Q` | 量化到网格 |
| `↑` `↓` / `←` `→` | 移调 / 移动所选音符 |
| `F3` | 显示或隐藏性能监视器 |
| `F1` | 全部快捷键 |
| 舞台内 `M` / `V` / `F` / `Esc` | 切换场景 / 配器 / 音符流 / 退出 |

## 性能监视器与崩溃日志

在主窗口或舞台按 `F3` 查看性能。面板先打开，硬件读数随后显示。播放时才会显示帧率。

程序意外退出后，可在 `%LOCALAPPDATA%\MusicBoxNext\crashes` 查找日志。程序只在本机保留最近 20 份，不会自动上传。日志可能包含文件名、路径和最近 40 步操作。分享前请检查并删除私人信息。

## 从源码编译

安装 [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)，然后运行：

```bat
native\build.cmd
```

得到单文件程序 `native\MusicBox.exe`。代码结构见 [ARCHITECTURE.md](musicbox-next/ARCHITECTURE.md)。

每一层都有控制台测试程序，用 `dotnet run` 直接运行，例如：

```bat
dotnet run -c Release --project musicbox-next\MusicBox.Audio.Tests
```

## 可选素材

Fumo 图片仅内置在发布的 `MusicBox.exe` 中。自行编译时，可在编译前将透明 PNG 放入 `native/fumo/`，也可在编译后放入程序旁的 `fumo/` 文件夹。文件名按[角色 ID](musicbox-next/MusicBox.App/FumoArt.cs) 命名，例如 `reimu.png`。缺少图片的角色会显示为自绘人偶。

以下两类素材可由程序从本机读取。

| 素材 | 放在哪里 | 没有时 |
| --- | --- | --- |
| Minecraft 方块材质 | 安装过游戏即可，程序从本机读取，不会复制 | 自绘的方块 |
| 音符盒录音（16 位单声道 WAV，如 `harp.wav`） | 程序旁边的 `sounds` 文件夹 | 音源库或物理建模 |

## 贡献者

- [Elephant-PP](https://github.com/Elephant-PP)：项目发起与维护
- [ChatGPT](https://chatgpt.com)、[Claude](https://claude.com/claude-code)、[DeepSeek](https://www.deepseek.com)、[Gemini](https://gemini.google.com)：参与开发的 AI 助手

## 致谢

- 界面字体 MusicBox Rounded 与 MusicBox Latin 取自 [Resource Han Rounded](https://github.com/CyanoHao/Resource-Han-Rounded)，使用 [SIL OFL 1.1](musicbox-next/MusicBox.App/ThirdParty/ResourceHanRounded.OFL.txt) 许可。
- 玻璃折射参考了 [liquid-glass](https://github.com/bilalgursen/liquid-glass)，见其 [MIT 许可证](musicbox-next/MusicBox.App/ThirdParty/liquid-glass.LICENSE.txt)。
- 角色出自[东方 Project](https://www16.big.or.jp/~zun/)，版权归上海爱丽丝幻乐团。本项目是爱好者作品，与原作者无关。
- Fumo 玩偶是 [Gift](https://www.gift-gift.jp/) 的产品，下载版和截图中的玩偶照片版权归各自权利人。
- Minecraft 是 Mojang Studios 的商标，Roland 与 Yamaha 是各自公司的商标。本项目与这些公司无关。
