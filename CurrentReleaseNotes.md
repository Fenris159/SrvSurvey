# SrvSurvey-XP 2.1.3.0-rc.77.36

This release candidate shows how fresh mining prices are, improves Spansh
route planning, and adds NHOE telemetry and direct links to Raven Colonial builds.

## What's changed

- In **Surface Mining** and **Powerplay Mining**, hover over a commodity under
  **Best Sell Station** to see the price source, local report time, and age.
  Ardent reports each commodity separately. Spansh provides the station's
  market update time. Run a fresh search if a saved result lacks a timestamp.
- **Force Include if viable** now sits below the reference system in both
  mining searches so it stays clear of the **Distance** slider on narrow screens.
- **Fleet Carrier Router** now selects **Calculate starting fuel** when carrier
  fuel data is incomplete. If used capacity is missing, enter it in tonnes.
- **Spansh Search** highlights unfinished entries, shows progress, and displays
  the reason Spansh gives when a route fails. Select **+ Add** for each stop,
  including the final destination. Reopening a hidden or minimized planner
  brings it back with your entries intact.
- **Spansh imports** keep system IDs sent as text. A carrier stop with a
  separate refueling record appears once with its fuel figures.
- **Settings → Application → NHOE Telemetry** lets you track FSS tuning
  completion, first footfall, and Rhino mining rig placement and pickup.
  No gamepad or haptics are required.
- [Download EDUP-NHOE from GitHub](https://github.com/Fenris159/EDUP-NHOE/releases).
  If the controls are unavailable, select **Choose game folder** and open
  the folder containing `dinput8.dll` and `nhoe.ini`. The telemetry switch
  updates `PublishEvents` in that file.
- **NHOE and Wayland screen capture** are mutually exclusive. Enabling one
  turns off the other. On Windows, live NHOE events take priority for the
  trackers you select.
- **Colonization** lets you right-click a build in **Projects** and select
  **Open in Raven Colonial**, or click **Open Build Page** in the Raven build
  preview. Both open the corresponding build in your default browser.
