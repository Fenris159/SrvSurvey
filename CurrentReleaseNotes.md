# SrvSurvey-XP 2.1.3.0-rc.77.41

This release candidate works out which systems a boxel contains, for every mass
code from A to H, so boxel surveys no longer depend on finding the last system
by hand. It also brings translations back to the whole app in German, Spanish,
French, Brazilian Portuguese, Russian and Simplified Chinese.

## What's changed

- **Boxel predictions for mass codes A–H** — Boxel Search now uses PEGE, on
  your own computer, to list the systems that the game generated in each boxel.
  System numbers can have gaps, so a boxel may hold systems 2 and 7 and nothing
  between them. When every predicted system is done, the search moves on to the
  next unfinished boxel. The most crowded boxels can take up to about 20 seconds
  to predict, and the rest of the app stays usable meanwhile.
- **Boxel surveys at mass code H** — You can start and resume a boxel search at
  mass code H, including boxels in named sectors. Each system is copied under
  the name that the galaxy map knows.
- **Last system available is now optional** — The number is filled in for you
  and greyed out. Tick **Set the last system myself** to change it, for example
  when a boxel has no prediction.
- **Boxel progress is kept** — Refreshes, audits and older saved searches keep
  the systems that you completed, marked empty or added yourself. A boxel with
  only a partial prediction no longer counts as finished.
- **Translations across the whole app** — Menus, buttons, settings, companion
  panels, file pickers, tray actions and status messages now follow the language
  that you choose instead of staying in English. Restart SrvSurvey after
  changing the language.
- **Clearer translated wording** — Every translation was reviewed with its
  meaning in the app, which corrected many machine-translated terms. Native
  speakers are welcome to report wording that still reads wrong.
- **Names stay as written** — Commander, ship, carrier, project, system, station
  and dock names are not translated. Journal data and saved files are unchanged.
- **Search and sorting in your language** — Settings can be found by any card
  heading, and minerals by their translated name, English name or three-letter
  code. Cargo, material and shopping lists sort by the name shown.
- **Commodity codes in the Hotspot List** — The list now shows the three-letter
  code of each commodity, which `.mine` accepts in every language.
- **Linux with Gamescope** — Fixed a freeze that could prevent SrvSurvey from
  closing after you quit Elite Dangerous.
