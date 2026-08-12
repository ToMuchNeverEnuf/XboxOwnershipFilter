# Building Xbox Ownership Filter

## Requirements

- Visual Studio 2022 with the ".NET desktop development" workload
- .NET Framework 4.6.2 targeting pack (installable from the Visual Studio Installer's
  Individual components tab)
- Playnite installed, for testing and for Toolbox packaging

The PlayniteSDK NuGet package restores automatically on first build.

## Build

1. Close Playnite. It locks the output DLL, and a build against a locked file silently
   leaves the old binary in place.
2. Open `XboxOwnershipFilter.sln` in Visual Studio.
3. Build (Ctrl+Shift+B).

Output lands in `bin\Debug` (or `bin\Release`). `extension.yaml`, `icon.png`, and the
`Localization` folder are set to copy on every build; if the plugin fails to load with a
`FileNotFoundException` naming nothing useful, a missing `Localization` folder in the output
is the usual cause.

## Run against a local Playnite

Playnite → Settings → For developers → add the full path to this project's `bin\Debug`
folder under External Extensions, then restart Playnite. Point it at `bin\Debug`, not the
project root.

## Test classification without an account

The manager window's Advanced section has **Simulate from CSV**, which runs the real
classification engine against manufactured data with no sign-in and no network. See
`docs/SIMULATION.md` for the column format and `docs/simulation-sample.csv` for a starting
file covering the known edge cases.

## Package for distribution

```powershell
& "$env:LocalAppData\Playnite\Toolbox.exe" pack "C:\Dev\XboxOwnershipFilter\bin\Debug" "C:\Dev\dist"
```

This produces a `.pext` installer. Before sharing it, install it on a machine (or profile)
that does not have the External Extensions entry, and verify the installed folder contains
the DLL, `extension.yaml`, `icon.png`, and `Localization\`.

## Sanity checklist

- [ ] VS 2022 with .NET desktop development and the 4.6.2 targeting pack
- [ ] NuGet restored PlayniteSDK
- [ ] Build succeeded with Playnite closed
- [ ] `.dll`, `extension.yaml`, `icon.png`, and `Localization\` present in the output folder
- [ ] Plugin loads in Playnite and both menu entries appear
