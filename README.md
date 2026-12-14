# RightKeyboard

Set the right layout for each physical keyboard you have.

Fork of [agabor/RightKeyboard](https://github.com/agabor/RightKeyboard), which is in turn based on [this CodeProject article](http://www.codeproject.com/Articles/20994/Using-multiple-keyboards-with-different-layouts-on). This fork exists to fix two things: mappings that did not survive a reboot or a replug, and the first keystroke after switching keyboards still being typed with the previous layout.

## What changed

### Mappings actually persist

Upstream keys its mappings on the **full device interface path**, which looks like `\\?\HID#VID_239A&PID_800F&MI_00&Col02#8&3756b54d&0&0001#{884b96c3-...}`. The `8&3756b54d&0&0001` part encodes the USB port the keyboard is plugged into, so moving it to another port produces a different key and the mapping is lost. Worse, the in-memory mappings are keyed on the raw input *device handle*, which is a fresh value every time a device is enumerated, and the device list is built once in the constructor and never refreshed — so unplugging and replugging a keyboard makes it unrecognizable for the rest of the session.

This fork keys mappings on a **stable device identity** derived from the path: `HID#VID_239A&PID_800F&MI_00&COL02`. Port and instance are stripped, so the mapping survives replugging into a different socket. Lookup falls back to the vendor/product pair (`VID_239A&PID_800F`) when the exact interface is not found, which matters for keyboards that expose several HID collections — a QMK board typically appears as both `&Col01` and `&Col05`, and upstream treats those as two unrelated keyboards that each need their own answer.

`RIDEV_DEVNOTIFY` is now set on the raw input registration and `WM_INPUT_DEVICE_CHANGE` is handled, so hot-plugged keyboards are picked up immediately instead of being invisible until restart.

### The configuration is written when it changes

Upstream saves only from `OnClosed`. If the process is killed — which is what happens to everything in the Startup folder when Windows shuts down or restarts — nothing is written and every answer given during that session is lost. That is the usual reason for having to re-pick layouts on every boot.

This fork writes the configuration immediately on every change, through a temporary file so an interrupted write cannot truncate it. It lives at `%APPDATA%\RightKeyboard\config.json` rather than in a .NET `user.config`, whose path depends on the executable location and assembly version — moving or updating the binary silently orphaned the old settings.

Mappings from both older formats (`%LOCALAPPDATA%\RightKeyboard\config.txt` and the `user.config` era) are imported automatically on first run and rewritten to the port-independent form.

### The first keystroke uses the new layout

This is the part that needs the most explanation, because the obvious fix does not work.

Upstream learns which keyboard was used from `WM_INPUT`, which with `RIDEV_INPUTSINK` is *posted* to the application's message queue. By the time the message loop gets to it, the foreground application has already received and translated the `WM_KEYDOWN` with the old layout. The switch is then sent with `BroadcastSystemMessage(BSF_POSTMESSAGE, ...)`, another asynchronous hop to every top-level window. The first character cannot win that race, which is why you have to press a throwaway key first.

A `WH_KEYBOARD_LL` hook runs *before* the key is queued to the foreground application, so it is the only place the keystroke can still be caught — but the hook does not know which device produced the key. The tempting fix is to drain the pending `WM_INPUT` from inside the hook. Measured on real hardware, that does not work: the raw input is not merely late, it is not available at all while the hook is running, presumably because the thread that would post it is the one being blocked. A wait inside the hook times out every single time.

So the hook does not wait. Instead:

- A keystroke that arrives less than `ArbitrationIdleMs` (250 ms by default) after the previous one is passed straight through, with no interception at all. Hands that never left the keyboard cannot have moved to a different one, so continuous typing carries zero overhead.
- The first keystroke after a pause is **swallowed** and queued. A message is posted to our own window, which lets the message loop run and deliver the raw input; the layout is then switched on the foreground window and the key is **replayed** with `SendInput` as a scan code, so Windows translates it through the layout that is now active. This normally resolves in well under a millisecond, and any keys pressed in the meantime are queued behind it so nothing is reordered.
- If the layout is already correct, nothing is swallowed.
- If the foreground window belongs to a process this one cannot open — an elevated application — nothing is swallowed either, because `SendInput` is blocked by UIPI across integrity levels and the keystroke would be dropped rather than merely mistyped. In that case the behaviour falls back to the old one.

The whole mechanism can be turned off from the tray menu (**Fix first keystroke**), which reverts to the upstream `WM_INPUT`-driven switching. Low level keyboard hooks are occasionally flagged by anti-cheat software, so if a game objects, that is the switch to flip.

### Other changes

- Keyboards are named by their **USB product string**, read from the device with `HidD_GetProductString`, instead of the registry's `DeviceDesc` — which returns "HID Keyboard Device" for everything and cannot tell two keyboards apart. Names can also be edited by hand.
- A **Keyboards** window (tray menu, or double-click the tray icon) lists every keyboard, connected or remembered, with its assigned layout. Layouts can be assigned before the keyboard is plugged in, changed later, or forgotten.
- The layout prompt can be dismissed, and a device can be marked **Never for this one** — useful for mice and receivers, which show up as keyboard devices and would otherwise trigger the prompt whenever they send a key.
- `HKL` values are handled as unsigned 32-bit throughout. Upstream uses `IntPtr.ToInt32()` and `Int32.Parse`, which happen to work on x64 because the handle comes back sign-extended, but are wrong for secondary layouts (US-International, Dvorak, custom layouts) whose handles look like `0xF0C1080C`.
- Layout names for secondary layouts are resolved through the registry's `Layout Id` values, with the culture display name as a fallback.
- Single instance, enforced with a mutex — two copies would fight over the layout on every keystroke.
- **Start with Windows** toggle in the tray menu.
- Optional logging to `%APPDATA%\RightKeyboard\log.txt`, which records the keyboard detected for each switch and whether the replay succeeded. Each line is dated, and at 5 MB the file is moved to `log.old.txt`, so at most about 10 MB of log is kept.
- Migrated from .NET Framework 4.8 to .NET 6 with an SDK-style project, so it builds with `dotnet build` and no Visual Studio targeting pack.

## Building

```
dotnet build RightKeyboard.sln -c Release
```

For a deployable binary:

```
publish.bat              framework-dependent, small, needs the .NET Desktop Runtime 6 or later
publish.bat standalone   self-contained single file, ~70 MB, needs nothing installed
```

Both write to `publish\RightKeyboard.exe`.

## Installing

Drop the executable somewhere permanent and enable **Start with Windows** from the tray menu, or put a shortcut in `shell:startup`. Unlike the original, the configuration does not live next to the executable, so moving or updating it does not lose your mappings.

## Configuration

`%APPDATA%\RightKeyboard\config.json`:

| Key | Default | Meaning |
| --- | --- | --- |
| `FixFirstKeystroke` | `true` | Install the low level hook that swallows and replays the first keystroke after a pause. |
| `ArbitrationIdleMs` | `250` | A keystroke this long after the previous one may come from another keyboard, so it is held back until the device is known. Raise it if the first character is still occasionally wrong, lower it if typing feels interrupted. |
| `PromptForUnknownDevices` | `true` | Ask which layout to use the first time an unmapped keyboard is typed on. |
| `LoggingEnabled` | `false` | Write diagnostics to `log.txt`. |
