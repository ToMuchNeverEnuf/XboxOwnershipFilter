# Changelog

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
