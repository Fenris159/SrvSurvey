# SrvSurvey-XP 2.1.3.0-rc.77.44

Find a nearby starting system for a boxel survey and manage the carriers
and commanders linked to your Raven Colonial build projects.

## What's changed

- **Find a survey start** — In **Boxel Search → Galaxy Search**, enter a
  system name or choose **Use current location**, then pick a mass code.
  PEGE finds the first system in each nearby boxel, even when numbering
  starts above zero. **Use in survey** fills in Boxel Survey without
  starting it.
- **Browse nearby boxels** — See up to 500 results, nearest first, ten per
  page. Browse while the search runs, expand the radius or choose
  **Continue searching** if the search pauses after 30 seconds.
- **Hide all overlays temporarily** — In **Theme → Overlay setup →
  Visibility**, use **Enable overlays** or assign a shortcut (default
  **Alt+F2**). Turning overlays back on restores your usual visibility rules.
- **Manage project links** — In **Colonization → My build projects**, filter
  by carrier. Project members with a saved Raven API key can use **Links**
  to add or remove carriers and commanders. You can also link commanders
  when registering a project.
- **Check duplicate carriers** — Carrier pickers highlight your docked
  carrier and show MarketIDs and the last refresh date when available.
  Choose **Repair link** to see affected projects. In **Edit carriers**,
  search by name, verify the docked MarketID and save your changes.
- **Spot mismatched links** — If the callsign matches but the MarketID
  differs, a warning appears on the Colonization page and in the overlay
  each time you dock. Sales may go unreported until you fix the link.
  Correcting it won't replay past sales.
