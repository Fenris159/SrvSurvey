# SrvSurvey-XP 2.1.3.0-rc.77.37

This release candidate fixes missed and duplicate cargo updates when you
use a fleet carrier for a Raven Colonial build.

## What's changed

- **Shared carriers** now report deposits and withdrawals when the carrier
  is linked to one of your active builds, even if you don't own it.
- **Disembarking** right after a transfer keeps that transfer on record.
  Boarding again starts cargo tracking from the ship's current inventory.
  Pending updates stay queued for recovery if Raven is unavailable.
- **Squadron carriers** count a transfer once even when the ship's cargo
  inventory updates before the journal records the transfer. Going on foot
  no longer makes an empty cargo hold look like a deposit.
- **Carrier inventory** ignores older market data that could undo a more
  recent deposit or withdrawal.
- **Diagnostics** now log why SrvSurvey sent, queued or skipped a carrier
  cargo update.
