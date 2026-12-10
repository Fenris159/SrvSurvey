# SrvSurvey-XP 2.1.3.0-rc.77.33

## What's changed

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
  clears the warning even when the restored content is unchanged. Minimal
  snapshots containing only `timestamp`, `event`, and `Flags: 0` are supported.
