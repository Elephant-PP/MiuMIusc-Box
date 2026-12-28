# MiuMIusc Box

**English** · [简体中文](README.md) · [繁體中文](README.zh-Hant.md)

A MIDI arranger and player for Windows with a real-time 3D stage. Import a score, choose an instrument for each track, edit notes in a piano roll, then open the stage and watch the piece performed.

The interface is in Simplified Chinese. Menu names below show the on-screen text with a translation.

![Arrangement view](docs/arrange.png)

## Download

Download `MusicBox.exe` from the [latest release](../../releases/latest) and double-click it. You need 64-bit Windows 10 or 11 (tested on Windows 11) and the [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0).

The first time you run it, Windows may say "Windows protected your PC". That is because the program is not code-signed and few people have downloaded it yet, not because a virus was found. Choose "More info", then "Run anyway". To check the file first, compare it with the SHA-256 on the download page, or build it from source.

## Stage

Press `F11` to enter the stage and `M` to switch between its four scenes. The graphics card draws everything in real time, and light comes only from the parts that are playing. The dark theme is night, the light theme is early morning.

The note block, Fumo and orchestra stages place performers where you hear them in the stereo mix. In the live 3D view, a performer moves across the stage when its part pans from left to right. Muting or soloing a track keeps everyone in place. The piano follows pitch as before.

| Note blocks | Fumo |
| --- | --- |
| ![Note block stage](docs/stage-blocks.jpg) | ![Fumo stage](docs/stage-fumo.jpg) |
| **Orchestra** | **Piano** |
| ![Orchestra stage](docs/stage-orchestra.png) | ![Piano stage](docs/stage-piano.jpg) |

The [downloadable app](https://github.com/Elephant-PP/MiuMIusc-Box/releases/latest) includes all 22 Fumo plush photos. Press `F11` to open the stage, then press `M` to switch to Fumo. No extra files are needed.

## Features

- **Arranging**: a multi-track overview and a piano roll. Add or delete notes, mute, solo and change instruments while the music keeps playing.
- **Sounds**: click the folder icon at the top right, then **音源** (Sound source), to use any SoundFont. The built-in sounds are physically modelled and cover the Western orchestra, Chinese folk instruments and instruments from around the world.
- **Performance**: follows the volume, expression, pan, pitch bend, pedal, reverb, chorus and instrument changes in the score.
- **Mixing**: 48 kHz floating-point synthesis with concert hall reverb. Songs are brought to a similar loudness, and peaks stay below −1 dB.
- **Formats**: opens MIDI, NBS, MusicXML, ABC and plain-text numbered notation (jianpu). Exports MIDI, NBS, MusicXML and 48 kHz 24-bit WAV.

![Piano roll](docs/roll.png)

### Better sound

The built-in sounds contain no recordings. To hear real instruments, use a SoundFont (`.sf2`). [GeneralUser GS](https://github.com/mrbumpy409/GeneralUser-GS) is free and a good place to start: download it, then load it with **音源 → 选择 SoundFont…** (Sound source → Choose SoundFont). The program remembers your choice.

## Shortcuts

Press `F1` to open the [shortcut guide](docs/shortcut-guide.png). It groups keys by task, including playback, project management and note editing. Menus and tooltips show the same key icons.

| Key | Action |
| --- | --- |
| `Space` | Play or pause |
| `E` | Switch between the arrangement and the piano roll |
| `F11` | Enter the stage |
| `Ctrl+O` / `Ctrl+S` | Open / save |
| `Ctrl+Z` / `Ctrl+Y` | Undo / redo |
| `Q` | Quantize to the grid |
| `↑` `↓` / `←` `→` | Transpose / move the selected notes |
| `F3` | Show or hide the performance monitor |
| `F1` | List all shortcuts |
| On the stage: `M` / `V` / `F` / `Esc` | Change scene / change instruments / show or hide falling notes / leave |

## Performance monitor and crash logs

Press `F3` in the main window or on stage to open the performance monitor. Hardware readings appear as they become available. The frame rate appears during playback.

If the app closes unexpectedly, look in `%LOCALAPPDATA%\MusicBoxNext\crashes`. The app keeps the latest 20 logs on your computer and never uploads them automatically. Logs may include file names, paths and up to 40 recent actions. Review them for personal information before sharing.

## Build from source

Install the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0), then run:

```bat
native\build.cmd
```

This creates a single file, `native\MusicBox.exe`. The project is written in C# with WPF and uses no third-party packages. [ARCHITECTURE.md](musicbox-next/ARCHITECTURE.md) describes the code structure (in Chinese).

Each layer has a console test program that you start with `dotnet run`, for example:

```bat
dotnet run -c Release --project musicbox-next\MusicBox.Audio.Tests
```

## Optional assets

Only the release executable includes the Fumo photos. To use your own transparent PNGs in a source build, put them in `native/fumo/` before building or in a `fumo/` folder next to the executable afterward. Name each file after its [character ID](musicbox-next/MusicBox.App/FumoArt.cs), such as `reimu.png`. The app draws a doll for any missing image.

The app can also load the following assets from your computer.

| Asset | Where it goes | Without it |
| --- | --- | --- |
| Minecraft block textures | Just have the game installed. The program reads them from your copy and never duplicates them | Blocks drawn by the program |
| Note block recordings (16-bit mono WAV, such as `harp.wav`) | A `sounds` folder next to the program | Your SoundFont, or physical modelling |

## Contributors

- [Elephant-PP](https://github.com/Elephant-PP) started and maintains the project.
- [ChatGPT](https://chatgpt.com), [Claude](https://claude.com/claude-code), [DeepSeek](https://www.deepseek.com) and [Gemini](https://gemini.google.com) are the AI assistants that helped develop it.

## Credits

- The interface fonts, MusicBox Rounded and MusicBox Latin, are derived from [Resource Han Rounded](https://github.com/CyanoHao/Resource-Han-Rounded) under the [SIL OFL 1.1](musicbox-next/MusicBox.App/ThirdParty/ResourceHanRounded.OFL.txt).
- The glass refraction draws on [liquid-glass](https://github.com/bilalgursen/liquid-glass); see its [MIT License](musicbox-next/MusicBox.App/ThirdParty/liquid-glass.LICENSE.txt).
- The characters come from the [Touhou Project](https://www16.big.or.jp/~zun/) and belong to Team Shanghai Alice. This is a fan work with no connection to the original author.
- The Fumo plush dolls are products of [Gift](https://www.gift-gift.jp/). The photos in the app and screenshot belong to their respective copyright holders.
- Minecraft is a trademark of Mojang Studios. Roland and Yamaha are trademarks of their respective companies. This project is not affiliated with any of them.
