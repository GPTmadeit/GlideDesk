# GlideDesk 0.3.0

Use one keyboard and mouse across up to five computers on a trusted network. Each computer keeps its own display. No account is needed. Install this version on every computer and pair once when upgrading from 0.1.0.

## Open the app

- **Windows x64** — Extract the ZIP to a permanent, user-writable folder and launch `GlideDesk.exe` as a standard user. This build has no publisher signature. If Windows asks about network access, allow only the trusted private network you intend to use.
- **Linux x64** — Extract with `tar -xzf GlideDesk-linux-x64.tar.gz` and run `./GlideDesk/GlideDesk` from a graphical desktop with fontconfig and the standard desktop libraries. X11 sessions use XTest (`libxtst6` on Ubuntu). For Wayland, follow the instructions below.
- **Mac** — Extract the archive for your processor and move GlideDesk.app into Applications. This build is ad hoc signed, has no Apple notarization and relies on user-granted permissions. macOS may block it. Grant Accessibility and Input Monitoring access in System Settings → Privacy & Security, allow Local Network access if prompted, and relaunch.

## Wayland setup

GlideDesk detects the desktop session automatically. Run the same Linux build on X11 and Wayland. For Wayland you need **XWayland** for the app window, **libei.so.1** for input and **xdg-desktop-portal** with your desktop’s matching backend. For example, on Ubuntu 24.04 with GNOME the relevant packages are `xwayland`, `libei1`, `xdg-desktop-portal` and `xdg-desktop-portal-gnome`. Launch GlideDesk as your normal desktop user.

| This computer | Required desktop capability |
| --- | --- |
| Host | [InputCapture](https://flatpak.github.io/xdg-desktop-portal/docs/doc-org.freedesktop.portal.InputCapture.html) with keyboard, relative pointer, pointer barriers and EIS |
| Join | [RemoteDesktop](https://flatpak.github.io/xdg-desktop-portal/docs/doc-org.freedesktop.portal.RemoteDesktop.html) version 2 or newer with EIS, keyboard and absolute pointer regions |

1. Click **Start sharing** or **Connect**. The desktop may ask to capture input on the host or allow remote interaction on the receiving computer. Approve both the keyboard and pointer for the role you chose. GlideDesk does not request a video stream.
2. Complete pairing as described below. Your desktop decides whether it can remember permission. If it asks again at sign-in, approve the desktop prompt to finish reconnecting. Saved computer pairings are separate from these permissions.
3. Use **Disconnect** on the receiving computer or stop the session from the desktop’s sharing controls. On a Wayland receiver, **Ctrl + Alt + Esc** works while the GlideDesk window has focus. On the host it works while controlling a peer.

We tested both roles with GNOME 46 in isolated virtual desktops. Support depends on the compositor and portal backend. A computer may support just one role. If a required portal is missing, install the corresponding desktop backend and sign in again, or choose an X11 session if your desktop provides one. Reconnect after changing the display layout. A desktop can reserve shortcuts and may require fresh approval after a session ends.

## Pair by computer name

1. On the computer with the physical keyboard and mouse, select **Host**. Check the network adapter, then click **Start sharing**. The name to look for appears in the Connection panel.
2. On the other computer, select **Join**. Select the host under **Nearby computers** and click **Connect**. A single available host is preselected. Only computers actively hosting GlideDesk appear.
3. Compare **all eight groups** of the pairing code on the two screens. Only choose **Codes match** on both if they match exactly and you trust the other computer. A host with access can use your applications and type commands. Decline unexpected requests. Keep **Remember this computer and reconnect** selected on both ends and **Start GlideDesk when I sign in** on each computer for automatic startup.
4. The first computer joins on the right. To change this, select its screen on the host, then choose another edge. To reserve a position before connecting, click an empty edge. You can also swap two connected screens.
5. Hold the pointer against that edge for 140 ms. The keyboard follows. Come back through the same edge. Release held keys and buttons before crossing.

**Ctrl + Alt + Esc** on the host returns control immediately. On the receiving computer it ends the connection. Focus GlideDesk first on Wayland. On a Mac use **Control + Option + Esc**. Use **Pause** to keep the cursor local while gaming. Closing the app ends current input and preserves the session for the next launch.

## Reconnection

GlideDesk resumes the last active role after desktop sign-in. You can start either computer first. If the network is not ready, the app waits. The host remembers the selected network adapter, and the receiving computer can find it again after an IP change. Your keyboard and mouse stay local until you cross a connected edge.

- **Stop sharing** on the host or **Disconnect** on a receiving computer suspends automatic resumption. Start or connect again to resume.
- **Settings → Start GlideDesk at sign-in** controls startup for your account. Disable it before moving or uninstalling the app. The OS can also disable login items.
- **Settings → Remembered computers → Forget** revokes that computer's saved access and ends any active connection with it. To pair again, disconnect and connect manually. Confirm a fresh code on both screens.
- If you change network adapters, stop the saved session and select the new adapter. If a computer was renamed and its address changed, use a fresh manual connection. Confirm the new code if the identity changed.

## Updates

GlideDesk checks the latest release on GitHub after launch. Use **Settings → Check for updates** for a manual check. Click **Download update** when offered. The app verifies the publisher signature and package digest before replacing the app and keeps the previous copy beside it. Quit and reopen GlideDesk to finish. If the app folder is read-only, install manually from [GitHub Releases](https://github.com/GPTmadeit/GlideDesk/releases/latest). Updating leaves your local pairings in place.

## Local data

User settings, saved device records and identity.bin are stored in the GlideDesk folder under the user account's local application data. The usual locations are %LOCALAPPDATA% on Windows, ~/.local/share on Linux, and ~/Library/Application Support on macOS. Keep identity.bin private. Windows protects it with current-user DPAPI. Linux and macOS restrict it to the owner. Never transfer it to a second computer. Wayland may also save per-role desktop permission tokens in `capture.token` and `remote.token`. Keep those files private. Manage saved permissions through your desktop settings.

If the identity is lost, forget the affected computer on both sides before pairing again. To start fresh after a corrupt settings file, close the app and move its local data folder to a private backup location. The next launch creates a fresh profile. Revoke old pairings on the other computers.

## Privacy and troubleshooting

- Discovery sends a GlideDesk request by UDP on local IPv4 networks. A hosting computer replies with its computer name. Device names are hints only. Confirm the code on both screens.
- If a host is missing, try **Refresh**. Check that the selected network adapter is on the same subnet. Guest Wi-Fi, VPNs and client isolation can block discovery. Choose **Enter an IP address instead** to use the address shown on the host. Discovery uses UDP 41873 and pairing and input use TCP 41873. Keep these ports off the public internet.
- **Share text clipboard** starts off. Enable it on both machines to transfer up to 64 KiB of text when you switch. This can include passwords or other sensitive data. Leave it off unless you intend to share the current text. File and image transfer are unsupported.
- Use the same keyboard layout on both computers for consistent results. The app maps physical keys. Some special keys, system shortcuts, games and elevated windows may ignore remote input. Lock screens and secure prompts are outside the supported desktop.
- Each desktop is treated as one rectangle. Restart the session after a display change. Edge delay, speed and corner protection are saved locally.
