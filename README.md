# GoldIsComing

Interactive desktop gold-ingot rain, Lucky Cat, and Chibi God of Wealth for Windows 10 / 11.  
Ships as a single zero-dependency portable executable (~717 KB). Gold ingots and ancient coins physically pile on top of your open window title bars and taskbar—drag any window and watch the gold cascade down with crisp metallic clinks.

---

## Features

1. **Real Window Collision & Occlusion**: Gold ingots and coins naturally settle along the top edges of your open apps (browsers, editors, chat windows) and stay properly occluded behind foreground windows—never blocking your active workspace.
2. **Drag-to-Cascade Physics**: Grab and move or shake any window to send its accumulated gold pile tumbling onto lower windows and the taskbar with layered metallic sound effects.
3. **Roll & Summon Desktop Guardians**: Sweep your cursor across a gold pile to roll coins into glowing golden spheres. Stack 2–3 spheres together to summon a waving **2D Chubby Lucky Cat** perched right on your window edge—or switch to the **Chibi God of Wealth** anytime from the tray menu.
4. **Window Red Lanterns & Instant Gold Shower**: Soft glowing red lanterns hang from top-level windows; press `Ctrl + Alt + G` (or double-click the system tray icon) anytime for a 3-second torrential gold shower.
5. **Zero-Interference Click-Through**: Aside from dragging golden spheres or clicking a guardian to make it wave, the overlay is 100% mouse click-through so typing, clicking, and switching windows work normally.

---

## Quick Start

1. Download **`GoldIsComing.exe`** from [Releases](https://github.com/aricchoi/GoldIsComing/releases/latest) or directly from [`dist/GoldIsComing.exe`](dist/GoldIsComing.exe).
2. Double-click to run—no Python, Node.js, or extra runtime required (uses Windows built-in .NET Framework 4.x).
3. *(Optional for AI desktop assistants)*: Copy `dist/GoldIsComing.exe` to a preferred folder and create a desktop shortcut named `GoldIsComing`.

---

## Shortcuts & System Tray Controls

| Action / Hotkey | Description |
| :--- | :--- |
| **`Ctrl + Alt + G`** | Trigger a 3-second Gold Rain Burst (also triggered by **double-clicking** the tray icon) |
| **`Ctrl + Alt + S`** | Summon a guardian immediately at the current cursor position |
| **`Ctrl + Alt + Q`** | Cleanly exit the app and remove the tray icon |
| **Right-click Tray Icon** | Adjust rain intensity (`Light` / `Rich` / `Jackpot`), switch guardian (`Lucky Cat` / `God of Wealth`), toggle window lanterns, mute/unmute audio, clear desktop, or exit |

---

## Build from Source (Optional)

Requires only 64-bit Windows 10 / 11 with the built-in .NET Framework compiler (`C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe`):

```bat
build.bat
```

Outputs a standalone `dist\GoldIsComing.exe` with all 15 PNG sprites, 6 WAV sound effects, and the multi-size app icon embedded inside.

---

## Privacy & Safety

- **100% Offline & Local**: No network access, no clipboard reading, no keystroke logging, and no access to your personal files.
- **Clean Exit**: Pressing `Ctrl + Alt + Q` or choosing Exit from the tray menu immediately releases all windows, hotkeys, and processes—no background services or startup entries left behind.

---

## License

MIT License. See [LICENSE](LICENSE) for details.
