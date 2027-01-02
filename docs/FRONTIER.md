# Frontier account linking

The commander card at the top of the navigation rail opens SrvSurvey's Frontier
profile page. Linking is optional. Until it is linked, the page explains the
privacy boundary and provides a **Connect to Frontier** button.

## Registered application

- Client ID: `66818020-d5ee-4c33-b909-b2632506a937`
- Redirect URI: `srvsurvey://frontier-auth`
- Scope: `auth capi`
- Shared client secret: none

SrvSurvey opens Frontier's authorization page in the default browser and uses
OAuth 2 authorization code flow with PKCE. A cryptographically random state
value protects the callback. The callback is accepted only when its scheme,
host, path, and state exactly match the pending request. Windows registers the
custom URI handler for the current user; Linux installs a per-user desktop MIME
association when the user starts the connection.

A Mac learns about the callback from the app's `Info.plist` and hands it to the
running app, so linking needs the packaged `SrvSurvey.app`. A copy started from
source explains this instead of connecting.

On Linux, registration reuses an AppImage manager's launcher for the same
executable, including Gear Lever's custom desktop filenames. It preserves the
integration command and icon, removes the duplicate callback association from
SrvSurvey's hidden launcher, and refreshes the desktop MIME cache so the
application picker has one entry for that installation. The hidden canonical
launcher remains available for the Wayland desktop portal.

Disabled launchers (`Hidden=true`) are ignored. Launcher reuse supports direct
AppImage commands and `env` environment assignments. Other wrappers keep their
existing launch command while the canonical launcher handles OAuth URLs.

## Data shown

The linked dashboard reads Frontier's live `/profile`, `/fleetcarrier`,
`/market`, `/shipyard`, and `/communitygoals` resources. Its tabs present:

- **Commander:** credits, debt, estimated net worth, identity, current
  location, major-faction reputation, ranks, capabilities, and the owned fleet;
- **Current Ship:** the active ship's modules, launch bays, engineering,
  condition, value breakdown and livery; the fitted loadout is grouped by slot
  type with class/rating and engineering details, while Ship Locker materials
  are grouped into expandable categories. Current cargo comes from `Cargo.json`
  and Odyssey materials from `ShipLocker.json` when those local files can be
  attributed safely to the active commander;
- **Fleet Carrier:** identity, location, access, jump and finance details,
  capacity, installed services and crew, cargo, storage locker contents,
  market buy/sell orders, service tax, and itinerary;
- **Market:** the last docked market's services, economies, trade policy,
  prices, stock, demand and commodity state;
- **Shipyard:** ships for sale, outfitting modules, stock and station services;
- **Community Goals:** descriptions, objectives, rewards, expiry, overall
  progress and the commander's contribution and standing.

When `/profile` returns a server or maintenance error, SrvSurvey tries
Frontier's website `/2.0/website/user/commanders` endpoint with the same OAuth
authorization. This provides commander identity, credits, ranks, statistics,
the owned fleet, and current-ship details when returned. It omits some account
and station details, including the full last-starport, suit/loadout and legal
sections. A visible partial-data notice is saved with the snapshot. Every
later refresh tries `/profile` first and clears the notice when it recovers.
Permission failures and rate limits do not trigger this fallback. Commander
identity verification and request limits apply to both endpoints.

Ranks and major-faction identity use artwork from
[EDAssets](https://edassets.org/); see the repository's
[third-party notices](../THIRD-PARTY-NOTICES.md) for source and licensing.

Frontier currently includes major-faction reputation in the Fleet Carrier
response, but returns HTTP 204 with no response body when a commander owns no
carrier. SrvSurvey therefore stores commander reputation independently from the
optional carrier model and supplements it from Elite's local `Reputation`
journal event. Journal values are accepted only for the same commander and do
not replace a newer CAPI snapshot.

Expandable **All data** sections retain every scalar value returned by each
CAPI response under a labeled path. This provides a compact fallback for
fields Frontier adds or fields that do not yet have a dedicated card. SrvSurvey
stores this normalized snapshot, including detailed ship data, so the page can
open immediately without querying Frontier on every visit. Raw JSON responses
and authentication secrets are never displayed in these sections.

Current cargo and Ship Locker contents are not provided as inventories by the
CAPI `/profile` response. The **Current Ship** tab supplements CAPI data from
Elite's local `Cargo.json` and `ShipLocker.json` files. SrvSurvey hides these
shared-file inventories whenever more than one Elite game process is running,
because it cannot then attribute the files to one commander reliably.

SrvSurvey intentionally does not request `/visitedstars`. The application's
existing local journal pipeline remains the source for travel history.

Powerplay 2.0 status comes from timestamped `Powerplay`, `PowerplayRank`,
`PowerplayMerits`, join, defect, and leave journal events. The profile's legacy
`commander.rank.power` value is not a reliable pledge indicator: a zero is shown
as **Unavailable**, rather than **None**, when journal status is unknown.
Refreshing Frontier data checks the remote daily `/journal/YYYY/MM/DD` endpoint,
starting today and looking back at most seven UTC days until the collected
records define the current membership or the cached snapshot's UTC day is
reached. Matching rank and merit deltas can establish status across days; a
valid join, defection, or leave also supplies a baseline without older history.
Relevant Powerplay records are replayed oldest first, so a new merits update
cannot skip an intervening rank update. Unrelated travel records are discarded
as each response is read rather than retaining entire daily journals. This check runs at most once per 15 minutes after a
successful check. The last-check timestamp does not shorten future lookbacks,
so older dates remain eligible after an empty search. Only the small
pledge/rank/merits snapshot is cached; remote
travel journals are not stored or imported into travel history.

The rank card shows the pledged power, numeric rank (including ranks above 100),
and available merits. Its tooltip identifies the journal source and event time.
All twelve current powers have their own emblem in their power's color.
Ten come from EDAssets; Jerome Archer and Nakato Kaine use original transparent
PNGs from Inara. Arissa's abbreviated journal name resolves to her purple emblem.
The original Zachary Hudson emblem is retained in red for historical journal
data. Unknown future powers use the generic Powerplay emblem.

A 28-pixel legacy rank badge appears in the card’s top-right corner with high-quality scaling: badge 1 for
ranks 0–19, badge 2 for 20–39, badge 3 for 40–59, badge 4 for 60–79, and badge 5
for 80 and above, including ranks 100+. This visual tier never caps or changes
the actual numeric rank. Unknown ranks and unpledged commanders show no small
badge. Merits appear on the next line.
Newer local journal events update the active commander's card during play.
Identity boundaries and the commander active before each batch attribute pending
events correctly when journal files rotate. A FID-less LoadGame retains the
confirmed identity of the same commander; a different name requires a new
confirmation. Joining or defecting starts a new
membership without inheriting an earlier membership's rank or merits, even when
the power name matches. Blank powers in rank, merit, join, and defect events are
ignored; an explicit unpledged full snapshot or leave event remains valid.
Switching the viewed Frontier account never borrows the active game's Powerplay
status. Incomplete or failed remote journal downloads preserve the last known
status, whose event time remains visible in the tooltip. Refreshed credentials
are preserved even when the retried journal response is incomplete. If no relevant session
exists within seven days, SrvSurvey keeps its prior snapshot or shows
**Unavailable**; an explicit journal leave event shows **Unpledged**.

## Storage and request policy

Access and refresh tokens are protected by Windows Data Protection on Windows
and a Secret Service-compatible keyring on Linux. On a Mac they are kept in a
file encrypted with AES-256-GCM, and the random key for it stays in the login
keychain as `SrvSurvey-Frontier`. If the `secret-tool`
executable is missing, install `libsecret-tools` on Debian and Ubuntu or
`libsecret` on Arch Linux, Manjaro, and CachyOS:

```bash
# Debian and Ubuntu
sudo apt install libsecret-tools

# Arch Linux, Manjaro, and CachyOS
sudo pacman -S --needed libsecret
```

The application will not save tokens in plaintext when a secure store is
unavailable. On Arch derivatives, `libsecret` supplies `secret-tool`; on
Debian and Ubuntu, `libsecret-tools` supplies it. Neither package necessarily
provides a running Secret Service keyring. On KDE Plasma, enable
**Use KWallet for the Secret Service interface** in **System Settings > KDE
Wallet**, then unlock or reopen the wallet. If `secret-tool` reports **The name
is not activatable**, the Secret Service provider could not be started on that
login session's D-Bus. Sign out and back in after enabling the interface; if
it still fails, check your distribution's KWallet startup/login integration
(for Arch derivatives, see the [KDE Wallet guidance](https://wiki.archlinux.org/title/KDE_Wallet)).
On systems using SDDM, check whether the KWallet login integration starts
`ksecretd` in your Plasma session; this was relevant to the reported CachyOS
case, but the exact configuration depends on the distribution.
Do not edit PAM configuration based on a generic example without checking your
distribution's login setup. A successful probe in `dbus-run-session` uses a
separate temporary bus and does not establish that SrvSurvey's normal session
can access the keyring. On other desktops, start and unlock a Secret Service
provider such as GNOME Keyring. Run SrvSurvey in the same user graphical
session as the keyring, then retry **Connect to Frontier**.

Authorizations and cached snapshots are isolated by the stable Frontier ID
from the active journal. Switching Elite accounts selects that commander's
saved authorization without reusing another commander's token or cache. A
commander that has not been linked remains disconnected until the user presses
**Connect to Frontier**. After authorization, SrvSurvey verifies the returned
commander identity against the active journal, whether it came from `/profile`
or the website fallback, before accepting the profile. The original
single-account credential and cache files are migrated only after the cached or
live profile identity can be verified.

The console's commander selector defaults to **Automatic**, which follows the
active journal commander. It also lists every locally linked Frontier account
so the user can inspect another commander's cached dashboard without changing
which commander the rest of SrvSurvey is tracking. While the selection differs
from the active journal, journal-only reputation, `Cargo.json`, and
`ShipLocker.json` data are withheld rather than being shown against the wrong
Frontier profile. Returning the selector to **Automatic** resumes journal
following immediately.

SrvSurvey allows at most one CAPI refresh attempt per commander per minute,
including after a failed request and across concurrently running SrvSurvey
processes that track that commander. It
automatically refreshes only when no cached snapshot exists or the snapshot is at least 15
minutes old, and attempts that automatic refresh only once per application
session. All endpoint calls are serialized and responses are read with
explicit size limits. A successful carrier result, including `204 No Content`
for a commander without a carrier, is cached for 15 minutes before the carrier
endpoint is eligible again. Market, Shipyard, and Community Goals failures keep
their last good section data and display a warning instead of failing the
entire dashboard. Frontier `429` responses are surfaced with their
`Retry-After` delay instead of being retried aggressively.

HTTP 5xx and maintenance responses do not discard the saved authorization.
If the website fallback also fails, the last good cached profile is retained.
Use **Refresh** after the service recovers; repeating OAuth is unnecessary for
these errors. CAPI failures identify the endpoint and HTTP
status in the application log and include Frontier's support reference when
available. Response bodies and authorization tokens are excluded from these
diagnostics.

Selecting **Unlink Frontier** removes only the commander currently selected in
the console and its cached profile from the device; other linked commanders
remain available. If a manually selected account is unlinked, the console
returns to **Automatic**.
Frontier can also revoke an authorization independently; SrvSurvey then returns
that commander to the disconnected state the next time it attempts to refresh.

## References

- [Frontier developer documentation](https://user.frontierstore.net/developer/docs)
- [EDCD notes for Frontier OAuth 2](https://github.com/EDCD/FDevIDs/blob/master/Frontier%20API/FrontierDevelopments-oAuth2-notes.md)
- [EDCD catalog of Frontier CAPI endpoints](https://github.com/EDCD/FDevIDs/blob/master/Frontier%20API/FrontierDevelopments-CAPI-endpoints.md)
- [Community notes on Frontier's website API](https://gist.github.com/corenting/b6ac5cf8f446f54856e08b6e287fe835)
- [SrvSurvey privacy statement](PRIVACY.md)

## Commander workspace readouts

Select the sidebar’s Active Commander card to open the Frontier workspace.
The Commander tab shows ranks, then a permanently visible horizontal faction
reputation row and a full-width expandable Owned fleet list. Only one owned
ship is marked current. Debt is omitted when its balance is zero. Current Ship,
Fleet Carrier, Market, Shipyard, and Community Goals retain their own tabs.

Journal observations and Frontier responses are reconciled using their observed
times. Frontier freshness uses the request start after throttling, not the
response arrival time. A request begun after a journal observation can supersede
it; a delayed response must not replace journal changes made while in flight.
Personal and squadron carrier identities and readouts remain separate.
