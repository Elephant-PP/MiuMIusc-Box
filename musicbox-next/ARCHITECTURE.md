# 架构与扩展点

> 主程序使用 `musicbox-next/` 下的 .NET 10 和 WPF 源码，`native/build.cmd` 发布到 `native/MusicBox.exe`。

## 分层

```
MusicBox.Core   工程模型（ProjectDocument / ProjectTrack / ProjectNote）、时间换算、旧格式读写
MusicBox.Midi   MIDI 解析与写出（tempo map、拍号、channels、SMPTE 归一与源信息保留）
MusicBox.Audio  音频引擎：SoundFont 与采样 + 物理建模 + 混音 + WASAPI + 离线导出 WAV
MusicBox.App    WPF 界面、音轨编曲、钢琴卷帘、全屏舞台
```

依赖方向单向：App → Audio/Midi/Core，Core 不依赖任何 UI 或音频类型。

## 视觉与交互

- `MainWindow.xaml` 和 `MainWindow.Arrangement.cs` 管理左右同步滚动、多轨与卷帘切换、播放控件和选项浮层。窗口使用 Windows 原生标题栏。
- `ScoreOverview.cs` 和 `TrackLaneView.cs` 共用乐谱的时间范围与横向留白。各音轨缓存归一化的音符几何，播放时只平移可见行的游标。
- `PianoRollView.cs` 缓存网格和静态音符图形，发声音符、编辑反馈和播放头各占一个图层。播放时只更新这些图层，编辑、选择或滚动才重画整张谱面。总览、音轨和卷帘的播放头按半个设备像素移动，由 `ScoreOverview.CursorStep` 取整。速度与拍号分别由 `ProjectTimingMap` 和 `MidiMeterMap` 查询。
- `App.xaml` 与 `WorkspaceStyles.xaml` 定义控件外观，`StudioType.cs` 定义全局字体：内嵌的 MusicBox Latin 排在首位并决定行高，中文由幼圆接手，后备为苹方和内嵌圆体。新建和导入时的轨色来自 `TrackPalette`，读取工程时保留已保存的配色。
- `StudioSymbols.cs` 是唯一的图标来源。`Symbol` 用于 WPF 控件，`Symbols.Draw` 供舞台直接绘制，`Tile` 是连续圆角的彩色底块。新图标加在 `Glyph` 枚举里，不要在 XAML 中另写 Path。
- `KeyCaps.cs` 把 `Ctrl+Z`、`↑ / ↓`、`Shift+滚轮` 这样的文字画成按键，菜单、悬停提示、`ShortcutGuide.cs`（F1）和舞台共用。菜单的快捷键写在 `AutomationProperties.AcceleratorKey`，悬停提示写成「撤销 (Ctrl+Z)」，会自动画成按键。新的键名要先加进 `KeyCaps.Read`，否则按普通文字显示。
- 每个窗口在构造时调用 `WindowChrome.ShowWhenDrawn`。它让系统先藏起窗口，另一条线程逐帧检查，第一帧画好后立刻显示，最多等 1.5 秒。新增窗口时也要调用，否则打开时会闪白。
- `Motion.cs` 是移动和淡入淡出的统一入口，弹簧以响应时间和阻尼描述，会接续当前速度，并遵循系统的减少动画设置。模板中的悬停高亮用 `Motion.Level`，弹出层用 `Motion.Popup`。
- `MainWindow.Transitions.cs` 处理侧栏、音轨换位和主题切换。布局先一次到位，再让画面从旧位置移过去。
- `LiquidGlass.cs` 为同一窗口的控件共享降采样背景。采样后叠加一层只有玻璃能看到的斜向反光，桌面背景本身保持素净。`GlassOptics.cs` 按圆角形状计算窄斜面的高光、厚度暗线和投影，每种尺寸只烘焙一次，播放栏展开时用 `GlassSurface.Inset` 只移动左端，不另外烘焙中间尺寸，主界面、开关、滑块和舞台控制栏共用这份贴图缓存。`FrostedPanel.cs` 在弹窗打开时采样一次乐谱，主体磨砂，边缘一圈折射下方的音符。`GlassMotion.cs` 处理按钮、拨杆和滑块反馈。高对比度或软件渲染时回退为实色。
- 演出舞台有两条绘制路径，共用 `StageWindow` 的席位、点按、控制栏和 `StageWindow.Music.cs` 里的演奏数据：
  - **实时舞台**（默认）：`StageWindow.Live.cs` 负责开关显卡、逐帧推进和叠加控制栏，`StageWindow.Scene.cs` 与 `StageWindow.Poster.cs` 把音乐变成场景数据，`StagePlaces.cs` 和 `StagePoster.cs` 只做排位计算，共用 `StageField.cs` 里的求解。`Gpu.cs` 直接调用系统自带的 Direct3D 11，不引用第三方包。`StageScene.cs` 安排绘制顺序，`Stage.hlsl` 是全部着色器，`StageLive.cs` 把画好的帧经 `D3DImage` 交给 WPF。
  - **手绘舞台**：原来的 WPF 绘制，用于高对比度、软件渲染、没有合适显卡，或同一个舞台窗口第三次丢失显卡时。`StageLive.Allowed = false` 可强制使用，View 测试就是这样做的。
- 声音的左右位置只有一个来源：`MusicBox.Audio/SoundField.cs`。混音器用它发声，舞台用它排座，不要在别处另算。它不看静音和独奏，位置因此保持不变。
  - `StageWindow.Field.cs` 听一遍整首乐曲，按音量和时值加权，得到每个表演者平时的位置（`Home`）。单个鼓件再加上音源里的左右位置（`AudioEngine.KitSide`），音源还没载入时先不算，载入后重排一次。
  - `StageField.Spread` 让每个人尽量靠近自己的声音，又保持间距和次序。`StageField.Follow` 在演奏途中让声音移动的人走过去，同排其他人让位，没有人移动时不做计算。
  - `VoiceCatalog` 和 `FumoArt` 里的 `Tier` 仍决定前后排，`SeatPan` 只在两个声音位置相同时决定谁站左边。
  - 手绘舞台按同样的位置排座，但不跟随途中的移动。
- 改动 `Stage.hlsl` 后要重新生成 `Stage.shaders`：运行 `MusicBox.App.Tests shaders`。程序只带编译好的着色器，测试会检查两者是否一致。
- 管弦海报不经过泛光、胶片曲线和暗角，颜色原样输出，新增画面效果时要避开它（着色器里的 `poster`）。
- `StageFrameTimer.cs` 让每帧占整数个屏幕刷新周期，并在刷新后立刻开始。同一时刻只有一帧在显卡上，下一拍才显示，界面线程不等待显卡。
- 换页后，WPF 可能在新画面合成之前先重画一次，这时名字牌等数据还属于上一页。`RenderScene` 里按编号查找演奏者的代码，都要先确认 `view.Look.X == stageMode`。
- `StageWindow.cs` 和相关分部类负责演出舞台，可从右上角图标或 `F11` 进入。`StageWindow.Instruments.cs` 把管弦乐器画成双色遮罩（红为主色、绿为发声部位、黑为镂空），两色直接相接，按外观上色后各烘焙一次。Fumo 使用图片素材，不经过这条路径。
- `StageWindow.Light.cs` 负责表演者的颜色与手绘舞台的灯光。颜色只来自表演者（`PerformerInk`），`Luminous` 保留色相并按深浅背景调整亮度。`Settle` 让灯光和姿态在音符结束后渐隐，`Arrival` 控制入场，`Grain` 用细微噪点消除暗部色阶。方块和 Fumo 有倒影与地面光，管弦舞台保持纯色平涂，不加光晕。
- `McTextures.cs` 从本机 Minecraft 的客户端 jar 读取 20 种音符盒方块的材质，只放在内存里。材质版权归 Mojang，不要打包进程序，也不要缓存到磁盘。读取在后台进行，打开舞台或第一次显示方块图标时才开始。`McBlockArt.Faces` 返回一个方块的三个面，缺少材质时用自绘的面代替。`BlockFaces.Cube` 负责投影，舞台和菜单图标共用。

## 启动与体积

- `FastStart.cs` 把两件事放到其他核心，与界面加载同时进行：用一个从不显示的小窗口提前启动 WPF 显示系统，以及按上次记录的 `%LOCALAPPDATA%\MusicBoxNext\startup.prof` 预编译方法。测试和 `--` 命令行模式不启用。
- `AudioEngine` 在后台载入音源，第一个音符发声时才需要等待。试听用 `new AudioEngine(audio)` 共用同一份音源，不要另建引擎重新载入。
- 采样存放在 `sounds.pack`（线性预测加 Rice 编码，无损），由 `SoundPack.cs` 按需解码。exe 旁边的 `sounds/` 仍可覆盖同名采样。
- `sounds.pack` 和 `native/fumo/*.png` 都是可选的。缺少录音时由音源库或物理建模演奏（`AudioEngine.HasRecordings` 决定界面上的名称），缺少角色图片时由 `FumoDoll.cs` 画出小人偶。
- `Mixer.Render` 和 `SynthVoice` 的逐采样方法标了 `AggressiveOptimization`，新增逐采样方法时也要标。

## 崩溃日志

- `CrashLog.cs` 在 `App` 的静态构造里挂上 `AppDomain.UnhandledException`，界面线程、后台线程和 `async void` 里没有处理的错误都会到这里。日志写进 `%LOCALAPPDATA%\MusicBoxNext\crashes`，再由另一个进程（隐藏参数 `--crash-notice`）提示。测试程序不写这个文件夹。
- `CrashLog.Step` 记一步操作，只放在内存里。状态栏文字和对话框已经自动记录，新功能不经过这两处时再补一行。
- 已经处理掉、但属于程序自身错误的异常，可以用 `CrashLog.Write` 单独留一份，音频引擎中断就是这样记的。
- 发布时用 `DebugType=embedded` 带上行号（约 0.2 MB），`PathMap` 把源码路径换成相对路径。

## 播放节拍与性能监视器

- 播放节拍由 `StageFrameTimer` 从线程池以 `Background` 优先级送到界面线程，按键和鼠标也在同一条队伍里。下面两种写法会让它们一直迟到：
  - 长期订阅 `CompositionTarget.Rendering`。只要有人订阅，WPF 就不停重绘，节拍和按键排不上队。
  - 在线程池里读 WPF 的属性（例如 `RenderCapability.Tier`）。那条线程会多出一个没人处理的消息队列，之后从它送出的节拍每次晚 10–30 毫秒，直到程序退出。这类值要在界面线程上读。
- 性能监视器（`F3`）的硬件数据由 `DiagnosticsMonitor` 在后台读取，帧数由画面每推进一帧时调用 `CountFrame` 报告。第一次读数要将近半秒，这段时间面板显示「—」，不要在界面线程上等 `SampleNow`。
- 舞台上的面板只在有新读数时重画，不跟着每一帧重画。

## 音频引擎

```
乐谱 ─ Mixer（排程、响度估计）─ Voice × 256 ─┬─ 直达声 ─────────────┐
        │                                    ├─ 合唱（Chorus）───────┼─ 限幅 ─ AudioOutput / WAV
        Part（音量、弯音等控制）              └─ 混响（8 条延迟线）───┘
        SampleBank ─ SoundFont / SoundPack / 物理建模
```

- `SampleBank.Resolve` 决定一个声部用哪些录音：先看音色编号，再看音源库的预置、内置采样，都没有时交给 `Synth.cs` 和 `Percussion.cs` 的物理建模。录音统一表示为 `Region`，参数编号沿用 SoundFont 2。
- `SoundFont.cs` 用内存映射读取 `.sf2`，解析 2.04 标准的两级参数、力度分层、24 位采样和自定义调制。换音源库用 `AudioEngine.UseSoundFont`，文件有问题时抛出异常并保留原来的音源。
- `Mixer` 每 64 帧一块。`Part` 保存一条音轨（或一个 MIDI 通道）的控制状态，约 6 毫秒内平滑过渡。`TrackControl` 随工程保存，MIDI 导入导出双向保留。
- `Mixer.EstimateLevel` 按乐谱和每个音的实测响度（`LoudnessProbe`，BS.1770 计权）算出一个固定增益，使不同乐曲听起来一样响。几条轨道用同一种音色奏同一个音时，按振幅相加计算。计算在后台进行，结果随音源缓存。
- `Resampler.cs` 是加窗 sinc 插值，升调时收窄通带。`Effects.cs` 包含混响、合唱、均衡和前瞻约 5 毫秒的限幅器。
- `AudioOutput.cs` 是 WASAPI 共享模式输出，由声卡的信号驱动，播放时保持约 50 毫秒缓冲。打不开时退回 `WaveOutput.cs`。声卡被拔出或默认设备改变时重新打开。
- 停止前先送出淡出的尾音，再送 0.15 秒静音，声卡驱动自带的音效才不会被切断。暂停、跳转、编辑都走 `Mixer.Leave`、`Jump` 或 `AdoptLiveState`，不要直接清空缓冲。
- 界面线程不等待混音：耗时的准备（`Mixer.Warm`）在锁外进行，播放位置用 `TryReadTransport` 读取。

## 数据流

```
MIDI/工程文件 → Core.ProjectDocument（tick 制）
                     │
        ┌────────────┼────────────┐
        ▼            ▼            ▼
   PianoRollView  AudioEngine  StageWindow
     （编辑）      （按 tick 排程）  （按 TrackActivityIndex 驱动表演者）
```

- 时间模型：内部统一用 **tick**，秒只在音频排程和导出时换算；
- 音频时钟是唯一权威：界面播放头读取 `AudioEngine.Position`，不做自己的计时；
- 编辑事务：`EditStarting` / `EditFinished` 包住一次操作，单击仅改选择不污染撤销栈与尾部静默时长。

## 扩展点

| 想加什么 | 改哪里 |
| --- | --- |
| 新乐器音色 | 首选 SoundFont。内置音色：`MusicBox.Audio/Synth.cs` 增加合成分支，或往 `native/sounds` 加 16 位单声道 WAV，在 `SampleBank` 登记后运行 `pack_sounds.py` |
| 新文件格式 | 在 `MusicBox.Core` 加一个 Reader/Writer，返回 `ProjectDocument`，App 只认模型 |
| 新管弦乐器 | `StageWindow.Instruments.cs` 的 `DrawInstrument` 分支 + `InstrumentCategory` 映射，两条绘制路径共用 |
| 新舞台元素 | `Stage.hlsl` 加一对着色器，在 `StageScene.cs` 登记并排进绘制顺序，再重新生成 `Stage.shaders` |
| 新卷帘工具 | `PianoRollView` 的公开指针 API（`PointerDown/Move/Up`）+ 工具栏按钮 |
| 新面板 | `MainWindow.Panels.cs` 里按现有 `RenderTracks` / `RenderStage` 模式追加 |

## 测试策略

每个层各有一个**控制台测试程序**（直接 `dotnet build` 后运行）：

```
MusicBox.Core.Tests            工程保存原子性、临时文件清理、空字段容错
MusicBox.Midi/Tests            MIDI 解析/写出、控制事件往返、SMPTE 归一与源保留、截断块与超长 VLQ 拒绝
MusicBox.Audio.Tests           内嵌采样与源 WAV 逐位一致、SoundFont、控制事件、响度、变调失真、编辑时不断音
                               参数 --device 在真实声卡上运行（音量极低）
MusicBox.DocumentSession.Tests 崩溃恢复与会话快照脏状态判断
MusicBox.App.Document.Tests    工程切换、未保存保护、恢复流程
MusicBox.App.Tests             窗口集成、走带与预览刷新、三连音、SMPTE 归一、尾部时长保护、实时舞台、崩溃日志、性能监视器
                               参数 stage 只测实时舞台，studio 测其余部分，shaders 重新生成着色器
MusicBox.View.Tests            卷帘交互（确定性：直接调 PointerDown/Move/Up）与手绘舞台离屏渲染
MusicBox.Performance.Tests     1 万 / 10 万音符渲染与编辑耗时
```

需要 .NET 10 SDK。

## 构建 / 融合单文件发布

```bash
# 一键融合编译为单文件 native\MusicBox.exe（约 3 MB）
native\build.cmd

# 直接运行单文件版
native\MusicBox.exe

# 命令行工具模式（自检 / 离线渲染 WAV / 主界面与舞台截图）
native\MusicBox.exe --selftest out.txt
native\MusicBox.exe --render song.wav [in.mid]
native\MusicBox.exe --shot window.png [in.mid]
native\MusicBox.exe --shot-stage stage.png [in.mid]
```

运行时只需要 **.NET 10 桌面运行时**（已配置 `RuntimeFrameworkVersion=10.0.0` 与 `RollForward=LatestMajor` 自动兼容所有 10.x 版本），不需要 SDK。
