# Snip2Drop

![Latest Release](https://img.shields.io/badge/LATEST%20RELEASE-V1.2.0-0969DA?style=for-the-badge&labelColor=24292F)
![Platform](https://img.shields.io/badge/PLATFORM-WINDOWS%2011-1A7F37?style=for-the-badge&labelColor=24292F)
![Editions](https://img.shields.io/badge/EDITIONS-NATIVE%20C%23%20%7C%20AHK%20V2-0891B2?style=for-the-badge&labelColor=24292F)
![Tests](https://img.shields.io/badge/TESTS-13%2F13%20PASSING-2EA043?style=for-the-badge&labelColor=24292F)
![License](https://img.shields.io/badge/LICENSE-MIT-4B5563?style=for-the-badge&labelColor=24292F)

A lightweight Windows 11 utility that lets you **keep saving** native screenshots while pasting the actual **`.png` file** anywhere with **`Ctrl + V`** — zero **bloat**, zero **duplicates**, available as a **zero-dependency Native C# binary** or an **AutoHotkey v2 script**.

![Snip2Drop Workflow](assets/banner.jpg)

---

## Simple User Guide (Non-Developers)

Just want to download and use it without reading technical docs? Download the **[2-Page PDF User Guide](docs/Snip2Drop-User-Guide.pdf)** or follow the quick visual steps below:

<p align="center">
  <img src="assets/user-guide.jpg" alt="Snip2Drop Quick User Guide" width="520">
</p>

---

## Quick Start

> [!NOTE]
> Snip2Drop runs at normal user level — **no Administrator rights required**. Requires Windows 11 Snipping Tool's **Automatically save original screenshots** enabled (on by default).

### Inspect & Install Safely (Recommended)

Instead of blindly piping a remote script into `iex`, review [`install.ps1`](install.ps1) first or clone/download and verify against [`checksums.sha256`](checksums.sha256):

```powershell
# 1. Download and inspect the installer first
Invoke-WebRequest https://raw.githubusercontent.com/tweak-master/Snip2Drop/main/install.ps1 -OutFile install.ps1
notepad install.ps1

# 2. Run with automatic SHA-256 verification (Native C# needs zero extra software)
powershell -ExecutionPolicy Bypass -File .\install.ps1 -Mode Native
# Or use AutoHotkey v2.x (requires AutoHotkey v2.0+ installed):
powershell -ExecutionPolicy Bypass -File .\install.ps1 -Mode AutoHotkey
```

- **What `install.ps1` verifies:** Downloads into a temporary staging folder, checks SHA-256 hashes against [`checksums.sha256`](checksums.sha256), validates AutoHotkey **v2.x** (rejects v1.x) or compiles [`native/Snip2Drop.cs`](native/Snip2Drop.cs) using Windows' built-in `csc.exe`, and leaves existing Startup files untouched on any error.
- **Clean Uninstall:** Run [`uninstall.ps1`](uninstall.ps1) or `.\install.ps1 -Uninstall` to stop the process and remove Startup shortcuts, registry Run entries, and `%LOCALAPPDATA%\Snip2Drop`.

### Manual Build / Setup

- **Native Windows C# (zero external dependencies):**
  Run [`native/build.ps1`](native/build.ps1) to compile [`native/Snip2Drop.cs`](native/Snip2Drop.cs) into a ~27 KB `Snip2Drop.exe` using Windows' built-in .NET `csc.exe` compiler.
- **AutoHotkey v2:**
  Install [AutoHotkey v2.0+](https://www.autohotkey.com/v2/) ([GitHub Releases](https://github.com/AutoHotkey/AutoHotkey/releases)) and run [`Snip2Drop.ahk`](Snip2Drop.ahk) (or toggle **Launch on Windows Startup** from its tray menu).

---

## Two Lightweight Editions

| | Native C# (`native/Snip2Drop.cs`) | AutoHotkey v2 (`Snip2Drop.ahk`) |
| --- | --- | --- |
| **External Runtime** | **None** — compiles with built-in Windows `.NET 4.x csc.exe` | Requires AutoHotkey v2.0+ |
| **Idle Working Set / Private RAM** | **~0.25–0.4 MB** working set (~9 MB private) | **~0.45 MB** working set (~2.6 MB private) |
| **Detection** | `FileSystemWatcher` + `WM_CLIPBOARDUPDATE` | `FindFirstChangeNotificationW` + `OnClipboardChange` |
| **Feature Parity** | Full parity (queue, recovery, logging, tray controls) | Full parity (queue, recovery, logging, tray controls) |

---

## Why Snip2Drop Instead of Full-Featured Screenshot Apps?

Snip2Drop is built strictly for **one simple purpose**: keeping Windows' native screenshot saving intact while making `Ctrl + V` paste the `.png` file anywhere.

Full-featured screenshot apps offer many extra capabilities—such as screen recording, OCR, built-in editors, and cloud uploaders—and those features naturally come with a higher RAM and background resource cost on your PC. If you don't need an all-in-one suite, Snip2Drop keeps things minimal:

| | Snip2Drop | Other Full-Featured Screenshot Apps |
| --- | --- | --- |
| **Scope** | Built for **one simple task** only | All-in-one suites with many built-in features and plugins |
| **Native Windows UX** | Keeps Windows 11's built-in `Win + Shift + S` / `PrintScreen` Snipping Tool | Often replaces or wraps native capture with custom overlays and menus |
| **PC Resource Cost** | **<1 MB** working set | Higher memory and background service cost to power extra features |
| **Zero Duplicate Files** | Points the clipboard directly to the `.png` Windows already saved | Often maintains separate output folders or post-capture pipelines |
| **Non-Intrusive** | Ignores non-screenshot PNGs and browser **"Copy image"** actions | Can override system clipboard behavior or global hotkey bindings |

---

## Features & Edge-Case Handling

- **Simultaneous & slow-write queue:** Tracks each candidate `.png` independently (up to 30 seconds for slow disk flushes and exclusive write locks) and supports multi-file `CF_HDROP` batches when captures arrive simultaneously.
- **Smart screenshot filtering (`Smart` vs. `All`):** Recognizes Windows screenshot naming (`Screenshot ...`, `ScreenCapture...`, `Capture...`) and clipboard-correlated captures across `Win + Shift + S`, `PrintScreen`, `Win + PrintScreen`, and Snipping Tool, ignoring unrelated PNGs unless `All PNG Files` is selected.
- **Configurable clipboard modes & failure recovery:**
  - `FileOnly` *(default)*: Sets `CF_HDROP` + `Preferred DropEffect = DROPEFFECT_COPY (1)` for clean Explorer and web/chat file pasting.
  - `FileAndImage`: Preserves `CF_DIB` / `PNG` image data alongside `CF_HDROP` for apps that only read bitmap pixels.
  - **Failure recovery:** Snapshots clipboard image formats before `EmptyClipboard()` and restores them automatically if clipboard placement fails after retries.
- **Universal folder detection:** Reads Windows Registry Known Folders (`{B7BEDE81-DF94-4682-A7D8-57A52620B86F}` & `My Pictures`), OneDrive paths, or a custom folder set from the tray menu (`Snip2Drop.ini`).
- **Diagnostic logging:** Opt-in rotating log at `%LOCALAPPDATA%\Snip2Drop\snip2drop.log` (capped at 256 KB), toggleable from the tray menu.

---

## Automated Tests

Run [`tests/Test-Snip2Drop.ps1`](tests/Test-Snip2Drop.ps1) to verify both editions against isolated temporary folders:

```powershell
powershell -ExecutionPolicy Bypass -File .\tests\Test-Snip2Drop.ps1
```

Covers: non-screenshot PNG filtering, 3 simultaneous PNG captures, write-locked slow file flushes, `FileAndImage` multi-format clipboard preservation, link-copy cancellation during pending capture, and SHA-256 tamper rejection in `install.ps1` (`13 passed, 0 failed`).

---

## License

Released under the [MIT License](LICENSE).
