# GlideDesk 0.1.0 preview

Use one keyboard and mouse across up to five computers on a trusted network. Each computer keeps its own display. No account or cloud connection is needed.

## Open the app

- **Windows x64** — Extract the ZIP and launch `GlideDesk.exe` as a standard user. This preview has no publisher signature. If Windows asks about network access, allow only the trusted private network you intend to use.
- **Linux x64** — Extract with `tar -xzf GlideDesk-linux-x64.tar.gz` and run `./GlideDesk/GlideDesk` from a graphical X11 session. The app uses X11, XTest, fontconfig and the standard desktop libraries. On Ubuntu, the XTest package is `libxtst6`. Native Wayland sessions are unsupported.
- **Mac** — Extract the archive for your processor and move GlideDesk.app into Applications. This build is ad hoc signed, has no Apple notarization and has not been tested on a Mac. macOS may block it. Grant Accessibility and Input Monitoring access in System Settings → Privacy & Security, allow Local Network access if prompted, and relaunch.

## Pair by computer name

1. On the computer with the physical keyboard and mouse, select **Host**. Check the network adapter, then click **Start sharing**. The name to look for appears in the Connection panel.
2. On the other computer, select **Join**. Select the host under **Nearby computers** and click **Connect**. A single available host is preselected. Only computers actively hosting GlideDesk appear.
3. Compare **all eight groups** of the pairing code on the two screens. Only choose **Codes match** on both if they match exactly and you trust the other computer. A host with access can use your applications and type commands. Decline unexpected requests.
4. The first computer joins on the right. To change this, select its screen on the host, then choose another edge. To reserve a position before connecting, click an empty edge. You can also swap two connected screens.
5. Hold the pointer against that edge for 140 ms. The keyboard follows. Come back through the same edge. Release held keys and buttons before crossing.

**Ctrl + Alt + Esc** on the host returns control immediately. On the receiving computer it ends the connection. On a Mac use **Control + Option + Esc**. Use **Pause** to keep the cursor local while gaming. Use **Stop sharing** or close the app to end the session. A new connection needs fresh approval.

## Privacy and troubleshooting

- Discovery sends a GlideDesk request by UDP on local IPv4 networks. A hosting computer replies with its computer name. Device names are hints only. Confirm the code on both screens.
- If a host is missing, try **Refresh**. Check that the selected network adapter is on the same subnet. Guest Wi-Fi, VPNs and client isolation can block discovery. Choose **Enter an IP address instead** to use the address shown on the host. Discovery uses UDP 41873 and pairing and input use TCP 41873. Keep these ports off the public internet.
- **Share text clipboard** starts off. Enable it on both machines to transfer up to 64 KiB of text when you switch. This can include passwords or other sensitive data. Leave it off unless you intend to share the current text. File and image transfer are unsupported.
- Use the same keyboard layout on both computers for consistent results. The app maps physical keys. Some special keys, system shortcuts, games and elevated windows may ignore remote input. Lock screens and secure prompts are outside the supported desktop.
- Each desktop is treated as one rectangle. Restart the session after a display change. Pairing and layout are session-only. Edge delay, speed and corner protection are saved locally.
