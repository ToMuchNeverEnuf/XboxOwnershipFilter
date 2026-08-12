# Building and installing this plugin

Written for somebody who has never built a Playnite extension. Follow it in order.

Total time on a clean machine: roughly an hour, most of it the Visual Studio installer.

---

## Step 0: Understand what you are about to do

A Playnite plugin is a .NET Framework class library, a `.dll`, plus a manifest file
called `extension.yaml`. Playnite scans its `Extensions` folder at startup, reads each
manifest, loads the named `.dll`, and finds the class inheriting `GenericPlugin`.

So the whole job is: compile the source into a `.dll`, drop the `.dll` plus the manifest
and support files into a folder, restart Playnite.

---

## Step 1: Get a build toolchain

### VS Code is not Visual Studio

These are two unrelated products with confusingly similar names:

| | What it is | Can build this? |
|---|---|---|
| **VS Code** | A text editor, ~100 MB, cross-platform | No, not on its own |
| **Visual Studio 2022** | A full IDE with compiler, debugger, and designers, several GB, Windows only | Yes |

VS Code has no Workloads or Individual components tabs. Those belong to the Visual
Studio Installer, a separate program. If VS Code is all you have, there is nothing to
check or configure in it; you need a separate install.

### Check what you actually have first

Run this from the project folder:

```powershell
powershell -ExecutionPolicy Bypass -File .\Check-BuildEnvironment.ps1
```

It reports any Visual Studio or Build Tools installations, where MSBuild lives, which
.NET Framework targeting packs are present, and what to do next. It installs nothing.

Some machines already have a VS product from a game engine, an SDK, or a driver package,
in which case you may only need to add a component rather than install several gigabytes.

### Option A: Visual Studio 2022 Community (recommended for a first plugin)

From `visualstudio.microsoft.com/vs/community/`. Free. Roughly 7 to 10 GB installed.

In the installer, **Workloads** tab, check:

- **.NET desktop development**

Then the **Individual components** tab, and check:

- **.NET Framework 4.6.2 targeting pack**

That last one is the commonly missed step. The .NET desktop workload installs the 4.7.2
and 4.8 packs but not 4.6.2, and the resulting error message does not name the actual
problem.

You get a real debugger, breakpoints inside Playnite, and a XAML designer for the two
window layouts. Worth the disk space while you are learning.

### Option B: Build Tools only, keep VS Code as your editor

If you would rather not install a full IDE, get **Build Tools for Visual Studio 2022**
from the same download page, under "Tools for Visual Studio". Roughly 2 to 3 GB.

Select the **.NET desktop build tools** workload, which is described as tools for building
WPF, Windows Forms, and console applications in C#, Visual Basic, and F#. Add the **.NET
Framework 4.6.2 targeting pack** from Individual components.

Or install it unattended:

```powershell
.\vs_BuildTools.exe --add Microsoft.VisualStudio.Workload.ManagedDesktopBuildTools `
                    --add Microsoft.Net.Component.4.6.2.TargetingPack `
                    --includeRecommended --passive
```

Then build from the command line. Because the project uses `PackageReference`, MSBuild
can restore and build in one shot:

```powershell
$msbuild = & "${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer\vswhere.exe" `
    -products * -requires Microsoft.Component.MSBuild `
    -find 'MSBuild\**\Bin\MSBuild.exe' | Select-Object -First 1

& $msbuild XboxOwnershipFilter.csproj /t:Restore,Build /p:Configuration=Release
```

Trade-offs: no debugger, and VS Code's C# extension handles old-style non-SDK `.csproj`
files poorly, so IntelliSense will be patchy. Fine for editing, annoying for diagnosis.

### If the 4.6.2 targeting pack is a hassle

You can skip it. Open `XboxOwnershipFilter.csproj` and change:

```xml
<TargetFrameworkVersion>v4.6.2</TargetFrameworkVersion>
```

to `v4.7.2` or `v4.8`, whichever the check script says you have.

Every .NET Framework 4.x version shares a single CLR and installs in place, so
`TargetFrameworkVersion` only selects which reference assemblies the compiler reads. A
plugin built against 4.8 loads fine in Playnite, and Windows 10 and 11 both ship 4.8 in
the box. NuGet also resolves the SDK's `net462` assets for a higher target without
complaint.

Do not go the other direction and target lower than 4.6.2. The Playnite SDK is built for
`net462` and will not resolve.

---


## Step 2: Fix the folder structure

The files arrived as a flat list, but the project expects subfolders. There is a script
to sort this out.

Put every downloaded file into one folder, for example
`C:\Dev\XboxOwnershipFilter\`. Then open PowerShell there and run:

```powershell
cd C:\Dev\XboxOwnershipFilter
powershell -ExecutionPolicy Bypass -File .\Setup-Project.ps1
```

It creates the folders, moves each file where it belongs, and tells you if anything is
missing. When it finishes you should have:

```
XboxOwnershipFilter\
    App.xaml
    BUILD.md
    Check-BuildEnvironment.ps1
    extension.yaml
    icon.png
    SECURITY.md
    Setup-Project.ps1
    XboxOwnershipFilter.csproj
    XboxOwnershipFilter.sln
    XboxOwnershipFilterPlugin.cs
    Localization\
        en_US.xaml
    Models\
        FilterAction.cs
        ManagedState.cs
    Properties\
        AssemblyInfo.cs
    Services\
        IOwnershipSource.cs
        LibraryFilterService.cs
        ManualOwnershipSource.cs
        OwnershipStore.cs
    Settings\
        FilterSettings.cs
        FilterSettingsView.xaml
        FilterSettingsView.xaml.cs
        FilterSettingsViewModel.cs
    ViewModels\
        ManagerViewModel.cs
    Views\
        ManagerView.xaml
        ManagerView.xaml.cs
```

If the script reports missing files, download those and run it again. It is safe to run
repeatedly.

---

## Step 3: Open and build

1. Double-click `XboxOwnershipFilter.sln`.
2. Wait for the status bar to finish. On first open, Visual Studio downloads the
   `PlayniteSDK` NuGet package (version 6.15.0). This needs an internet connection and
   takes a few seconds.
3. If it does not restore automatically: right-click the solution in Solution Explorer,
   choose **Restore NuGet Packages**.
4. Set the configuration dropdown in the toolbar to **Release**.
5. **Build > Build Solution**, or Ctrl+Shift+B.

You want to see `Build succeeded` in the Output window.

### If the build fails

**`The reference assemblies for .NET Framework v4.6.2 were not found`**
The targeting pack from Step 1 is missing. Reopen the Visual Studio Installer, click
**Modify**, and add it from Individual components.

**`Playnite.SDK could not be found` or hundreds of "type not found" errors**
NuGet restore did not run. Do Step 3.3 manually, then rebuild.

**`Version 6.15.0 of package PlayniteSDK could not be found`**
Your Playnite is older than the SDK version I pinned. Open `XboxOwnershipFilter.csproj`
in a text editor, find `<Version>6.15.0</Version>`, and drop it to `6.11.0`. Rebuild. The
SDK is backward compatible within version 6, so a lower number is safe.

**Errors mentioning `ImportExclusionItem`**
That type arrived in a later SDK 6.x release. Go the other way: raise the version, or
update Playnite.

---

## Step 4: Find your Extensions folder

This depends on how Playnite is installed.

**Normal install:**
```
%AppData%\Playnite\Extensions\
```

**Portable install:**
```
<folder containing Playnite.DesktopApp.exe>\Extensions\
```

Paste the path into Explorer's address bar to confirm it exists. You should see folders
for extensions you already have.

---

## Step 5: Install it

Create a new folder inside `Extensions`:

```
Extensions\XboxOwnershipFilter\
```

From your build output at `bin\Release\`, copy these into it:

- `XboxOwnershipFilter.dll`
- `extension.yaml`
- `icon.png`
- the `Localization` folder

Then fully close Playnite and start it again. Playnite only scans for extensions at
startup, so a window close is not enough. Check Task Manager if you are unsure.

To confirm it loaded: **Main menu > Extensions**. You should see "Xbox Ownership Filter"
listed. If it is missing, open `%AppData%\Playnite\playnite.log`, search for
`XboxOwnershipFilter`, and the load error will be there.

---

## Step 6: First run, in the safe order

The plugin ships disabled on purpose. Do this sequence and nothing can go wrong.

1. **Main menu > Extensions > Xbox Ownership Filter > Manage owned games and exclusions**
2. On the **Xbox library** tab, confirm the list matches what you expect. It is sorted by
   playtime descending. If this list is empty, the Xbox library plugin GUID does not match
   your install, and nothing else will work until that is sorted.
3. Tick every game you actually bought on Xbox or the Microsoft Store. Use the search box
   and the **Played 1h+** button to move faster.
4. Click **Save**.
5. **Main menu > Extensions > Xbox Ownership Filter > Preview changes.** Read the list.
   Nothing has been written yet. This is your last checkpoint.
6. If the preview looks right, go to **Settings > Extensions > Xbox Ownership Filter** and
   set the action to **TagOnly**. Save.
7. **Run filter now.** Check your library. Everything should still be visible, just tagged.
8. Once you trust it, move up to **Hide** or **HideAndTag**.

Leave **Exclude** alone until you have run in Hide mode for a while. Exclude destroys
playtime data and that is not recoverable.

The action dropdown shows raw enum names like `HideAndTag`. Cosmetic, and worth cleaning
up before you publish.

---

## Step 7: The development loop

Once you start changing code, this is the cycle:

1. Close Playnite completely.
2. Rebuild in Visual Studio.
3. Copy the new `.dll` over the old one.
4. Start Playnite.

Playnite holds a file lock on the loaded `.dll`, so step 1 is mandatory. If the copy fails
with "file in use", Playnite is still running.

Save yourself the manual copying with a post-build event. In Visual Studio: right-click
the project, **Properties > Build Events > Post-build event command line**:

```
xcopy /Y /E "$(TargetDir)*" "%AppData%\Playnite\Extensions\XboxOwnershipFilter\"
```

To attach a debugger and hit breakpoints: build in **Debug**, copy both the `.dll` and the
`.pdb`, start Playnite, then in Visual Studio use **Debug > Attach to Process** and pick
`Playnite.DesktopApp.exe`.

For logging, `logger.Info(...)` calls land in `%AppData%\Playnite\playnite.log`. Keep it
open in a tail viewer while testing.

---

## Step 8: Packaging for release

When you are ready to share it, Playnite ships a tool that builds the `.pext` file people
install by double-clicking. It lives in your Playnite install folder as `Toolbox.exe`.

```
"C:\Program Files\Playnite\Toolbox.exe" pack "C:\Dev\XboxOwnershipFilter\bin\Release" "C:\Dev\output"
```

The first path is the folder holding your built files, the second is where the `.pext`
gets written. Verify the manifest first if you like:

```
"C:\Program Files\Playnite\Toolbox.exe" verify addon "C:\Dev\XboxOwnershipFilter\extension.yaml"
```

Before publishing, edit `extension.yaml` and replace the placeholder source URL with your
real repository. Bump `Version` on every release; Playnite's add-on database uses it to
offer updates.

---

## Sanity checklist

- [ ] VS 2022 with .NET desktop development and the 4.6.2 targeting pack
- [ ] `Setup-Project.ps1` ran clean with no missing files
- [ ] NuGet restored `PlayniteSDK`
- [ ] Release build succeeded
- [ ] `.dll`, `extension.yaml`, `icon.png`, and `Localization\` copied to the extension folder
- [ ] Playnite fully restarted
- [ ] Plugin appears under Main menu > Extensions
- [ ] Manager window lists your Xbox games
- [ ] Preview output looks correct before enabling any action
