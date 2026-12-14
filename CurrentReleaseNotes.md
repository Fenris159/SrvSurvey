# SrvSurvey-XP 2.1.3.0-rc.77.35

This release candidate improves Guardian surveys and surface mining, and
reduces startup work and background polling while overlays are idle.

## What's changed

### Guardian surveys

- Guardian overlays can recover a nearby site from your system, body and
  position even when the journal lacks an ApproachSettlement event. Surveying
  works on foot and in Un-Policed systems.
- Turn on **Auto select nearest incomplete marker** in Guardian overlay settings
  to advance to the next marker as you survey. A manual `.to` target takes
  priority. Nearby obelisk scans still count toward Ram Tah mission progress.
- Ruins keep their classification when the journal uses different capitalization
  for the site name.

### Mining and system search

- Mining Ref grows and shrinks with the selected commodities while keeping its
  saved anchor. Long lists scroll within the available height.
- The surface mining map shows ship cargo below Rhino cargo when ship capacity
  is known. Transfers update the bar, boarding clears it, and launching the
  Rhino again refreshes it.
- Security filters recognize Un-Policed and Low, Medium and High Criminal
  systems. Older Anarchy entries remain searchable.

### Performance and reliability

- Workspace views load when first opened. Idle overlays, input monitoring and
  upload queues do less background work.
- Fixed cases where live Journey updates could overwrite notes or another
  instance's settings changes could be lost.
- Preserved EDDN multicrew privacy when sharing is enabled mid-session and
  ensured that opting out of EDAstro also stops other instances using the
  same storage.
