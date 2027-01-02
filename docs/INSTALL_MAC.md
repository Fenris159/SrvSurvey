# Install SrvSurvey on a Mac

Elite Dangerous no longer has a Mac version, so these instructions are for
players who run the Windows game on a Mac through CrossOver, Steam, Heroic or
Whisky. SrvSurvey itself is a Mac app and runs outside them.

## Download and open it

1. Download the disk image for your Mac from the relevant
   [SrvSurvey-XP release](https://github.com/Fenris159/SrvSurvey/releases):

   | Your Mac | Download |
   |---|---|
   | Apple silicon (M1 or later) | `SrvSurvey-XP-<version>-osx-arm64.dmg` |
   | Intel | `SrvSurvey-XP-<version>-osx-x64.dmg` |

   **About This Mac** in the Apple menu shows which one you have.
2. Open the disk image and drag **SrvSurvey** onto **Applications**.
3. Open SrvSurvey from Applications. macOS says it can't verify the app,
   because the project has no paid Apple Developer account. Choose **Done**.
4. Open **System Settings > Privacy & Security**, scroll down, and choose
   **Open Anyway** next to SrvSurvey. You only need to do this once for each
   version you install.

Only do this for a copy you downloaded from this repository.

The app includes everything it needs. Microsoft supports the included .NET
runtime on macOS 14 and later. macOS 12 and 13 can open the app but are not
tested.

## Connect it to the game

SrvSurvey reads the journal files that Elite writes. If it doesn't find them,
choose the folder under **Settings > Data & migration**, then select **Add
folder** and **Restart to apply saved folders**. In CrossOver the folder is
usually:

```text
~/Library/Application Support/CrossOver/Bottles/<bottle name>/drive_c/users/crossover/Saved Games/Frontier Developments/Elite Dangerous
```

Finder hides the Library folder. In the folder picker, press
**Command-Shift-G** and paste the path.

## If the window stays empty

Some Macs, mostly virtual ones, can't draw the app with their graphics chip.
Quit SrvSurvey, then start it from Terminal with software drawing:

```bash
open --env SRVSURVEY_SOFTWARE_RENDERING=1 -a SrvSurvey
```

## What isn't available on a Mac

- In-game overlays, including VR
- Controller input
- Mining speech announcements
- Galaxy Search and Boxel predictions
- Installing updates from inside the app

SrvSurvey still tells you when a new version is out.

## Update or remove it

Download the newer disk image, quit SrvSurvey, and drag the new copy onto
**Applications**, replacing the old one. Your data stays in
`~/Library/Application Support/SrvSurvey`. To remove SrvSurvey completely, delete
the app and that folder. If you connected a Frontier account, also delete
`SrvSurvey-Frontier` in Keychain Access.
