# GlideDesk

Use a single keyboard and mouse across **up to five computers**. Move the pointer through a screen edge to control another computer. Pair once and GlideDesk can reconnect after you sign in, even if the host's IP address changes.

[![Desktop checks](https://github.com/GPTmadeit/GlideDesk/actions/workflows/verify.yml/badge.svg)](https://github.com/GPTmadeit/GlideDesk/actions/workflows/verify.yml)

[Latest release and checksums](https://github.com/GPTmadeit/GlideDesk/releases/latest) · [Setup and troubleshooting](QUICKSTART.md) · [Building and publishing](BUILDING.md)

![GlideDesk host controlling a second computer to its right](docs/layout.png)

## Download

| Platform | Portable download | Requirements |
| --- | --- | --- |
| Windows | [Windows x64](https://github.com/GPTmadeit/GlideDesk/releases/latest/download/GlideDesk-win-x64.zip) | Standard desktop session |
| Linux | [Linux x64](https://github.com/GPTmadeit/GlideDesk/releases/latest/download/GlideDesk-linux-x64.tar.gz) | [Wayland with desktop portals](QUICKSTART.md#wayland-setup) or X11 with XTest |
| macOS | [Apple silicon](https://github.com/GPTmadeit/GlideDesk/releases/latest/download/GlideDesk-osx-arm64.zip) · [Intel](https://github.com/GPTmadeit/GlideDesk/releases/latest/download/GlideDesk-osx-x64.zip) | macOS 14 or newer, Accessibility and Input Monitoring |

GlideDesk includes its own .NET runtime. Extract it to a permanent, user-writable folder before pairing. Windows builds have no publisher signature. Mac builds are ad hoc signed and lack Apple notarization.

**New in 0.3.0** — Wayland computers can host or join. GlideDesk uses [desktop portals](QUICKSTART.md#wayland-setup) and [libei](https://libinput.pages.freedesktop.org/libei/api/group__libei.html) for input, including in native Wayland applications. The GlideDesk window requires XWayland. Approve keyboard and pointer access when your desktop asks. The desktop may ask again after sign-in, even for a remembered computer. Version 0.2.0 pairings carry over.

**Upgrading from 0.1.0?** Download the new release on each computer and pair again once. Version 0.1.0 had no persistent identity or built-in updater. Both ends need 0.2.0 or newer.

## Connect by name

1. On the computer with the keyboard and mouse, choose **Host → Start sharing**.
2. On each other computer, choose **Join**, select the host under **Nearby computers**, then click **Connect**. If discovery is blocked, enter the host address manually.
3. Compare all eight groups of the verification code on both screens. Approve only if they match and you trust the other computer. Leave **Remember this computer and reconnect** checked on both ends. Choose **Start GlideDesk when I sign in** on each computer you want to start automatically.
4. On the host, click a connected screen and choose its physical position. Hold the pointer at that edge for 140 ms to switch. Cross back through the same edge to return.

![GlideDesk showing a nearby computer by name](docs/nearby.png)

| Action | Control |
| --- | --- |
| Return to the host immediately | **Ctrl + Alt + Esc** on the host, or **Control + Option + Esc** on a Mac |
| End remote control locally | **Disconnect** or the same shortcut on the receiving computer. On Wayland, focus the GlideDesk window first |
| Keep the pointer on the host temporarily | **Pause** |
| Adjust switching | Edge delay, pointer speed and corner protection in the side panel |
| Move or swap screens | Click one connected screen, then another position |
| Revoke a computer's access | **Settings → Remembered computers → Forget** |
| Install a newer release | **Settings → Check for updates → Download update**, then reopen GlideDesk |

## Reconnection and updates

GlideDesk remembers each approved computer's certificate, connection direction and screen edge. At desktop sign-in it can restore the last active session. If the host starts later, the other computer waits and retries. A new device using the same name or IP address cannot inherit approval. **Stop sharing** or **Disconnect** ends automatic resumption until you connect again. Closing an active app preserves the last session for the next launch.

![GlideDesk settings showing sign-in, remembered computers and update controls](docs/settings.png)

GlideDesk checks GitHub Releases after launch. Installing a download requires your action. The app verifies a signed release manifest and checks the SHA-256 digest of the platform archive before replacing the portable application. The old copy is retained in a versioned directory beside the app. If replacement is blocked, use the instructions displayed in Settings or install manually from [Releases](https://github.com/GPTmadeit/GlideDesk/releases).

## Privacy and trust

- Use a trusted local network. An approved host can operate applications and type commands on your computer. Revoke access before selling or transferring a device.
- Discovery uses UDP 41873 and reveals the host's computer name. Connection traffic uses mutually authenticated TLS on TCP 41873. The initial manual verification binds the two self-signed identities. Names and network addresses alone grant no access.
- Windows protects the saved private identity with current-user DPAPI. Linux and macOS store it in an owner-only file. Keep it private and never copy it between devices. See the [storage and recovery guide](QUICKSTART.md#local-data).
- Text sharing starts off and requires both computers to opt in. Switching can transfer up to 64 KiB of text, including sensitive clipboard contents.
- Input and clipboard data travel between the connected computers. GitHub receives requests for release information and downloads. Local control works without internet access.

## Scope and testing

Each computer keeps its own display. GlideDesk handles mouse motion, clicks, scroll wheels and physical keyboard input. Each desktop is treated as one bounding rectangle. Use matching keyboard layouts and reconnect after display changes.

Wayland requires InputCapture on the host and RemoteDesktop v2 or later on the receiver, with EIS support for each role. Some desktops lack one or both capabilities. Pre-login control, secure desktops, file transfers and clipboard images are unsupported. Applications requiring elevated privileges or exclusive input may ignore events.

The [automated checks](https://github.com/GPTmadeit/GlideDesk/actions/workflows/verify.yml) cover paired TLS, rejection, saved trust, connection loss, identity changes and input routing on Windows, Linux and macOS. Additional end-to-end checks used isolated Linux X11 desktops and two GNOME 46 Wayland sessions. Other Wayland compositors have not been verified. The macOS workflow builds both processor variants and smoke-tests the Apple silicon app. Physical mixed-OS desk testing and independent security review remain outstanding.

Third-party license notices ship with each archive and are available in [Notices](Notices).
