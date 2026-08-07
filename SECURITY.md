# Security notes

## Version 1.0

**This version stores no credentials and makes no network requests.**

Everything it persists lives in one file:

```
%AppData%\Playnite\ExtensionsData\9f2c1a44-6b3d-4c8e-a1f7-2d5e8b0c3a91\ownership.json
```

That file contains package family names, game titles, playtime figures, and timestamps.
Nothing in it is sensitive, so it is stored as plain readable JSON on purpose. Users
should be able to inspect, back up, hand-edit, and version-control it.

The plugin does not read the Xbox library plugin's token files.

## Version 1.1 and later (planned authentication)

Automatic ownership detection requires a Microsoft account sign-in. The following are
requirements, not suggestions.

### What gets stored

Only the OAuth **refresh token**. Access tokens and XSTS tokens are derived at runtime,
held in memory, and never written to disk. This keeps the persisted blast radius to a
single credential that can be revoked from the user's Microsoft account page.

### How it gets stored

Use Windows DPAPI:

```csharp
ProtectedData.Protect(bytes, entropy, DataProtectionScope.CurrentUser);
```

**Do not** copy the approach used by Playnite's built-in library plugins. Theirs is
AES-256-CFB with PBKDF2-SHA1 at 1000 iterations, keyed on the user's Windows SID. That
has three problems:

1. The SID is not a secret. It is readable from the registry and from file ACLs by
   anything running on the machine.
2. 1000 PBKDF2 iterations is far below current guidance.
3. CFB with no MAC provides no integrity checking, so the ciphertext is malleable and
   tampering is undetectable.

It is obfuscation, not protection. DPAPI ties key material to the OS account credential
and keeps it in LSA, so a copied token file is worthless on another machine or under
another account.

Add per-installation random entropy stored in the settings file. An attacker then needs
both files rather than one. Cheap, and it defeats naive single-file scrapers.

### Scope

Request the minimum:

```
XboxLive.signin XboxLive.offline_access
```

No profile write scopes. No purchase scopes. No mail. The worst case for a stolen token
should be that somebody learns which games the user owns.

### Public client

This is a public OAuth client. Never embed a client secret. There is nowhere to put one
in a distributed desktop plugin that is not trivially extractable, and shipping one
creates a false impression of security.

### Sign-in flow

Authentication happens in Playnite's CEF web view, navigated to the genuine
`login.live.com` authorize URL. The plugin reads only the `code=` parameter off the
redirect. It must never render a custom credential form, intercept keystrokes, or
otherwise touch the user's password. Users are right to be suspicious of in-app login
windows, and the readme should say plainly what this one does.

### Operational rules

- Never log token values. Scrub before any call to the logger, including exception paths.
- Restrict the token file ACL to the current user.
- Provide a "Sign out" action that deletes the token file and revokes server side.
- Document exactly what is stored and where, in the readme, in plain language.

### What this does not protect against

An infostealer or any other malware already running under the user's Windows account can
decrypt DPAPI CurrentUser data, because by definition it is that user. No user-mode
storage scheme on Windows changes this. The honest mitigation is scope minimisation:
keep the credential read-only and narrow, so a compromise leaks a game list rather than
purchasing power.

## Distribution

- Publish full source.
- Tag releases and attach the `.pext` to the tagged release, so the shipped binary maps
  to a specific commit.
- Note the SHA-256 of each release artifact in the release notes.
