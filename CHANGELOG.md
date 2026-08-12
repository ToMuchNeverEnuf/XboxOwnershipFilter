# Changelog

## 1.2.0

Safety and correctness pass following an external code review.

- Fixed: opening the manager and pressing Save, without changing anything, marked every
  detected game as "not owned". The tickbox reflects the manual list alone, so when detection
  supplied the ownership every row looked unticked, and saving recorded all of them as
  deliberate vetoes. A veto is now only ever recorded where one was actually made.
- Fixed: loading the list ran the same code as clicking a checkbox, so simply opening the
  window could alter state.
- The library list can be filtered by category, source, and reason, with a count of what is
  showing.
- Games detection examined and found no entitlement for now read "Checked, no", separately
  from games added since the last run, which read "Not checked". Both are filterable, so a
  library that has grown since the last detection is easy to spot.
- A one-time note explains how to include console and uninstalled games, since Playnite omits
  them by default and their absence looks like a detection failure.

- Excluded games are only removed once their protection against reimport is confirmed. A game
  whose exclusion could not be established is now left in the library and reported, instead of
  being deleted and silently reappearing on the next Xbox library refresh.
- A detection run that lost data no longer replaces a good result. Catalog failures and page
  limits are counted, and an incomplete run keeps the previous snapshot rather than letting a
  network problem reclassify games as not owned.
- Games no longer sold anywhere are reported as "No longer sold" instead of "Bought". They
  still count as owned, but the report no longer claims more certainty than the data supports.
- Treating owned add-ons as owning the base game is now off by default, because people also
  buy add-ons for games they only access through Game Pass.
- New: run the classification rules against a CSV of manufactured entitlements, with no
  sign-in and no network. See docs/SIMULATION.md.
- The ownership ledger is now written atomically, and carries a schema version.
- Sign-in completion is recognised by validating Microsoft's redirect URL rather than by
  searching page text.
- Report files are protected against spreadsheet formula injection.
- SECURITY.md and BUILD.md rewritten to describe what the plugin actually does.
- Rate limiting is now respected: a 429 response with Retry-After is waited out rather than
  retried immediately, and server errors back off exponentially instead of failing the run.
- One shared HTTP connection pool for the plugin's lifetime, rather than a new client per
  operation.
- Sign-in waits on a completion signal instead of polling, so an already-signed-in account
  proceeds in about a second rather than up to ten.
- New under Advanced: "Sign out" discards the in-memory token, and "Sign out and forget
  account" also ends the session at Microsoft and clears the browser cookies, so the next run
  asks which account to use.
- Signing out now works before detection has been run in the session, and shows progress
  while it happens.
- The manager window was rebuilt around the game list. The three action dropdowns now sit on
  one row, the explanatory paragraphs moved into an information tooltip, and Advanced opens as
  its own window instead of an expander, which together roughly halved the space the header
  takes.
- Tabs moved to the left edge and restyled as flat navigation rows: transparent at rest, a
  faint wash on hover, the theme accent when selected.
- The Category column and the dropdown labels above it share a colour: green for owned,
  dimmed for console-only because it cannot be launched on a PC, and the theme's warning
  colour for Game Pass. Selected rows use darker variants so the text stays readable against
  the selection highlight.
- Information icons are larger and appear almost immediately, and the Advanced window uses
  them in place of its explanatory paragraphs.
- New "Reset everything" under Start over, clearing vetoes, manual ticks, and detection at
  once.
- The owned list's buttons now read "Check all shown" and "Uncheck all shown".
- PlayniteSDK updated from 6.15.0 to 6.16.0.
- SECURITY.md now states the authentication facts explicitly and documents the legacy
  implicit flow as a known limitation.

## 1.1.0

Automatic detection of owned Xbox games.

- Reads Store entitlements after a Microsoft account sign-in, so ownership no longer has to be
  ticked by hand
- Classifies each entitlement as bought, bundled, free to play, add-on ownership, a Games with
  Gold or promotional grant, or a demo, and lets you choose which of those count
- Three playability groups with independent actions: owned with a PC build, owned console only,
  and Game Pass
- Matches console titles by Xbox title id, and reconciles alternate editions of the same game
- Reports: detection.csv explains every verdict, unmatched.csv explains every gap, audit.csv
  records every change made to the library
- Unticking a detected game is remembered and survives later detection runs
- Rolling backups of the ownership ledger, and a guard against replacing it with a near-empty one
- Store region is configurable under Advanced
- Exclude is hidden behind Advanced and off by default

## 1.0.0

- Manual ownership list with tag, hide, and exclude actions
- Restores excluded games with their playtime after an Xbox library refresh
