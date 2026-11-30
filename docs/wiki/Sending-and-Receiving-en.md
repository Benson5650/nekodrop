# Sending and receiving

[简体中文](Sending-and-Receiving) · English

## Opening nekodrop

- Click the purple cat in the tray, or press the global shortcut (**Win+Shift+D** by default; change it in Settings → General → Global shortcut).
- The panel pops up at the bottom right and hides when you click elsewhere. Nearby devices show on the **Radar**, or switch to **List**.

## iPhone / Mac → PC (receiving)

1. Make sure the AirDrop logo at the top left of the panel is coloured (receiving is on). Grey means receiving is off; click it and choose **Everyone**.
2. On the iPhone: Control Center → AirDrop → **Everyone for 10 Minutes**. (If the PC has an Apple ID identity, Contacts Only works too; see [Apple ID and Contacts Only](Apple-ID-Contacts-Only-en).)
3. On the iPhone, tap Share → AirDrop and pick your PC's name.
4. The PC shows a notification "XXX wants to AirDrop". Click **Accept** (or **Always accept** so that device isn't asked again).
5. Files go to `Downloads\nekodrop` by default; change it in Settings → General → Save received files to. Photo notifications include a large preview and **Copy to clipboard**.

**Who can send to me**: click the AirDrop logo at the top left and choose **Receiving Off**, **Contacts Only** (experimental) or **Everyone**, just like on an iPhone.

**Auto-accept**: Settings → Network has three levels: **Off** (ask every time), **Contacts** (your own devices and people in your contacts are accepted without asking; needs an Apple ID identity) and **Everyone** (accept from every device).

**Photo format**: under "Photo & video format" in Settings, choose **Compatible** (the iPhone converts to JPG / H.264 before sending) or **Original** (HEIC / HEVC). You can also turn on "Auto-create JPG for HEIC / Live Photos".

## PC → iPhone / Mac (sending)

Any of these:

- In File Explorer, **right-click a file → Send with nekodrop** (in the Windows 11 top-level menu, the classic menu and "Send to"), then pick a device.
- Select files in File Explorer and press **Win+Shift+D**.
- Use the Windows **Share** panel and choose nekodrop.
- Open the main panel, drag files in (or click **+ Add files**), then click a device on the radar; or drop files straight onto a device.

The receiver should have its screen on and unlocked, AirDrop on, and be near the PC.

**Cancelling a transfer**: click the device icon once while it's transferring; it turns into a red cross saying "Click again to cancel". Click again to cancel.

**What can't be sent**: folders can't be sent directly (zip them first), and two files with the same name can't be sent together. Any other regular file can be sent; there's no extension blacklist. See [File types](https://github.com/zheznanohana/nekodrop/blob/main/docs/FILE-TYPES.md).

## Differences in On-demand mode

If you use **Take the card when sharing** (or your card supports On demand only):

- The radar shows "On standby: the card is taken briefly when you send".
- When you send, nekodrop takes the card first, then looks for devices. **Windows loses Wi-Fi during this time.**
- When an iPhone nearby opens the AirDrop share sheet, the PC notices over Bluetooth and takes the card too, so the iPhone can see you.
- After a transfer, once it's idle for a while (90 seconds by default), the card goes back to Windows.

See [Modes](Modes-Concurrent-vs-On-Demand-en).

## History

The main panel shows **Received** and **Sent**; **All history** lets you search, resend, copy links or open files. Clearing history doesn't delete saved files.
