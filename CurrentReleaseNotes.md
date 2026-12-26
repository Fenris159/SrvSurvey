# SrvSurvey-XP 2.1.3.0-rc.77.40

This release candidate adds unrestricted and extended market-age filtering to
Colonization Market Search, speeds up age-bounded Spansh searches, surfaces
search validation errors inline, and fixes a race condition when undocking
during Colonization project preparation.

## What's changed

- **Colonization Market Search any-age and extended age filtering** —
  `Market age (days, 0 = any)` now accepts `0` for unrestricted market age as
  well as values up to 3,650 days (previously capped at 1–30 days), so older
  markets in quieter colonization corridors are no longer hidden. When set to
  `0`, markets older than 7 days are clearly marked as **Outdated** estimates
  with their observation date, and Ardent nearby queries use the extended age
  window rather than sending `maxDaysAgo=0`.
- **Faster age-bounded Spansh market searches** — When searching with a
  positive market-age limit, Spansh queries now filter by `market_updated_at`
  server-side to cut response sizes and load times. When **Include outdated
  local markets** is also enabled for radii above 1 ly, a separate lightweight
  local query preserves older estimates in the reference system.
- **Inline Market Search criteria validation** — Invalid reference system,
  radius, market age, or arrival distance values now display an error message
  directly below the criteria inputs and re-expand collapsed criteria on
  refresh instead of only updating the bottom status line.
- **Colonization project preparation stability** — Capturing and validating
  the live docking context atomically prevents a `NullReferenceException` if
  the commander undocks or the active context changes while project
  preparation is starting.
