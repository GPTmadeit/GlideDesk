# GlideDesk

Use the keyboard and mouse on one Windows, Linux or Mac computer to control up to four others on a trusted IPv4 network. Each computer keeps its own display.

[Download a preview build](https://github.com/GPTmadeit/GlideDesk/releases) · [Setup and troubleshooting](QUICKSTART.md)

![Two computers connected side by side in GlideDesk](docs/layout.png)

## Connect by name

Choose **Host → Start sharing** on the computer with your keyboard and mouse. On the other computer choose **Join**, select the nearby host, and click **Connect**. Verify all eight groups of the code on both displays before approving the connection.

![Selecting a nearby host without entering its IP address](docs/nearby.png)

Hold the pointer at the assigned edge to switch. Cross back to return. Press **Ctrl + Alt + Esc** on the host for an immediate return, or press it locally on a receiving computer to disconnect it. On macOS use **Control + Option + Esc**.

- Place a computer on any of four edges. Select two connected screens to swap them.
- Adjust pointer speed and edge delay. Protect corners and pause switching without having to reconnect.
- A status strip on the host identifies the computer receiving input. Select a connected screen to see round-trip latency.
- Share plain text on switch only when both computers enable it. The clipboard starts off and is limited to 64 KiB per transfer.

## Platform status

| Package | Native desktop | Preview validation |
| --- | --- | --- |
| Windows x64 | User32 hooks and SendInput | Windows 11 launch, desktop bounds, protocol and simulated routing tests. Physical two-PC input remains unverified. |
| Linux x64 | Xorg grabs and XTest | Two GUI instances on isolated X11 displays and network namespaces, including discovery, pairing, keyboard, mouse, scrolling and return. No native Wayland support. |
| macOS Apple silicon and Intel | Core Graphics event taps and posting | Cross-built with ad hoc signatures. No Mac runtime test or Apple notarization. |

This preview has no background service, cloud account, saved pairing credentials, file transfer or support for secure desktops. It treats each computer’s displays as a bounding rectangle. Reconnect after changing display geometry.

## Trust model

GlideDesk announces availability in response to local discovery requests while sharing is active. The UDP discovery name is unauthenticated. The connection uses TLS with a fresh self-signed identity per session at each endpoint. The first 128 bits of the joint certificate fingerprint are displayed in eight groups. Both ends require manual confirmation before input is accepted. Check every group. Anyone you approve as the host can operate applications, access data and type commands on your computer.

Input is forwarded during remote focus. The receiver tracks depressed keys and buttons to release them on return or disconnection. A heartbeat stops an unresponsive connection. Host input hooks and the receiver operate with the signed-in user's permissions. See [QUICKSTART.md](QUICKSTART.md) for ports, clipboard behavior and limitations. This preview has not had an independent security audit.

## Development

Install the .NET 10 SDK and a graphical desktop for your platform.

```sh
dotnet build GlideDesk.csproj -c Release
dotnet run --project GlideDesk.csproj
dotnet run --project Tests/Checks.csproj -c Release
```

The checks use loopback TCP and UDP port 41873. They cover all four edges, drag and corner guards, the emergency chord, keyboard maps, protocol bounds, paired TLS connections, opt-in text, rejection and disconnect cleanup. The optional native Linux input test is deliberately restricted to disposable display 187. Run it only on a dedicated test machine with Xvfb, XTest and xdotool installed.

```sh
env -u WAYLAND_DISPLAY XDG_SESSION_TYPE=x11 GLIDEDESK_TEST_XVFB=yes \
  xvfb-run -n 187 -s "-screen 0 1024x768x24 -nolisten tcp" \
  dotnet run --project Tests/Checks.csproj -c Release -- x11
```

## Package

Use Python 3.11 or newer and a fresh output directory. The packaging script uses the .NET SDK to build self-contained executables, prepares archives with third-party notices, and writes SHA-256 checksums.

```sh
python package.py --rid win-x64 --out .artifacts/windows
python package.py --rid linux-x64 --out .artifacts/linux
python package.py --rid osx-arm64 --out .artifacts/mac-arm
python package.py --rid osx-x64 --out .artifacts/mac-intel
```

Omit `--rid` to build all four packages. For Mac builds the script uses native `codesign` on macOS or [rcodesign](https://github.com/indygreg/apple-platform-rs) on other systems. Use `--signer` to specify its path. Ad hoc signing does not establish a publisher identity. Check both architectures on real Macs before deployment.

Third-party licenses are in [Notices](Notices).
