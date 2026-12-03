# Install SrvSurvey on Linux

Current release candidate version: **SrvSurvey-XP 2.1.3.0-rc.77.5**.

The Linux build targets 64-bit x86 Linux and is distributed in four formats:
- **AppImage** (`SrvSurvey-XP-<version>-x86_64.AppImage`): portable across distros (including SteamOS and Bazzite) with one-click in-app self-updates.
- **Debian / Ubuntu `.deb`** (`SrvSurvey-XP-<version>-amd64.deb`): native desktop package for Ubuntu 24.04+, Debian 13+, Linux Mint, and Pop!_OS with checksum-verified in-app updates via `pkexec` and `apt-get`.
- **Arch User Repository (AUR)** (`srvsurvey-bin` for stable releases, `srvsurvey-rc-bin` for release candidates): native Arch / CachyOS / EndeavourOS packaging updated through your AUR helper (`yay`, `paru`, etc.).
- **Portable `.tar.gz` archive** (`SrvSurvey-XP-<version>-linux-x64.tar.gz`): self-contained fallback with in-app updates when extracted to a user-writable directory.

All formats are self-contained and do not require a separate .NET installation.

Ubuntu 26.04 users running Elite through Gamescope can follow the dedicated
[Ubuntu 26.04, Elite Dangerous, and Gamescope guide](UBUNTU_26_GAMESCOPE.md).
It covers multi-monitor placement, selective mouse confinement, 4K/120 Hz
configuration, Windows file migration, and the values each user must tailor.
Keeping live overlays clickable after clicking Elite requires that guide's
patched Gamescope runtime control and updated wrapper; stock
`--force-grab-cursor` cannot pause capture for overlay interaction.

For **Steam Deck Gaming Mode**, follow the separate
[SteamOS setup and device validation guide](STEAMOS_GAMING_MODE.md). It uses the
Deck's existing compositor and a native SrvSurvey launch alongside Steam/Proton.

## Download the package

Download the AppImage or portable archive from the relevant
[SrvSurvey-XP release](https://github.com/Fenris159/SrvSurvey/releases).

Repository maintainers can build and publish a new release as follows:

1. Open the repository's
   [Build and publish SrvSurvey-XP release workflow](https://github.com/Fenris159/SrvSurvey/actions/workflows/build-srvsurvey-xp.yml).
2. Select **Run workflow**, choose the source branch/tag/commit and release
   channel. The workflow reads the complete version, including any RC suffix,
   from the desktop project.
3. After all builds and tests pass, the workflow creates the RC51 compatibility
   bridge as `xp-v2.1.3.0-rc.51`; RC52 and later releases use `xp2-v<version>`.
   Development builds append `-rc.<number>` and are GitHub
   pre-releases; stable builds use the base version and are explicitly not
   assigned GitHub's **Latest** badge.

The RC51 `xp-v` tag is a permanent legacy anchor and must never be superseded
by a higher `xp-v` release. Existing RC50 AppImage users need one manual or
AppImageUpdate-based move to RC51 because the bridge's schema-1 index cannot
advertise the AppImage. Once RC51 is running, its in-application updater follows
the new schema-2 `xp2-v` releases.

## Run the AppImage

Keep the AppImage in a dedicated **container folder**. Here, that means an
ordinary directory used to hold the downloaded application; it does not mean a
Docker container. Run it while that directory is your current working
directory:

```bash
mkdir -p "$HOME/Applications/SrvSurvey"
mv "$HOME/Downloads/SrvSurvey-XP-2.1.3.0-rc.77.5-x86_64.AppImage" \
    "$HOME/Applications/SrvSurvey/SrvSurvey.AppImage"
cd "$HOME/Applications/SrvSurvey"
chmod +x SrvSurvey.AppImage
./SrvSurvey.AppImage
```

To launch the standalone diagnostic replay controller from the same AppImage,
pass its explicit dispatcher option:

```bash
./SrvSurvey.AppImage --replay-controller
```

Replace `2.1.3.0-rc.77.5` with the downloaded version. Keeping the installed name
as `SrvSurvey.AppImage` gives launchers and the in-application updater a stable
path. Keep it in this folder instead of moving internal files out of the
AppImage.

## Update the AppImage

SrvSurvey can update a running AppImage from its normal update card. The
AppImage and its containing folder must be writable by the current user. The
updater downloads the AppImage selected by the configured release channel,
checks its release-index size and SHA-256 checksum, preserves the current image
as a rollback copy, and starts the replacement. If the replacement does not
confirm a healthy startup, SrvSurvey restores the previous AppImage.

The replacement has up to three minutes to confirm that its main window has
received a frame and the UI dispatcher is responding. Local recovery and staged
restores still complete first. The update-verification launch defers automatic
Google Drive checks so a slow network cannot hold up this confirmation; use
**Sync now** or a normal restart to check cloud changes. The automatic-sync
preference stays enabled. Logs record local-profile readiness and window
readiness, and rollback outcomes distinguish an early process exit (with its
exit code) from a startup timeout. A timed-out replacement is stopped before
restoring the old image.

The update helper uses AppImage extract-and-run mode, so updating does not add
a FUSE requirement. Published releases also include embedded AppImage update
information and a matching `.zsync` asset for compatibility with standard
AppImage update tools. If the installed file or folder is read-only, the update
card keeps the manual download instructions available.

An older AppImage may stop after downloading an update when its `/tmp` user
quota is full. On a systemd desktop, run this once and retry **Install**:

```bash
systemctl --user set-environment TMPDIR=/var/tmp
```

If launching from a terminal outside a systemd desktop service, start the old
AppImage with `TMPDIR=/var/tmp ./SrvSurvey.AppImage` before retrying. RC58.6 and
later extract the update helper in the writable update staging folder.

If FUSE is unavailable, use AppImage's temporary extract-and-run fallback from
the same folder:

```bash
cd "$HOME/Applications/SrvSurvey"
./SrvSurvey.AppImage --appimage-extract-and-run
```

## Install the Debian / Ubuntu `.deb` package

Download `SrvSurvey-XP-<version>-amd64.deb` from the
[GitHub releases page](https://github.com/Fenris159/SrvSurvey/releases) and
install it with APT so runtime dependencies are resolved automatically:

```bash
sudo apt install ./SrvSurvey-XP-<version>-amd64.deb
```

Launch SrvSurvey from your application menu or with `srvsurvey` (or
`srvsurvey --replay-controller` for the standalone replay controller). The
package installs desktop integration files, icons, AppStream metadata, licenses,
and the bundled Khronos OpenXR loader.

### Update a `.deb` installation

When a newer release is published, SrvSurvey checks `release-index.json`,
downloads and verifies the SHA-256 of the new `.deb`, prompts for administrator
approval via Polkit (`pkexec`), upgrades the package cleanly through `apt-get`,
and restarts into the new version. On headless systems without `pkexec`,
SrvSurvey displays manual `sudo apt install` instructions and links directly to
the release.

## Install from the Arch User Repository (AUR)

Arch Linux, CachyOS, EndeavourOS, and Manjaro users can install either the
stable package (`srvsurvey-bin`) or the release-candidate package
(`srvsurvey-rc-bin`):

```bash
# Stable releases
yay -S srvsurvey-bin
# or: paru -S srvsurvey-bin

# Development / release-candidate builds
yay -S srvsurvey-rc-bin
# or: paru -S srvsurvey-rc-bin
```

Each GitHub release also attaches `SrvSurvey-XP-<version>-aur.tar.gz` containing
the verified `PKGBUILD` and `.SRCINFO` for manual `makepkg -si` builds. When
running from an AUR package, SrvSurvey still checks for new releases and shows
release notes inside **Diagnostics → Updates**, while deferring installation to
your AUR helper (`yay -Syu` / `paru -Syu`) so `pacman` ownership stays intact.

Repository maintainers can enable automatic AUR publishing on release by
configuring the `AUR_SSH_PRIVATE_KEY` repository secret (and optional
`AUR_GIT_NAME` / `AUR_GIT_EMAIL` repository variables). When that secret is set,
the release workflow pushes the generated `PKGBUILD` and `.SRCINFO` to
`ssh://aur@aur.archlinux.org/<pkgname>.git` immediately after publishing the
GitHub release.

## Run the portable archive

The extracted archive directory is the application's container folder. Install
it at a stable path so launchers and the in-application updater continue to
point to the same location. Keep all files together and run
`SrvSurvey.Desktop` from that directory:

```bash
mkdir -p "$HOME/Applications/SrvSurvey/portable"
tar -xzf "$HOME/Downloads/SrvSurvey-XP-2.1.3.0-rc.77.5-linux-x64.tar.gz" \
    -C "$HOME/Applications/SrvSurvey/portable"
cd "$HOME/Applications/SrvSurvey/portable"
chmod +x SrvSurvey.Desktop
./SrvSurvey.Desktop
```

Do not copy `SrvSurvey.Desktop` out by itself. It needs the managed assemblies,
native libraries, and self-contained .NET runtime beside it.

## Update the portable archive

SrvSurvey can update an installation extracted from the portable archive using
its normal update card. Keep the complete extracted package, including
`release-package.json`, in one directory. The installation directory and its
parent must be writable by the current user because the updater stages the new
package beside the current directory, swaps the complete installation, and
keeps the previous version temporarily for rollback. Allow enough free space
for the download, staged package, current installation, and rollback copy.

The updater downloads the `linux-x64` archive for the configured release
channel, verifies its release-index size and SHA-256 checksum, validates the
package manifest, and relaunches from the same stable path. If the replacement
does not confirm a healthy startup, SrvSurvey restores the previous directory.
No privilege-elevation prompt is provided on Linux. Install under your home
directory for automatic updates; a root-owned or otherwise protected location
such as `/opt` must be replaced manually by its administrator.

## Display-server modes

Check your current desktop session before troubleshooting overlays:

```bash
printf 'session=%s\nDISPLAY=%s\nWAYLAND_DISPLAY=%s\n' \
    "${XDG_SESSION_TYPE:-unset}" \
    "${DISPLAY:-unset}" \
    "${WAYLAND_DISPLAY:-unset}"
```

- **Native X11/Xorg:** `XDG_SESSION_TYPE` is normally `x11` and `DISPLAY` is
  set. SrvSurvey uses its complete X11 overlay, capture, window-tracking, and
  global-input path. XWayland is not required.
- **Wayland with XWayland:** `XDG_SESSION_TYPE` is normally `wayland`, while
  both `WAYLAND_DISPLAY` and `DISPLAY` are set. SrvSurvey runs through XWayland
  for its windows and overlays. If X11 cannot read the game pixels needed by
  FSS tuning, first-footfall inference, or rig detection, SrvSurvey asks the
  desktop ScreenCast portal to share the display running Elite Dangerous through
  PipeWire.
- **Pure Wayland without XWayland:** `WAYLAND_DISPLAY` is set but `DISPLAY` is
  empty. This is not a supported full-functionality mode and the application
  may fail to open because this build uses Avalonia's X11 backend. Install or
  enable XWayland, or select an Xorg session from the desktop login screen.

### Overlay window strategy

SrvSurvey normally uses separate overlay windows on X11 and XWayland desktops.
A verified Gamescope external-overlay session requires one combined canvas.
There is also an environment-based fallback on X11/XWayland: a nonempty
`GAMESCOPE_WAYLAND_DISPLAY` or `GAMESCOPE_DISPLAY`, or a Gamescope-valued
`XDG_CURRENT_DESKTOP`, selects the combined host unless an explicit separate-window
override applies. Inherited variables can therefore affect desktop launches even
when only Elite is inside nested Gamescope. Check the logged selection when
troubleshooting. Ordinary KWin, Mutter, Xfwm, Muffin and Windows sessions retain
separate overlays by default.

The selected strategy is recorded in the application log as `Overlay
presentation`. These diagnostic overrides take effect after restarting
SrvSurvey:

```bash
# Force one combined host on X11 or XWayland.
SRVSURVEY_OVERLAY_HOST=combined ./SrvSurvey.Desktop

# Request separate windows on an ordinary desktop host.
SRVSURVEY_OVERLAY_HOST=separate ./SrvSurvey.Desktop
```

Place the variable before the AppImage command in the same way when using the
AppImage. A verified Gamescope external-overlay session retains its required
combined canvas even when `separate` is requested. Pure native Wayland remains
unavailable because topmost placement,
global positioning, game-window tracking, and click-through still require the
X11/XWayland integration in this package.

Run Elite Dangerous and SrvSurvey as the same desktop user. A verified nested
game display can differ from SrvSurvey’s desktop display.
Do not start SrvSurvey with `sudo` or from an unrelated SSH session. If Elite is
inside Gamescope, follow the
[Gaming Mode guide](STEAMOS_GAMING_MODE.md) or the
[desktop Gamescope discovery instructions](Overlay_Troubleshooting.md#desktop-mode-including-normal-steamproton-launches).
The verified compositor path can discover Elite on a separate game display;
ordinary desktop sessions can follow a supported Gamescope outer window.

### Game screen capture on Wayland

When FSS tuning, first-footfall inference, rig detection, or the rig calibration
panel's **Test** option first needs pixels that XWayland cannot provide, the
desktop opens its normal screen-sharing picker. Select the **display or monitor**
showing Elite Dangerous. If the picker opens on its window list, switch to the
display or screen tab. On some Proton or Gamescope setups, sharing the display
avoids a larger game-window stream and can reduce lag. If detection fails with
the correct display selected, use **Settings → Application → Choose capture
source again** and try the Elite Dangerous window. Use **Alt+Tab** if either
prompt appears behind the game. SrvSurvey crops each requested game region from
that shared source; existing rig calibration controls and saved positions
continue to work as they do on Xorg. The desktop may remember the selection; it
can ask again after a restart or when its permission token expires.

Temporary X11 or portal capture failures are retried with an increasing delay
and normal capture resumes after the next successful frame. Repeated expected
X11 capture errors are summarized periodically in the application log instead
of being written once per FSS sample.

If the application UI repeatedly reports `glXMakeContextCurrent failed`, fully
close every SrvSurvey process before reopening it. To diagnose a driver-specific
GLX failure, launch one session with Avalonia's X11 framebuffer renderer:

```bash
SRVSURVEY_SOFTWARE_RENDERING=1 ./SrvSurvey.AppImage
```

This override affects SrvSurvey's UI renderer only. It does not change Elite
Dangerous, Gamescope, or PipeWire rendering and should normally be used only for
troubleshooting. Replace `SrvSurvey.AppImage` with the actual filename when the
download has not been renamed.

The fallback requires PipeWire, WirePlumber (or another PipeWire session
manager), `xdg-desktop-portal`, and the portal backend for the active desktop,
such as `xdg-desktop-portal-gnome` or `xdg-desktop-portal-kde`. Full GNOME and
KDE installations normally provide these. If the picker is canceled or the
wrong source is shared, open **Settings → Application → Wayland screen
capture** and choose **Choose capture source again**. The current sharing
session closes without restarting SrvSurvey, and the picker opens immediately,
even if Elite Dangerous is closed.

## Elite journal discovery

SrvSurvey detects every existing Elite journal folder it can find, rather than
stopping at the first Steam prefix. The automatic Linux search covers:

- Steam and Flatpak Steam's default `359320` Proton prefixes, plus additional
  Steam libraries listed in `libraryfolders.vdf` (including libraries such as
  `~/personal/SteamLibrary` on any distribution);
- Heroic's native and Flatpak game configuration, including its usual
  `~/Games/Heroic/Prefixes` tree;
- Lutris game configuration in `~/.local/share/lutris/games`, native and Flatpak
  configuration directories, and the usual prefixes under `~/Games`;
- native and Flatpak Bottles prefixes; and
- a conventional `~/.wine` prefix.

The Multiple commanders card combines commander identities found in all of
those journal folders. Launching another SrvSurvey instance passes that
commander's own journal folder to the new process, so Steam and Epic/Heroic
clients can be monitored at the same time without mixing their companion files.
The selector is disabled when only the current Commander is available.

Starting the executable or AppImage again outside that card shows a confirmation
instead of silently opening a duplicate. Choose **No** to keep the running
instance, or choose **Yes, close it and continue** to terminate it cleanly and
open the replacement. Only **Launch instance** from the Multiple commanders card
authorizes an intentional parallel SrvSurvey process.

Launcher prefixes remain configurable and can live elsewhere. If an unusual
layout is not detected, add each folder containing `Journal.*.log` and
`Status.json` under **Settings → Data → Elite journal source**, then restart.
Saved folders join the automatically discovered folders. The
`SRVSURVEY_JOURNAL_DIR` environment variable also adds a folder. Use
`--journal-directory` to limit one SrvSurvey instance to a specific folder,
as the Multiple commanders launcher does for each selected commander.

## Distribution prerequisites

Most full GNOME, KDE, Cinnamon, and Xfce installations already contain the
required X11 libraries. Install the following only when they are missing. On a
native Xorg desktop, omit the XWayland package.

### Ubuntu and Debian derivatives

```bash
sudo apt update
sudo apt install libx11-6 libxext6 libice6 libsm6 libfontconfig1 libpipewire-0.3-0
sudo apt install xwayland  # Wayland sessions only
```

For AppImage FUSE support, Ubuntu 24.04 and newer use `libfuse2t64`; Ubuntu
22.04 and older Ubuntu releases use `libfuse2`. Debian and its derivatives may
provide either name depending on the release:

```bash
sudo apt install libfuse2t64  # Ubuntu 24.04 or newer
# or
sudo apt install libfuse2     # Ubuntu 22.04 or a distro providing this name
```

### Fedora

```bash
sudo dnf install fuse-libs libX11 libXext libICE libSM fontconfig
sudo dnf install xorg-x11-server-Xwayland  # Wayland sessions only
```

### Arch Linux and Manjaro

```bash
sudo pacman -S --needed fuse2 libx11 libxext libice libsm fontconfig
sudo pacman -S --needed xorg-xwayland  # Wayland sessions only
```

### openSUSE Leap and Tumbleweed

```bash
sudo zypper install fuse libfuse2 libX11-6 libXext6 libICE6 libSM6 fontconfig
sudo zypper install xwayland  # Wayland sessions only
```

Package names can change between distribution releases. If one is unavailable,
search your distribution for the package that provides the corresponding
shared library rather than installing an untrusted binary manually.

### Secure Frontier account storage

Frontier account linking additionally requires the `secret-tool` command and
an unlocked Secret Service-compatible keyring in the same user session.
`libsecret` supplies `secret-tool` on Arch derivatives, but the keyring provider
is a separate component. Install the package that supplies `secret-tool` only
if the command is missing:

```bash
# Ubuntu and Debian derivatives
sudo apt install libsecret-tools

# Arch Linux, Manjaro, and CachyOS
sudo pacman -S --needed libsecret
```

Package names vary on Fedora and openSUSE; use the distribution package search
to find the package providing `/usr/bin/secret-tool`. On KDE Plasma, enable
**Use KWallet for the Secret Service interface** in **System Settings > KDE
Wallet**, then unlock or reopen the wallet. If `secret-tool` reports **The name
is not activatable**, sign out and back in; if it still fails, check your
distribution's KWallet startup/login integration rather than reinstalling
`libsecret` or applying a generic PAM edit. On SDDM systems, check whether that
integration starts `ksecretd` in the Plasma session. A `dbus-run-session` probe
uses a separate temporary bus, so it does not confirm the provider is available
in SrvSurvey's normal login session. On other desktops, start and unlock a
Secret Service provider such as GNOME Keyring. SrvSurvey deliberately does not fall
back to a plaintext token file. Retry **Connect to Frontier** after the keyring
is available.

## Troubleshooting

Common launch and library problems are listed below. For a fuller set of issues
(including KDE Plasma's automatic overlay handling and its manual fallback) see the dedicated
**[Linux Troubleshooting](Linux_Troubleshooting.md)** document.

- `Permission denied`: run `chmod +x` on the AppImage or
  `SrvSurvey.Desktop`.
- `AppImages require FUSE to run`: install the distribution's FUSE 2 runtime or
  use `--appimage-extract-and-run`.
- `cannot open shared object file`: install the distribution prerequisites
  above and start the application again from its complete container folder.
- Overlays do not follow Elite: confirm `DISPLAY` is set, both applications are
  accessible in the same user's graphical session. SteamOS Gaming Mode and
  nested Gamescope can use different verified XWayland displays; see the
  [SteamOS and Gamescope instructions](Overlay_Troubleshooting.md#steamos-gaming-mode).
  **On KDE Plasma**, current builds request KWin's advertised on-screen-display
  window type automatically. If that does not work, use the manual fallback in
  [Overlay Troubleshooting](Overlay_Troubleshooting.md).
- `DISPLAY` is empty in a Wayland session: enable XWayland or log into an Xorg
  session; native Wayland is not the backend used by this package.
- Frontier linking reports that secure token storage is unavailable: if
  `secret-tool` is missing, install `libsecret-tools` on Debian/Ubuntu or
  `libsecret` on Arch/Manjaro/CachyOS. If it is already installed, check that
  a Secret Service keyring is running and unlocked in SrvSurvey's graphical
  session. On KDE Plasma, enable KWallet's Secret Service interface. See
  [Frontier account linking](FRONTIER.md).

## Reference documentation

- [Linux Troubleshooting](Linux_Troubleshooting.md)
- [Overlay Troubleshooting (KDE Plasma automatic handling and fallback rule)](Overlay_Troubleshooting.md)
- [Ubuntu 26.04, Elite Dangerous, and patched Gamescope setup](UBUNTU_26_GAMESCOPE.md)
- [CachyOS, KDE Plasma, and Gamescope setup](CACHYOS_GAMESCOPE.md)
- [Frontier account linking and local data](FRONTIER.md)
- [Avalonia Linux platform behavior](https://docs.avaloniaui.net/docs/platform-specific-guides/linux)
- [Avalonia Linux runtime dependencies](https://docs.avaloniaui.net/docs/deployment/linux)
- [AppImage FUSE setup and extract-and-run fallback](https://docs.appimage.org/user-guide/troubleshooting/fuse.html)
