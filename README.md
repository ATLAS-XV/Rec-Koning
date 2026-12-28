# Rec-Koning

**Pick an app. Record only that.**

Records what one app plays, several apps at once, or the whole PC, and saves it as MP3. Whatever else happens on the PC stays out. Free and open source, for Windows 10 and 11, by ATLAS-XV. **This is a beta.**

[Ελληνικά](README.el.md) · **[Get it with Com-Manding](https://github.com/ATLAS-XV/Com-Manding/releases/latest/download/Com-Manding-Setup.exe)** · [All releases](https://github.com/ATLAS-XV/Rec-Koning/releases)

![The Rec-Koning window: two apps are being recorded, each on its own lane, while a game that also plays stays out](pictures/main.png)

*The picture shows sample apps.*

## What it does

- **One app:** choose it from the list and press RECORD. Notifications, games and other apps do not get in
- **Several apps:** each gets its own file, all exactly as long. Or switch on All in one file
- **The whole PC:** everything you hear, on every playback device
- **It tells you in time:** if what you chose makes no sound, it says so while it records, and names what is playing instead
- **It finishes by itself:** when the app closes, or you close Rec-Koning, the file is completed first

The files are MP3 with 320 kbps. They go to `Music\Rec-Koning`, or to a folder you choose.

## Good to know

- **Your microphone is not in it.** From a voice chat you get the others, not yourself.
- **Ask before you record people.** In many countries the law wants their consent. What you record of music and films can be protected by copyright.
- A browser counts as one app: all its tabs are recorded together.
- An app that was started by another one, such as a game by its launcher, is also heard when you record the launcher.
- When the app itself opens or closes a second sound, Windows leaves out about 40 thousandths of a second. Sounds of other apps do not cause this. Recording the whole PC is free of it.
- Leave the app switched on in the volume mixer of Windows while you record: if you mute it there, the recording can turn out silent.
- Protected sound, as some streaming services use, and apps that take the sound card for themselves can turn out silent.
- So far it has been tried on one PC, with Windows 10. Reports are welcome.

## Download

1. Download [Com-Manding-Setup.exe](https://github.com/ATLAS-XV/Com-Manding/releases/latest/download/Com-Manding-Setup.exe) and install it. [Com-Manding](https://github.com/ATLAS-XV/Com-Manding) is the launcher for all apps of ATLAS-XV.
2. In its window, press Install next to Rec-Koning.
3. Press Open. From then on you find Rec-Koning in the Start menu too.

When a new version is out, Com-Manding shows an Update button.

**Only Rec-Koning, without Com-Manding:** download [Rec-Koning.exe](https://github.com/ATLAS-XV/Rec-Koning/releases/latest/download/Rec-Koning.exe), put it where you want to keep it and double-click it. There is nothing to install.

You need Windows 11, or Windows 10 version 2004 or later, on an ordinary 64-bit PC. It needs no administrator.

**Windows may warn you** that it does not know the app, because it has no paid signature. Do not just click the warning away. First check the file: [the release of Com-Manding](https://github.com/ATLAS-XV/Com-Manding/releases/latest) shows its SHA-256, and this PowerShell command shows the one of your file. For the files of Rec-Koning, look at [its own release](https://github.com/ATLAS-XV/Rec-Koning/releases/latest).

```powershell
Get-FileHash "$HOME\Downloads\Com-Manding-Setup.exe"
```

If the two differ, delete the file. If they match and you trust this page, choose More info and Run anyway. On a PC with Smart App Control switched on, Windows may block it completely. Please leave that protection on.

**To remove it**, choose More, Remove in Com-Manding, or delete the `Rec-Koning.exe` you downloaded yourself. What is left then is the folder `%LOCALAPPDATA%\Rec-Koning`, where it keeps your settings. Your recordings stay.

## Build it yourself

You need nothing but Windows: the compiler is already part of it. Download this project, and in its folder run:

```powershell
powershell -ExecutionPolicy Bypass -File src\build.ps1
```

`Rec-Koning.exe` appears next to this file. The tests play very quiet tones from other processes, record them, open the MP3 files again and measure what is in them:

```powershell
powershell -ExecutionPolicy Bypass -File src\build.ps1 -Tests tests-out
.\tests-out\Tests.exe
```

For trying things out, `--demo` shows made-up apps and records nothing, `--en` and `--el` choose the language, and `--settings <folder>` keeps the settings apart.

| File | What it holds |
| --- | --- |
| `src/Recorder.cs` | A recording: its tracks, and the threads that fetch, mix, follow and write |
| `src/LoopbackSource.cs` | Taking the sound of a process or a device from Windows, and putting it on one clock |
| `src/ProcessTree.cs` | Which processes to capture, so that a whole app is heard and nothing twice |
| `src/AppScanner.cs` | The list of apps, and how loud each one is |
| `src/Mp3Writer.cs` | MP3, with the encoder of Windows |
| `src/Interop.cs`, `src/Processes.cs` | What is called in Windows |
| `src/Shell.cs`, `src/Window.xaml`, `src/Look.cs` | The window |
| `src/App.cs`, `src/Demo.cs` | Start, settings, languages, and the demo |

### Three things about Windows that took a while to find

- The documentation says that process loopback records a process **and its tree**. On Windows 10 it is the process and its direct children only. An app built on WebView2 plays its sound one step further down, and comes out silent.
- Windows keeps **30 ms** of such a recording, whatever buffer you ask for. Fetch it later and the rest is gone. So one thread does nothing else.
- All references to the activation result must be released. Otherwise the second recording of the same app fails with `E_UNEXPECTED`.

## Privacy

Rec-Koning makes no connection to the internet and sends nothing to anyone. The recordings are ordinary files in your folder.

## Help

Found a mistake? Open an [issue](https://github.com/ATLAS-XV/Rec-Koning/issues). Everything there is public, so leave out anything you do not want others to see. For a security problem, see [SECURITY.md](SECURITY.md). This is a hobby project: an answer or a fix is not promised.

Its siblings: [Ram-Ming](https://github.com/ATLAS-XV/Ram-Ming), which makes room in the RAM, and [Sys-Torming](https://github.com/ATLAS-XV/Sys-Torming), which shows and limits what each app uses.

## Licence

[MIT](LICENSE), Copyright (c) 2026 ATLAS-XV. You may use, copy, change and share Rec-Koning if the notice stays with it. It comes as is, without warranty of any kind, and as far as the law allows, ATLAS-XV is not liable for damage that comes from using it, such as a recording that is missing or incomplete.

The licence covers the code, not the name Rec-Koning or its logo. If you publish a changed version, give it a name and an icon of its own: see [TRADEMARKS.md](TRADEMARKS.md).

The code was made with the help of AI tools. Rec-Koning is not from Microsoft or GitHub and not approved by them. Windows is a trademark of Microsoft.
