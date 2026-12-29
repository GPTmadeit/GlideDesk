# Developing GlideDesk

Use .NET 10 and a graphical desktop supported by the input backend. Run commands from the repository root.

```sh
dotnet build GlideDesk.csproj -c Release
dotnet run --project Tests/Checks.csproj -c Release
dotnet run --project GlideDesk.csproj
```

The test program uses loopback TCP and UDP port 41873, temporary identities and simulated desktop input. Its optional X11 check generates real events on a disposable display. Use an isolated test environment with Xvfb, XTest and xdotool.

```sh
env -u WAYLAND_DISPLAY XDG_SESSION_TYPE=x11 GLIDEDESK_TEST_XVFB=yes \
  xvfb-run -n 187 -s "-screen 0 1024x768x24 -nolisten tcp" \
  dotnet run --project Tests/Checks.csproj -c Release -- x11
```

## Check Wayland input

The standard tests exercise desktop selection, multi-monitor barriers, protected corners, pausing and role-specific restore tokens without opening a portal. A live check needs two disposable graphical desktop sessions. The Linux application dynamically loads `libei.so.1` on Wayland. Follow [Wayland setup](QUICKSTART.md#wayland-setup) for the runtime dependencies.

1. Open GlideDesk on each desktop. Decline the first permission request and check that the session stops.
2. Host on one desktop, join from the other, allow keyboard and pointer in both portal dialogs and confirm matching pairing codes.
3. Open a native Wayland text editor on the receiver. Check edge crossing, motion, typing, clicks, scrolling and return through the same edge. Check **Ctrl + Alt + Esc** on the host, then **Pause** and **Resume**.
4. End sharing from the desktop controls and verify the peer can no longer send input. Reconnect and check that the desktop’s decision about saving permissions is respected.

## Package portable builds

Use Python 3.11 or newer and a fresh output directory. The script builds the four self-contained packages, adds notices, and writes SHA256SUMS. On macOS the script signs with Apple's codesign. When cross-building for macOS it expects [rcodesign](https://github.com/indygreg/apple-platform-rs), configurable through `--signer`.

```sh
python package.py --out .artifacts/current
```

For a single target, pass `--rid win-x64`, `--rid linux-x64`, `--rid osx-arm64` or `--rid osx-x64`. The GitHub Actions workflow also packages and verifies both Mac targets on macOS. Confirm any downloaded artifacts belong to the intended commit and match their build logs.

## Publish a release

1. Update the project version and the Mac bundle version in package.py. Test the release, tag the corresponding commit with a three-part version such as v0.3.0 and use the same version on every target.
2. Collect the four final archive files in one directory. Generate SHA256SUMS from these exact archives. Do not edit an archive after signing.
3. On the Windows publishing account, sign the update manifest with the existing private publisher key stored outside the repository. The following PowerShell example assumes the key path is in GLIDEDESK_PUBLISHER_KEY. Substitute your release version.

```powershell
dotnet run --project ReleaseTool -- sign $env:GLIDEDESK_PUBLISHER_KEY 0.3.0 .artifacts/current
dotnet run --project Tests/Checks.csproj -c Release -- verify .artifacts/current
```

4. Publish a GitHub release at the matching tag with the four archives, SHA256SUMS and update.json attached. Include setup, compatibility, changes and limitations. The updater reads the latest full release. Prereleases do not reach that channel.
5. Verify public access, archive checksums and the update path on each supported platform.

```sh
dotnet run --project Tests/Checks.csproj -c Release -- verify github
```

The update verifier trusts the public key in Core/Updates.cs. The release-signing key and local device identities serve separate purposes. The publisher key is protected with Windows current-user DPAPI. Preserve the publishing profile and its protected key. Replacing only the key prevents older installations from trusting updates.

For an independent fork, configure your own release source and generate a separate signing identity once with `dotnet run --project ReleaseTool -- init PATH_OUTSIDE_REPOSITORY`. Use the printed public key in your fork. Keep the protected private file and all user device data out of source control.
