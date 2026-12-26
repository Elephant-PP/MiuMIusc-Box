using System.Globalization;
using System.IO;

namespace MusicBox.App;

/// <summary>首选项配置（与旧原生版 %LOCALAPPDATA%\MusicBox\settings.ini 格式完全兼容）。</summary>
public sealed class AppSettings
{
    public int WindowWidth { get; set; } = 1280;
    public int WindowHeight { get; set; } = 800;
    public bool Maximize { get; set; }
    public bool ShowMiniStage { get; set; } = true;
    public int MiniStageWidth { get; set; } = 244;
    public int DefaultVelocity { get; set; } = 100;
    public int GridIndex { get; set; } = 2;
    public bool Snap { get; set; } = true;
    public bool Follow { get; set; } = true;
    public bool AutoSave { get; set; } = true;
    public bool LoopDefault { get; set; }
    public double Volume { get; set; } = 0.9;
    // 选过的音源库在改用内置音色后仍然记着，随时可以切换回来
    public string? SoundFont { get; set; }
    public bool UseSoundFont { get; set; }
    public int ThemeIndex { get; set; } = 0;

    // 画面分辨率、渲染画质与 F3 诊断调试选项
    public int StageWindowedMode { get; set; } // 0 = 全屏无边框沉浸, 1 = 窗口化跟随主画面分辨率
    public int StageFpsIndex { get; set; } = 2; // 0=30, 1=40, 2=60, 3=120, 4=VSync
    public int RenderQualityIndex { get; set; } // 0=高品质抗锯齿, 1=标准均衡, 2=极速低开销
    public bool SoftwareRender { get; set; }
    public int ParticleDensityIndex { get; set; } = 2; // 0=关闭(0%), 1=精简(50%), 2=标准(100%), 3=华丽(150%)
    public bool StageWaterfallDefault { get; set; } = true;
    public int GlassModeIndex { get; set; } // 0 = 跟随系统，1 = 开启，2 = 关闭
    public int GlassGlowIndex { get; set; } = 1; // 0=柔和, 1=标准, 2=通透高光
    public bool ShowDebugOverlay { get; set; }
    public int DebugRefreshIndex { get; set; } = 1; // 0=250ms, 1=500ms, 2=1000ms

    public static readonly (int Width, int Height, string Label)[] ResolutionPresets =
    [
        (1024, 640,  "1024 × 640 · 紧凑小屏"),
        (1280, 800,  "1280 × 800 · 标准工作台 (默认)"),
        (1366, 768,  "1366 × 768 · 主流笔记本宽屏"),
        (1440, 900,  "1440 × 900 · 精致黄金宽屏"),
        (1600, 960,  "1600 × 960 · 大屏编曲室"),
        (1920, 1080, "1920 × 1080 · Full HD 全高清"),
        (2560, 1440, "2560 × 1440 · 2K QHD 工作室")
    ];

    public int TargetFps => StageFpsIndex switch
    {
        0 => 30,
        1 => 40,
        2 => 60,
        3 => 120,
        _ => 240
    };

    public string TargetFpsLabel => StageFpsIndex switch
    {
        0 => "30 FPS",
        1 => "40 FPS",
        2 => "60 FPS",
        3 => "120 FPS",
        _ => "VSync"
    };

    public double ParticleMultiplier => ParticleDensityIndex switch
    {
        0 => 0.0,
        1 => 0.5,
        2 => 1.0,
        _ => 1.5
    };

    public int DebugRefreshMs => DebugRefreshIndex switch
    {
        0 => 250,
        2 => 1000,
        _ => 500
    };

    public static string FilePath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MusicBox", "settings.ini");

    public static AppSettings Load(string? path = null)
    {
        var settings = new AppSettings();
        try
        {
            path ??= FilePath;
            if (!File.Exists(path)) return settings;
            foreach (string raw in File.ReadAllLines(path))
            {
                string line = raw.Trim();
                if (line.Length == 0 || line.StartsWith('#')) continue;
                int eq = line.IndexOf('=');
                if (eq <= 0) continue;
                string key = line[..eq].Trim();
                string val = line[(eq + 1)..].Trim();
                switch (key)
                {
                    case "windowWidth": if (int.TryParse(val, CultureInfo.InvariantCulture, out int w) && w > 0) settings.WindowWidth = w; break;
                    case "windowHeight": if (int.TryParse(val, CultureInfo.InvariantCulture, out int h) && h > 0) settings.WindowHeight = h; break;
                    case "maximize": settings.Maximize = val == "1"; break;
                    case "showMiniStage": settings.ShowMiniStage = val == "1"; break;
                    case "miniStageWidth": if (int.TryParse(val, CultureInfo.InvariantCulture, out int mw)) settings.MiniStageWidth = Math.Clamp(mw, 185, 520); break;
                    case "defaultVelocity": if (int.TryParse(val, CultureInfo.InvariantCulture, out int vel)) settings.DefaultVelocity = Math.Clamp(vel, 1, 127); break;
                    case "gridIndex": if (int.TryParse(val, CultureInfo.InvariantCulture, out int g)) settings.GridIndex = Math.Clamp(g, 0, 5); break;
                    case "snap": settings.Snap = val == "1"; break;
                    case "follow": settings.Follow = val == "1"; break;
                    case "autoSave": settings.AutoSave = val == "1"; break;
                    case "loopDefault": settings.LoopDefault = val == "1"; break;
                    case "volume": if (double.TryParse(val, NumberStyles.Float, CultureInfo.InvariantCulture, out double vol)) settings.Volume = Math.Clamp(vol, 0, 1); break;
                    case "soundFont": if (val.Length > 0) settings.SoundFont = val; break;
                    case "useSoundFont": settings.UseSoundFont = val == "1"; break;
                    case "themeIndex": if (int.TryParse(val, CultureInfo.InvariantCulture, out int ti)) settings.ThemeIndex = Math.Clamp(ti, 0, 4); break;
                    case "stageWindowedMode": if (int.TryParse(val, CultureInfo.InvariantCulture, out int swm)) settings.StageWindowedMode = Math.Clamp(swm, 0, 1); break;
                    case "stageFpsIndex": if (int.TryParse(val, CultureInfo.InvariantCulture, out int sfi)) settings.StageFpsIndex = Math.Clamp(sfi, 0, 4); break;
                    case "renderQualityIndex": if (int.TryParse(val, CultureInfo.InvariantCulture, out int rqi)) settings.RenderQualityIndex = Math.Clamp(rqi, 0, 2); break;
                    case "softwareRender": settings.SoftwareRender = val == "1"; break;
                    case "particleDensityIndex": if (int.TryParse(val, CultureInfo.InvariantCulture, out int pdi)) settings.ParticleDensityIndex = Math.Clamp(pdi, 0, 3); break;
                    case "stageWaterfallDefault": settings.StageWaterfallDefault = val != "0"; break;
                    case "glassModeIndex": if (int.TryParse(val, CultureInfo.InvariantCulture, out int gm)) settings.GlassModeIndex = Math.Clamp(gm, 0, 2); break;
                    case "glassGlowIndex": if (int.TryParse(val, CultureInfo.InvariantCulture, out int ggi)) settings.GlassGlowIndex = Math.Clamp(ggi, 0, 2); break;
                    case "showDebugOverlay": settings.ShowDebugOverlay = val == "1"; break;
                    case "debugRefreshIndex": if (int.TryParse(val, CultureInfo.InvariantCulture, out int dri)) settings.DebugRefreshIndex = Math.Clamp(dri, 0, 2); break;
                }
            }
        }
        catch
        {
            // 忽略损坏的配置文件，回退到默认设置
        }
        return settings;
    }

    public void Save(string? path = null)
    {
        try
        {
            path ??= FilePath;
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            string[] lines =
            [
                "# 音乐工具盒 · 首选项",
                "windowWidth=" + WindowWidth.ToString(CultureInfo.InvariantCulture),
                "windowHeight=" + WindowHeight.ToString(CultureInfo.InvariantCulture),
                "maximize=" + (Maximize ? "1" : "0"),
                "showMiniStage=" + (ShowMiniStage ? "1" : "0"),
                "miniStageWidth=" + MiniStageWidth.ToString(CultureInfo.InvariantCulture),
                "defaultVelocity=" + DefaultVelocity.ToString(CultureInfo.InvariantCulture),
                "gridIndex=" + GridIndex.ToString(CultureInfo.InvariantCulture),
                "snap=" + (Snap ? "1" : "0"),
                "follow=" + (Follow ? "1" : "0"),
                "autoSave=" + (AutoSave ? "1" : "0"),
                "loopDefault=" + (LoopDefault ? "1" : "0"),
                "volume=" + Volume.ToString("0.###", CultureInfo.InvariantCulture),
                "soundFont=" + SoundFont,
                "useSoundFont=" + (UseSoundFont ? "1" : "0"),
                "themeIndex=" + ThemeIndex.ToString(CultureInfo.InvariantCulture),
                "stageWindowedMode=" + StageWindowedMode.ToString(CultureInfo.InvariantCulture),
                "stageFpsIndex=" + StageFpsIndex.ToString(CultureInfo.InvariantCulture),
                "renderQualityIndex=" + RenderQualityIndex.ToString(CultureInfo.InvariantCulture),
                "softwareRender=" + (SoftwareRender ? "1" : "0"),
                "particleDensityIndex=" + ParticleDensityIndex.ToString(CultureInfo.InvariantCulture),
                "stageWaterfallDefault=" + (StageWaterfallDefault ? "1" : "0"),
                "glassModeIndex=" + GlassModeIndex.ToString(CultureInfo.InvariantCulture),
                "glassGlowIndex=" + GlassGlowIndex.ToString(CultureInfo.InvariantCulture),
                "showDebugOverlay=" + (ShowDebugOverlay ? "1" : "0"),
                "debugRefreshIndex=" + DebugRefreshIndex.ToString(CultureInfo.InvariantCulture)
            ];
            File.WriteAllLines(path, lines);
        }
        catch
        {
            // 权限受限时静默忽略
        }
    }
}
