# SrvSurvey-XP 2.1.3.0-rc.77.39

This release candidate fixes Colonization system editor site updates that
could break Raven Colonial build pages, adds multi-site removal selection
and layout fixes in the system editor, and lets Nexus members start
unplanned build projects.

## What's changed

- **Raven Colonial build-page compatibility** — Adding or editing planned,
  active or completed sites in the Colonization system editor now sends
  lowercase canonical build types, sends an empty string instead of `null`
  for unset build types, and omits empty `bodyName` fields so
  `ravencolonial.com` loads the system without errors.
- **Multi-select site removal** — The system editor table now includes a
  leading checkbox column (with select-all in the header) so you can check
  one or more sites and remove them together after confirming the list in a
  modal dialog.
- **System editor scrollbar layout** — The site list's vertical scrollbar
  now sits outside the `STATUS` column with aligned column headers instead
  of overlapping the status dropdown.
- **Secured-system disclosure** — Loading another architect's secured
  system now shows a banner noting that the architect must switch security
  to **Open** on Raven Colonial before edits can be published, and reports
  a clear message if Raven rejects a save with `401` or `403`.
- **Nexus unplanned build creation** — Commanders who belong to a Raven
  Colonial Nexus containing the system can now start an unplanned build
  project from scratch with the system's architect preloaded read-only from
  Raven Colonial. If Nexus verification fails, orbital planned-site linking
  still works.
