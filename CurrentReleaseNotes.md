# SrvSurvey-XP 2.1.3.0-rc.77.33

## What's changed

- Added Copperhead recognition, its Medium overlay category, and current EDSY
  ship/module data for Law and Disorder. Fitting checks include its exclusive
  equipment and Mk II cargo racks in the second and third optional slots.
  Existing overlay allow lists retain their previous Other / unknown choice for
  Copperhead, including profile sync and restored backups, while later
  ship-specific selections remain saved independently.
- Firegroups now recognizes equipped Scanner Scramblers, Manifest Scan
  Neutralisers, and all three FSD Destabiliser Mine Launcher sizes for saved
  Primary/Secondary profiles.
- Station information now shows Record Cleaner when the data provider reports
  that service and recognizes historical Interstellar Factors contact names.
  Criminal security values pass through EDDN publication while personal crime
  events remain excluded.
- Verified journal compatibility with Elite Dangerous's Law and Disorder update,
  including the new crime jurisdiction records, target fine and bounty fields,
  revised statistics, and ship/module events without the retired `Hot` field.
  New event data remains available even where SrvSurvey does not use it yet.
- Fixed Inara credit reporting after bounty payoffs. The new journal event does
  not provide the exact payment total, so credit reports pause until a game load
  or carrier bank transfer supplies an exact balance. Other journal processing
  and reporting continue normally.
- Preserved compatibility with older journals and their fine/bounty payments.
- Fixed a journal-status warning that could remain after an empty `Status.json`
  became readable again with the same file size and timestamps as an earlier
  snapshot. The last good status is retained during failed reads, and recovery
  clears the warning even when the restored content is unchanged. Recovery also
  clears warnings after temporary file-metadata access failures. Minimal
  snapshots containing only `timestamp`, `event`, and `Flags: 0` are supported.
  A missing file keeps recovery pending until a successful content read.
