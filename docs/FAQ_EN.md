# DX Manager Frequently Asked Questions

> Windows v3.5.0
> Covers Native DeX, a 30-second reconnect window, experimental 120 FPS and optional AI detection. Some pictures show the earlier UI.

[English user guide](USER_GUIDE_EN.md) · [Korean FAQ](FAQ_KO.md)

## Q1. A small screen (secondary display) remains on the phone.

This item describes simulated secondary-display mode. Native DeX and single windows use different display paths.

Android's virtual-display setting may remain if DX Manager is terminated
forcibly, or if the USB or wireless connection is completely lost before the
cleanup command can be sent. DX Manager removes this setting automatically
when it exits normally.

For a normal exit, keep the phone connected and use **Stop DeX**, press
`Left Alt+F8`, or right-click the DX Manager tray icon and select **Exit**.
Wait for cleanup before disconnecting USB or wireless ADB.

If the screen remains, remove it on the phone as follows:

1. Open **Developer options**.
2. Select **Simulate secondary displays**.
3. Select any resolution once, even if **None** is already selected.
4. Open **Simulate secondary displays** again and select **None**.

Selecting **None** first may not clear a stale display. The resolution-then-None
sequence forces Android to refresh the overlay setting, after which the
remaining virtual screen disappears.

If the bundled official **DX Companion app** is installed and verified under
**Settings > Companion**, the leftover display can also be
removed from the main app, Quick Settings tile, or home-screen widget. DX
Companion app can also
turn off Developer options **Stay awake** after an interrupted session. See the
[English user guide](USER_GUIDE_EN.md#12-dx-companion-optional) for full
installation and usage details.

<p align="center">
  <img src="images/en/simulate-secondary-display-en.png" width="45%" alt="Simulate secondary displays in Developer options">
  <img src="images/en/simulate-secondary-display-options-en.png" width="45%" alt="Simulate secondary displays selection menu">
</p>

## Q2. Why use Force-stop selected app when launching Samsung Internet automatically?

DX Manager closes Samsung Internet before creating a new Native DeX display to avoid duplicate browser windows, even without a startup app. It skips this extra step when reconnecting to an existing display or when Samsung Internet is already running as the startup app of a single window on that phone.

On some systems, Korean/English input switching may stop working if Samsung
Internet is already running on the phone and is reopened on the DeX display.
When **Force-stop selected app** is enabled, DX Manager first stops the
existing Samsung Internet process on the phone and then launches it again on
the DeX display, avoiding this issue.

This does not delete browser data or bookmarks, but unsaved text and work in
progress may be lost. Enable it for other apps only when needed.

## Q3. Which device is used when two or more phones are connected?

DX Manager 2.0 manages multiple physical phones simultaneously. When two or
more phones have been detected, select the target from the device list on the
left. Each phone has independent DeX, Single-Window, connection, Companion app,
and file-transfer state, so starting or disconnecting one phone does not
replace another phone's active session.

USB and wireless ADB entries belonging to the same physical phone are merged.
The saved USB/Wi-Fi policy for that phone decides which transport DX Manager
uses; it does not silently fall back to the other connection. With only one
phone detected at startup, the device list is hidden and appears when a second
phone is found.

## Q4. Parts of the DeX interface are clipped below 1600×900.

Samsung DeX has a standard minimum resolution of 1600×900. DX Manager can
create smaller virtual resolutions, but some DeX elements may not adapt to
the smaller screen. For example, the top of the app drawer may be clipped.

Apps themselves may still work, but 1600×900 or higher is recommended for the
complete DeX interface. This is a Samsung DeX limitation at low resolutions;
DX Manager is not cropping the image.

## Q5. The desktop icons and wallpaper changed after adjusting resolution or DPI.

Samsung DeX may choose different scaling and layout profiles for different
resolution and DPI combinations. Even at the same resolution, changing DPI
can alter icon size, widget placement, and whether desktop items can be
edited. The wallpaper may also be stored separately for each profile.

Therefore, a different desktop after changing settings does not necessarily
mean that DX Manager selected the wrong virtual display. For the most stable
layout, choose the resolution and DPI combination you normally use and arrange
the desktop under that combination.

## Q6. The Recents screen looks wrong and I cannot return to Desktop 1.

This item describes simulated secondary-display mode. Native DeX and single windows use different display paths.

With some resolution and DPI combinations, the desktop selector in Recents
may be misaligned after DeX starts for the first time. To recover:

1. On the Recents screen, select the **+** button inside the monitor image to
   create a new desktop.
2. Select **Desktop 1**, which may be only partly visible at the left edge.

Once the normal screen returns, the problem generally does not recur during
the same DeX session. The layout and names may differ by Samsung firmware and
One UI version.

## Q7. Why can DPI not be set below 120?

DX Manager keeps its input minimum of 120, based on the existing simulated-display creation boundary. This is not a claim that every internal Samsung native setting has that minimum.

For supported1600×900/1920×1080 and a verified matching Companion app, Native DeX prepares initial DPI of at least 160. A lower requested value such as 150 is then applied as density only, without a resolution change. The saved 150 request is preserved. Other combinations use the documented compatible path; an unconfirmed result stops startup with diagnostic evidence.

## Q8. The scrcpy-server transfer speed in the log is lower than usual.

A line such as the following reports the momentary rate calculated while
scrcpy sends the small `scrcpy-server` file to the phone:

```text
scrcpy-server: 1 file pushed, 0 skipped. 42.9 MB/s
```

Because the file is small and the transfer completes very quickly, the value
can vary significantly. It is not an exact measurement of the USB link or the
subsequent video-streaming speed. A low number by itself does not indicate a
connection failure.

If the DeX display also stutters, or direct scrcpy runs consistently show low
values, try another data-capable USB cable and another USB port on the PC. A
charging-oriented or poor-quality cable may be the cause.

## Q9. Wireless ADB connection or automatic reconnection fails.

To stop wireless retries, select the phone in Settings → Connection and choose USB. This keeps the saved address.
To clear the address, choose Reset wireless connection below the encrypted connection option and confirm. DX Manager switches that phone to USB. Android pairing, app profiles and other phones are unchanged.

Check the following in order:

- Confirm that the PC and phone are on a local network where they can
  communicate directly.
- Check guest Wi-Fi, AP/client isolation, VLAN rules, and corporate firewalls.
- Make sure the pairing port is not being confused with the connection port.
- Check whether the phone's IP address has changed.
- If automatic mDNS discovery is blocked, enter the current connection port
  shown on the Wireless debugging screen; do not reuse the pairing port.
- After restarting the phone, prepare wireless ADB over USB again.
- Pair Android 11+ wireless debugging again when necessary.

If the wireless address appears in `adb devices` as `offline`, disconnect and
reconnect it. Using the same Wi-Fi name does not by itself guarantee that
devices can communicate with each other.

## Q10. The device status is unauthorized or offline.

`unauthorized` means that the phone has not approved the PC's ADB key. Turn on
the phone screen and approve the RSA debugging prompt. If the prompt does not
appear, revoke USB debugging authorizations and reconnect the cable, or turn
USB debugging off and on again.

`offline` means that the device is listed but cannot accept ADB commands.
Check the cable, USB port, or wireless network and reconnect. If a USB device
continues to be missing, also check the Samsung USB driver and the phone's
**Auto Blocker** setting.

## Q11. Why is right Shift corrected to left Shift?

The physical right Shift delivery problem was reproduced with scrcpy 4.0/SDL3
for Windows: Windows detected the key, but Android did not receive it. The same
behavior was not observed with scrcpy 3.3.4/SDL2.

For compatibility with SDL3-based scrcpy 4.x clients, DX Manager converts
right Shift to left Shift only while such a scrcpy window is active. Normal
Shift input remains available, but Android apps cannot distinguish the two
Shift sides during that session. The correction is not applied to other
Windows applications or SDL2-based scrcpy versions.

## Q12. What is the difference between device start delay and process timeout?

**Device start delay** is an intentional pause after DX Manager confirms the
phone's connection state and device name, but before it sends the actual DeX
or single-window start command. Its range is 0–60 seconds and the default is
1 second. A value of 0 starts immediately after connection confirmation.

**Process timeout** is the maximum time DX Manager allows an ADB or scrcpy
helper process to respond or create its window. A command that finishes
normally does not wait for the full timeout. The advanced default normally
does not need to be changed unless timeouts repeatedly occur on a slow PC or
device. A managed drag-and-drop file transfer is not limited to this duration;
large ADB pushes continue until they finish, fail, are canceled, or the session
ends.

## Q13. What happens if USB is unexpectedly disconnected during use?

Native DeX waits about 30 seconds after connection loss is detected. The same phone reconnecting within the grace cancels cleanup and reuses a surviving display. At expiry, its owned display is removed. Companion app cleanup timing does not control this grace.

Disconnection returns audio to the phone and releases Stay awake. An actual PC DeX viewer resume reapplies audio and existing power demand, with Bluetooth exceptions preserved. PC auto-start still follows your preference.

If the OS removes the owner/display first, it must be recreated. Simulated display keeps its existing Companion app delay; other single-window/transfer loss behavior remains. Another physical phone's session is isolated. Explicit Stop, application exit and Windows shutdown clean up immediately.

## Q14. What is the difference between Turn phone screen off and Stay awake?

**Turn phone screen off (`-S`)** turns off the phone's physical panel while a
scrcpy session is running. The DeX virtual display and scrcpy video continue
to operate while the phone screen is off.

**Stay awake** keeps Android active so that it does not sleep or interrupt the
connection during a session. If any DeX or single-window session requests
screen-off or stay-awake behavior, DX Manager manages it using the combined
state of all sessions. When all related sessions stop, or DX Manager exits
normally, it attempts to restore the phone screen and stay-awake state.

For Wi-Fi Native DeX on battery power, enable **Stay awake (`-w`)** before opening DeX to keep the session active with the phone screen off.

## Q15. The phone screen stays on while it is charging.

DX Manager restores the original **Stay awake (`-w`)** setting when
the DeX or single-window session, or the program itself, is closed normally.

If DX Manager exits abnormally, or exits while the phone is disconnected, it
may be unable to send the ADB command that restores this setting. Use either
of the following methods to recover:

- On the phone, open **Developer options** and turn off **Stay awake**.
- Reconnect the same phone to DX Manager, and then close the session or
  program normally.

This setting does not force the screen to remain on while the phone is running
only on battery power, but it may prevent the screen from turning off while
the phone is connected to USB or a charger.

## Q16. What is required on Windows 7, and why can DXManager.exe not be copied by itself?

DX Manager supports 64-bit Windows 7 SP1 with .NET Framework 4.6.2 or later.
32-bit Windows is not supported. On Windows 7/8.1, the Universal CRT update
required by the bundled legacy ADB and the Samsung USB driver may also be
needed.

.NET Framework 4.6.2 is not included with Windows 7 SP1 by default. It is the
intentional minimum target used to preserve compatibility with Windows 7 SP1
and offline or closed-network PCs. If it is missing, obtain the runtime from
the [official Microsoft download page](https://dotnet.microsoft.com/en-us/download/dotnet-framework/net462).
The page also provides an offline installer that can be downloaded on another
computer and transferred to the target PC.

.NET Framework 4.x releases are in-place updates. If 4.7.2 or 4.8 is already
installed, do not downgrade it or attempt to install 4.6.2 beside it. The same
DX Manager build runs using the newer installed 4.x runtime.

`DXManager.exe` depends on the following adjacent files and will not work
correctly when copied by itself:

- ADB and scrcpy executables under `tools`
- DX Manager's ADB file-transfer helper under `tools/adb-proxy`
- scrcpy DLLs and `scrcpy-server`
- Korean resources and configuration files
- License and third-party notice files

Keep the folder structure from the release ZIP and run the program from a
writable location where it can save settings, logs, and screenshots.

## Q17. How does drag-and-drop file transfer work?

Drop one or more files, or a complete folder, onto a running DeX or single-app
scrcpy window. With the default DX Manager file transfer enabled, content is
copied through a Windows 7 SP1 through 11-compatible path that preserves Korean, Japanese,
and other Unicode names. The default destination is `/sdcard/Download/`; it can
be changed under **Phone destination folder** under **Settings → Paths / ADB → File transfer paths → PC → phone file transfer**. The
destination must be below `/sdcard/` or `/storage/emulated/0/`.

Folders keep their top-level folder, subfolders, files, and empty folders.
Junctions, symbolic links, and other reparse points are skipped. A standalone
APK keeps scrcpy's install behavior, while an APK inside a dropped folder is
copied as a regular file.

The independent, movable status window shows the active item and up to four
waiting items, file size, elapsed time, completed/failed/waiting counts, and a
cancel button. It does not show a percentage or ETA because reliable byte
progress is not available on every supported Windows/ADB combination.

Existing phone files and folders are not overwritten. If the same name already
exists, DX Manager uses `name (1).ext`, `name (2).ext`, or `folder (1)`.
Canceling stops the active and waiting transfers for that scrcpy window and
also attempts to remove their temporary phone data. The button is briefly
disabled while the final name is committed.

## Q18. The DeX window is black on an older One UI version.

Native and simulated displays use different paths. The simulated path has been used on Android 16/One UI 8.x; current Native DeX testing uses a Galaxy S26 Ultra with Android 17/One UI 9.0. Other devices/older firmware are not all verified.

Choose another mode in Settings → Connection → DeX display mode, then stop/start DeX to compare. Results depend on device DeX support and firmware; a single window may be an alternative. Compare with HID keyboard/mouse disabled if those inputs are unstable. This is not a guarantee of support for that device.

## Q19. Why did ADB always show version 1.0.41, and what version is actually in use?

`Android Debug Bridge version 1.0.41` is a common ADB protocol banner and is
printed by many different platform-tools releases. It does not identify the
actual executable build.

DX Manager 1.1.0 reads the following `Version ...` line instead. The bundled
scrcpy ADB reports `37.0.0-14910828`, while the Windows 7/8.1 legacy ADB reports
`34.0.1-9979309`. A manually selected ADB displays its own corresponding
`Version ...` value.

## Q20. A banking or game app refuses to run, or its screen is black.

Some banking, game, streaming, and security-sensitive apps detect USB
debugging or Developer options and refuse to run. An app may also block
mirroring of protected or DRM-controlled content, or disallow virtual and
secondary displays.

This behavior is enforced by the app or Android security policy. DX Manager
does not bypass these restrictions.

## Q21. An app launched from DeX opens on the phone instead.

Some apps do not fully support multiple displays or reuse an existing instance
that is already running on the phone. Close the app completely on the phone and
launch it again from DeX, or try DX Manager's **Force-stop selected app** option.

If it still opens on the phone, the app may not support launching on a
secondary display and DX Manager may not be able to override that behavior.

## Q22. The mouse cannot leave the DeX window.

When **HID mouse (`-M`)** is enabled, scrcpy sends the mouse as if it were
physically connected to Android, so the pointer is captured by the scrcpy
window. Press left `Alt` to release or recapture it temporarily.

To move the pointer freely between Windows and DeX, disable HID mouse and
reopen the DeX or single-app window. In this mode the mouse behaves more like
touch input than a regular hardware mouse. For example, a side button may open
Recent Apps and holding the left button may act as a touchscreen long press.

## Q23. Why is the Companion install or permission button disabled?

Select the target phone in **Settings → Companion** and refresh the app status. Authorize USB debugging, then select **Install app** or **Update app**. The **Grant permission** button is disabled once the permission has been granted. The app status explains any problem verifying the APK.

DeX, single windows, HID input, manual Enter switching, screenshots and PC-to-phone transfer work without the Companion app. Install the shared **DX Companion 3.0.0** for phone-to-PC transfers, cleanup on the phone and AI app detection. Use **Grant permission** after a manual installation or reinstall to set up cleanup permission.

To remove a leftover simulated display, select Developer options → Simulate secondary displays → None. Use the Companion app's phone cleanup for Native DeX.

## Q24. DX Companion app cannot send a file or folder to the PC.

Start DX Manager, connect the target phone and open the Companion app's **File transfer** tab. Check that the PC is ready to receive files. If the app is waiting for a connection, check its version and status under **Settings → Companion**.

In Gallery or My Files, use Share and choose **Send to DX Manager** (DX Companion). To send a folder, use the Companion app's folder picker in its transfer tab. File transfer works without accessibility permission.

The default destination is **Downloads → DX Manager → phone name**. To change it, expand **Phone → PC file transfer** under **Settings → Paths / ADB → File transfer paths** and set **PC receive folder**. Matching names receive `(1)`, `(2)` and so on. If a connection drops during a transfer, reconnect and send the item again.

## Q25. What is the difference between Native and simulated DeX?

Native uses the phone’s Samsung DeX environment and is the fresh default. Simulated display keeps the existing creation path and experimental 120 FPS. Choose in Settings → Connection, then stop/start DeX. App/device UI, bounds and compatibility may differ.

Starting Native DeX automatically removes simulated secondary displays configured on the phone. Virtual displays created by scrcpy remain available.

## Q26. Does selecting 120 FPS change my saved DeX mode?

No. Your selected DeX mode stays the same.

At 120 FPS, Turn phone screen off covers the phone with a black screen in Native DeX. Simulated displays and standalone windows need the phone screen on at 120 FPS.

Native DeX and single windows on the same phone share the 120 Hz setting.

## Q27. How do I enable automatic Enter rules for AI apps?

Turn on **Settings → Keyboard → AI app automatic line breaks** in DX Manager, then select the switches you want for ChatGPT, Claude, Gemini and Grok. The Gemini switch applies to the app and web app.

On the phone, open **DX Companion app → Settings → App switch detection card → Open Accessibility settings → Installed apps → DX Companion → On**. Without app switch information, Enter works as usual.

For manual switching, enable **Switch Enter / Shift+Enter** and press Scroll Lock in the scrcpy window. Each press switches between ordinary Enter and Shift+Enter. Only one of the two options can be on. New settings enable manual switching and leave AI app automatic line breaks off.

## Q28. Why does Native DeX disappear with Never selected in Companion app?

Companion app timing controls simulated-display cleanup. Native DeX uses its separate grace of about 30 seconds after loss is detected. Android/Samsung lock or ADB-service handling can remove it earlier. A lost display is recreated on reconnect; indefinite retention or full-grace survival is not guaranteed.

## Q29. What happens to audio and Bluetooth after disconnection?

When the Native DeX connection drops, sound returns to the phone and Stay awake is released. An active Bluetooth audio route is kept. Reopening the DeX window reapplies the session's audio and power settings.

To restore the Bluetooth device used before DeX started, expand **Settings → Connection → Native DeX** and enable **Keep Bluetooth audio when starting Native DeX**. To stop scrcpy from forwarding sound to the PC, add `--no-audio` under **Advanced options** and restart the session.

## Q30. Are logs saved automatically?

Enable automatic saving under Settings → Diagnostics → Open session log. Off for fresh settings, preserving an existing saved choice. Enabled logs go under the app logs folder. Disabling keeps existing files and current in-memory history. Review device/path/app-title metadata before sharing.

## Q31. Where can I see the actual FPS?

Open **Settings → Diagnostics → Open log window**. Focus the scrcpy window and press left `Alt+I` to display FPS in the log. Press it again to turn the counter off.

## Q32. What happens if the start app is set to None in single-window mode?

A single window needs an app to start. Select **Load app list**, then choose the app. Saved app profiles are shared by Window 1–3 on the same phone. DeX can start its desktop with **None** selected.

## Q33. Why is DX Manager still running after I close the window?

Closing the window moves DX Manager to the system tray. Double-click the tray icon to reopen it. To exit completely, choose **Exit** in the tray menu or use the default exit shortcut, left `Alt+F8`.

## Q34. Can I use DX Manager offline?

The extracted portable app can connect over USB without internet access. Wi-Fi ADB uses the local network connection between the PC and phone.

## Q35. Why does the mouse move in another window while mirroring?

If the mouse moves on the DeX desktop or in another app window while you’re mirroring, turn off HID mouse in the mirroring tab and restart mirroring.
