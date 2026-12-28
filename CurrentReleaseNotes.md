# SrvSurvey-XP 2.1.3.0-rc.77.42

This release candidate fixes Rhino rig markers that didn't match the rigs on the
ground, and Raven Colonial builds whose remaining requirements stopped updating
after a delivery.

## What's changed

- **Every rig drop is marked** — With NHOE rig tracking, a rig dropped close to
  another marker was ignored or marked late and in the wrong place. Each drop now
  gets its marker straight away, as long as one of the six slots is free.
- **Pickups clear the right marker** — Picking up a rig clears the marker that
  belongs to it, or the nearest one within 40 m. Pickups no longer leave a new
  marker behind a few seconds later.
- **Lost rigs leave the map** — Driving the Rhino more than 4.5 km from a rig
  destroys it, so its marker is now cleared too. The warning still appears at
  4 km. Turn off **Clear rigs automatically when boarding your ship** in Surface
  Mining overlay settings to keep saved markers.
- **Raven Colonial requirements update again** — Some Raven builds only accept
  changes sent with your Raven API key. Deliveries to them were credited, but the
  remaining requirements stayed the same and the status line showed
  `HTTP 401 Unauthorized`. SrvSurvey now sends your commander name and saved key
  with these changes.
- **Save your Raven API key for those builds** — If you still see that message,
  open **Colonization → Settings**, enter your key under **Fleet Carrier cargo
  sync** and choose **Save key**. If you replaced your key on Raven, save the new
  one here as well. Builds that don't ask for a key work without one, as before.
