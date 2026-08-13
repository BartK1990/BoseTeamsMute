# BoseTeamsMute

Mutes/unmutes a Microsoft Teams call using the multi-function button (MFB)
on your Bose QC45, connected over Bluetooth to Windows.

## How it works

1. When the QC45 is connected to Windows over Bluetooth, a **single press**
   of the MFB is sent to Windows as the standard `Play/Pause` media key
   (double press = Next Track, triple press = Previous Track — the headset
   does this multi-press detection itself, in firmware).
2. This app installs a low-level, system-wide keyboard hook that catches
   `Play/Pause` and swallows it (so it won't also pause Spotify, YouTube,
   etc.), then simulates `Win+Alt+K`.
3. `Win+Alt+K` is Windows' native **global call-mute toggle**. The new
   Teams client registers with it, so it mutes/unmutes your active call
   regardless of whether Teams is the focused window — unlike `Ctrl+Shift+M`,
   which only works while Teams is in the foreground.
4. The app sits quietly in the system tray (right-click for "Start with
   Windows" / "Exit"). No visible window.

## Requirements

- Windows 10/11
- .NET 8 SDK (you already have .NET 10 installed for your Blazor work, so
  `dotnet build` will work fine — the project just targets `net8.0-windows`
  for broad compatibility; bump it to `net10.0-windows` if you'd rather
  match your other projects)
- The new Microsoft Teams client, kept up to date (the Win+Alt+K
  integration has had a rocky rollout history — see Troubleshooting)
- QC45 paired to Windows as a Bluetooth **audio** device (not just headset/
  hands-free — Windows needs the AVRCP media-control profile active for the
  media keys to arrive at all)

## Build & run

```powershell
cd BoseTeamsMute
dotnet build -c Release
dotnet run -c Release
```

Or build a standalone exe:

```powershell
dotnet publish -c Release -r win-x64 --self-contained false
```

The exe will be under `bin\Release\net8.0-windows\win-x64\publish\`.

## Verifying it works

1. Start the app — you should see its icon appear in the system tray.
2. Join (or start) a Teams call.
3. Press the MFB once on the QC45.
4. Teams' mic status should toggle. You'll also briefly see the
   microphone icon appear/change in the Windows taskbar during the call —
   that's Windows' own confirmation that the global mute shortcut reached
   an active calling app.

## Diagnosing "nothing happens"

Right-click the tray icon for two debug helpers:

- **Simulate MFB press (test)** — fires the exact same code path a real MFB
  press would, without needing the headset at all. If Teams mutes/unmutes
  when you click this, the Win+Alt+K injection side works and the problem
  is upstream (the headset press isn't reaching the app — see below). If
  Teams *doesn't* react even to this, the problem is downstream (Windows'
  Win+Alt+K shortcut isn't reaching Teams — see below).
- **Open debug log** — opens `%LocalAppData%\BoseTeamsMute\debug.log`,
  which records every hook install attempt, every `SendInput` call, and any
  volume/media key the low-level hook sees (nothing else — it never logs
  ordinary keystrokes). Press the MFB once and check the log:
  - **No new line appears at all** → Windows isn't delivering the key to
    this app's hook. Confirm the QC45 is connected with the audio/media
    profile (Settings → Bluetooth & devices → your QC45), not just
    "hands-free"/headset only, and test with a media player open (e.g.
    Spotify) — if a single MFB press doesn't pause/resume it *before* this
    app is running, Windows isn't receiving the key at all, which is a
    Bluetooth/driver issue, not this app.
  - **A line like `Hook saw VK 0xB3 (down)`** → the app saw the press and
    sent Win+Alt+K; if Teams still didn't react, see the next
    troubleshooting item below.
  - **A different VK (e.g. `0xB0`/next-track) fires instead of `0xB3`** →
    your headset/BT stack is mapping the MFB to a different media key than
    expected; let us know the code and it can be added.

## Troubleshooting

- **Win+Alt+K toggles the taskbar icon but not the actual Teams mic**:
  This exact bug has recurred across new-Teams releases (this app is only
  as reliable as Microsoft's own shortcut implementation). Fully close and
  reopen Teams, or update it, and retest.
- **It also pauses Spotify/YouTube**: shouldn't happen — the hook swallows
  the key — but if you run multiple similar tools at once they can race
  for the hook. Only run one at a time.
- **Two presses in quick succession firing double mutes**: unlikely since
  Bose already disambiguates single/double/triple press in firmware, but
  if you ever see this, it means Windows is receiving *both* a Play/Pause
  and a Next Track from a single hardware press — that'd point to a
  headset firmware/driver quirk rather than this app.

## Notes / possible extensions

- Double press (Next Track) and triple press (Previous Track) are
  currently ignored/passed through untouched. You could wire those to,
  say, "leave call" or "toggle camera" if you want more controls — happy
  to extend it.
- This mirrors the same button-detection approach as the open-source
  [BoseQCMicMute](https://github.com/aderusha/BoseQCMicMute) project,
  which does the same thing but toggles the Windows system mic instead of
  a specific calling app.
