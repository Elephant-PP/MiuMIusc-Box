# MiuMIusc Box

[English](README.en.md) · [简体中文](README.md) · **繁體中文**

Windows 上的 MIDI 編曲與演奏工具，附有即時繪製的 3D 舞臺。匯入樂譜，為每條音軌選擇樂器，在鋼琴卷簾裡編輯音符，再打開舞臺看它演出。

程式介面是簡體中文，下文的選單名稱以畫面上的文字為準。

![編曲介面](docs/arrange.png)

## 下載

在 [Releases](../../releases/latest) 頁面下載 `MusicBox.exe`，按兩下執行。需要 64 位元 Windows 10 或 11（在 Windows 11 上測試），以及 [.NET 10 桌面執行階段](https://dotnet.microsoft.com/download/dotnet/10.0)。

第一次執行時，Windows 可能會顯示「Windows 已保護您的電腦」。原因是程式沒有數位簽章，下載的人也還不多，並不是查出了病毒。點「其他資訊」，再點「仍要執行」。想先核對檔案，可以對照下載頁上的 SHA-256，也可以用原始碼自己編譯。

## 舞臺

按 `F11` 進入舞臺，按 `M` 切換四種場景。畫面由顯示卡即時繪製，光只來自正在演奏的聲部。深色外觀是夜晚，淺色是清晨。

音符盒、Fumo 和管弦舞臺會依聲音的左右位置安排表演者。即時繪製時，若樂譜讓聲音從左移到右，表演者也會跟著移動。靜音和獨奏不會打亂站位。鋼琴舞臺仍依音高排列。

| 音符盒 | Fumo |
| --- | --- |
| ![音符盒舞臺](docs/stage-blocks.jpg) | ![Fumo 舞臺](docs/stage-fumo.jpg) |
| **管弦** | **鋼琴** |
| ![管弦舞臺](docs/stage-orchestra.png) | ![鋼琴舞臺](docs/stage-piano.jpg) |

[下載版](https://github.com/Elephant-PP/MiuMIusc-Box/releases/latest)已內建 22 張 Fumo 玩偶圖片。按 `F11` 進入舞臺，再按 `M` 切換到 Fumo，無須另裝圖片。

## 功能

- **編曲**：多軌總覽與鋼琴卷簾。播放時也能增刪音符、靜音、獨奏和換音色，聲音不中斷。
- **音色**：點右上角的資料夾圖示，進入「音源」，可以選擇任何 SoundFont 音源庫。內建音色由物理建模演奏，包含西洋管弦、國樂和世界民族樂器。
- **演奏**：依樂譜執行音量、表情、聲像、彎音、踏板、殘響、合唱和中途換音色。
- **混音**：48 kHz 浮點合成，帶有音樂廳殘響。不同樂曲會自動調到相近的響度，峰值不超過 −1 dB。
- **格式**：可開啟 MIDI、NBS、MusicXML、ABC 和文字簡譜，可匯出 MIDI、NBS、MusicXML 和 48 kHz 24 位元 WAV。

![鋼琴卷簾](docs/roll.png)

### 讓聲音更好聽

內建音色不含錄音。想要真實樂器的聲音，請準備一個 SoundFont（`.sf2`）。推薦免費的 [GeneralUser GS](https://github.com/mrbumpy409/GeneralUser-GS)，下載後在「音源 → 选择 SoundFont…」載入，程式會記住你的選擇。

## 快捷鍵

按 `F1` 開啟[快捷鍵指南](docs/shortcut-guide.png)，依播放、專案、音符編輯等用途查找按鍵。選單和工具提示也會顯示對應的按鍵圖示。

| 按鍵 | 作用 |
| --- | --- |
| `空白鍵` | 播放或暫停 |
| `E` | 切換編曲和卷簾 |
| `F11` | 進入舞臺 |
| `Ctrl+O` / `Ctrl+S` | 開啟 / 儲存 |
| `Ctrl+Z` / `Ctrl+Y` | 復原 / 重做 |
| `Q` | 量化到格線 |
| `↑` `↓` / `←` `→` | 移調 / 移動所選音符 |
| `F3` | 顯示或隱藏效能監視器 |
| `F1` | 全部快捷鍵 |
| 舞臺內 `M` / `V` / `F` / `Esc` | 切換場景 / 配器 / 音符流 / 離開 |

## 效能監視器與當機日誌

在主視窗或舞臺按 `F3` 查看效能。面板會先開啟，硬體讀數隨後顯示。播放時才會顯示幀率。

程式意外關閉後，可在 `%LOCALAPPDATA%\MusicBoxNext\crashes` 尋找日誌。程式只在本機保留最近 20 份，不會自動上傳。日誌可能包含檔名、路徑和最近 40 步操作。分享前請檢查並刪除私人資訊。

## 從原始碼編譯

安裝 [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)，然後執行：

```bat
native\build.cmd
```

完成後會得到單一檔案 `native\MusicBox.exe`。程式碼結構見 [ARCHITECTURE.md](musicbox-next/ARCHITECTURE.md)（簡體中文）。

每一層都有主控台測試程式，用 `dotnet run` 直接執行，例如：

```bat
dotnet run -c Release --project musicbox-next\MusicBox.Audio.Tests
```

## 可選素材

Fumo 圖片僅內建於發佈的 `MusicBox.exe`。自行編譯時，可在編譯前將透明 PNG 放進 `native/fumo/`，也可在編譯後放進程式旁的 `fumo/` 資料夾。檔名依[角色 ID](musicbox-next/MusicBox.App/FumoArt.cs) 命名，例如 `reimu.png`。缺少圖片的角色會顯示為手繪人偶。

程式可從本機讀取以下兩類素材。

| 素材 | 放在哪裡 | 沒有時 |
| --- | --- | --- |
| Minecraft 方塊材質 | 裝過遊戲即可，程式從本機讀取，不會複製 | 自繪的方塊 |
| 音符盒錄音（16 位元單聲道 WAV，如 `harp.wav`） | 程式旁邊的 `sounds` 資料夾 | 音源庫或物理建模 |

## 貢獻者

- [Elephant-PP](https://github.com/Elephant-PP)：專案發起與維護
- [ChatGPT](https://chatgpt.com)、[Claude](https://claude.com/claude-code)、[DeepSeek](https://www.deepseek.com)、[Gemini](https://gemini.google.com)：參與開發的 AI 助手

## 致謝

- 介面字體 MusicBox Rounded 與 MusicBox Latin 取自 [Resource Han Rounded](https://github.com/CyanoHao/Resource-Han-Rounded)，採用 [SIL OFL 1.1](musicbox-next/MusicBox.App/ThirdParty/ResourceHanRounded.OFL.txt) 授權。
- 玻璃折射參考了 [liquid-glass](https://github.com/bilalgursen/liquid-glass)，見其 [MIT 授權條款](musicbox-next/MusicBox.App/ThirdParty/liquid-glass.LICENSE.txt)。
- 角色出自[東方 Project](https://www16.big.or.jp/~zun/)，版權歸上海愛麗絲幻樂團。本專案是愛好者作品，與原作者無關。
- Fumo 玩偶是 [Gift](https://www.gift-gift.jp/) 的產品，下載版和截圖中的玩偶照片版權歸各自權利人。
- Minecraft 是 Mojang Studios 的商標，Roland 與 Yamaha 是各自公司的商標。本專案與這些公司無關。
