# SrvSurvey-XP 2.1.3.0-rc.77.34

Hotfix for Frontier account connections affected by the Law and Disorder update.

## What's changed

- Restored commander and fleet refreshes when Frontier's full profile service
  returns a server error, using the overlapping Frontier website commander data.
  A notice identifies this partial data; station, legal, suit and loadout details
  may be unavailable until the full profile service recovers. Refresh returns to
  the full profile automatically when it is available again.
- Kept existing Frontier authorization during service outages and improved error
  messages with the failed endpoint and Frontier's safe support reference.
- Fixed duplicate SrvSurvey-XP entries in the Linux OAuth application picker when
  an AppImage manager such as Gear Lever has already installed a launcher.
  Existing launcher integration and the Wayland application identity are retained.
