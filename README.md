# Pepper.SFX: Upgrade From Free

Moves a Unity project from the **free version** of [Pepper.SFX](https://peppersfx.com) to the **full version**
without losing anything you made in free.

The free version ships as compiled DLLs; the full version is C# source. Unity tracks your assets' script references
by *asset identity*, so swapping the DLLs for source makes every Audio Event, container, bus and scene component show
**"Missing (Mono Script)"**. Your data is **not** lost: the references just point at an asset that no longer exists.
This package's **Upgrade From Free** window rewrites them all, once, and gets your own scripts ready for the full version.
It takes about five minutes.

It's its own package because it has to outlive free: you install it next to free, then remove free, and it's still
there to finish the job. Neither free nor full contains it. It's editor-only and never goes into a build.

---

## Which free versions it works from

**Free 3.0.0 or later: everything comes across.** Every script a project can save (in an asset, a scene or a prefab)
is in this package's map.

**Free 2.x: almost everything.** A few things free had then and no longer has stay missing, and the dry run reports
them as unmatched:
- the Mixer's layout (`Assets/Settings/Audio/MixerLayout.asset`): delete it, and the full version's Mixer makes a new
  one;
- any Visualizer Source Channel assets: make them again from `Create ▸ PepperSFX ▸ Settings`;
- the Convolution Reverb Dev Tester component, which no longer exists: remove it.

Updating free to the latest version first doesn't change this.

---

## The two rules

> ⚠️ **1. Have a full copy of your project before you start:** a version control commit, or a copy of the whole project
> folder. The tool zips the files it changes, but that isn't a backup of your project.

> ⚠️ **2. While your assets show "Missing (Mono Script)", do NOT save them, and don't change project settings.**
> Your data is still in the files, and the tool needs them as they were. Don't edit audio assets, don't Ctrl+S scenes, and
> say no to any "save scene?" prompt. Just follow the steps.

---

## Steps

**0. Back up.** Commit to version control. **No version control? Close Unity and copy the whole project folder somewhere
else.** Don't skip this. Have the full version downloaded from the Unity Asset Store.

**1. Install this package**, while free is still installed:
`Window ▸ Package Manager ▸ + ▸ Install package from git URL`, and paste

```
https://github.com/IamAmirPepper/Pepper.SFX_Upgrade.git
```

A dialog says the free version is in the project and lists these steps. That's this package. Click **Open Upgrade Window**:
it opens and runs Preflight. (The window is also at `Window ▸ PepperSFX ▸ Setup ▸ Upgrade From Free`, with a **Run
Preflight** button.) From then on, Preflight runs again by itself each time Unity compiles, so the window always shows where
you are.

**2. Do what Preflight says, BEFORE you remove free.** You want the box under the checks to say **"✓ Ready: you can remove
the free version now"**. Lines marked **▸** are steps you haven't come to yet, not errors.
   - **If there's an *"Add the full version to my assembly definitions"* button, click it.** You only see it if your scripts
     are in assembly definitions (`.asmdef` files) of your own. Unity adds free's DLLs to those by itself, but never the full
     version, so without this your scripts would stop compiling. The button adds it to every one that needs it, and changes
     nothing else in them. It's safe to do now, while free is still installed.
   - **If *"files that use Pepper are saved in binary"* is ✗, fix it now, while free is still installed:** set
     `Edit ▸ Project Settings ▸ Editor ▸ Asset Serialization ▸ Mode` to **Force Text**. If it says that already, choose
     Mixed, then Force Text again. Run Preflight again.
   - **Don't go on until it says Ready.** Once free is gone, Unity can't convert your prefabs to text any more, and the tool
     can't read them.

**3. Remove the free package.**
`Window ▸ Package Manager ▸ In Project ▸ Pepper's SFX System ▸ Remove`.
Your audio assets now show *Missing (Mono Script)*, and if your own scripts use Pepper, the Console shows errors in them.
**Both are expected**, and both are gone by the end. Remember rule 2. If you close Unity here and it asks *Enter Safe Mode?*
when you open it again, choose **Ignore**.

**4. Import the full version** from the Asset Store (`Window ▸ Package Manager ▸ My Assets ▸ Pepper.SFX ▸ Download ▸
Import`), and wait for Unity to finish compiling. The errors in your scripts go away.
   - **Never import it before removing free.** Some of its files (the icons and the reverb plugin) can't be copied in while
     free holds the same ones, so they're left out. If you did, remove free, then import the full version again.

**5. Go back to the window.** Preflight has run again, and now it must say **"✓ Everything is in place"**. If it doesn't:
   - *UpgradeMap.json*: it comes with this package. If it isn't found, see Troubleshooting.
   - *Every file that uses Pepper is saved as text*: if it's ✗ now, **don't switch to Force Text**. Free has to come back
     first; see Troubleshooting.
   - *The free version is still installed*: finish step 3.
   - *Your assembly definitions*: click the **Add the full version to my assembly definitions** button (step 2).
   - *The full version*: the line says what's wrong: it isn't in the project, Unity is still compiling, or a script doesn't
     compile.

**6. Scan Project (Dry Run).** Nothing is written. Read the report:
   - The file and reference counts should look right for the size of your project.
   - *"Types with no script of their own in the full version"*, if it's there, lists classes that were in free and that the
     tool can't match. They're reported and left alone, never guessed at.
   - *"Script references are empty"*: nobody can tell what they pointed at, so they're left alone. Some Unity files always
     have a few (URP's `DefaultVolumeProfile`, for example). If one of your audio assets still shows a missing script at the
     end, restore that file from your backup and run the tool again.

**7. Apply.** Type `UPGRADE`, click Apply, confirm. The files it changes are zipped to
`<project>/Backups/UpgradeFromFree_<date>.zip` first. It changes all of them or none: if one can't be written, the others
are put back and the window says which one it was.

**8. If Unity asks about scenes that were modified externally, click Reload.** If it doesn't ask, reopen your scene
(`File ▸ Open Scene`) without saving it.

**9. Check the result.** The window has verified it: you want *"✓ Verified: no references to the free DLLs remain."* Then
**press Play**. Everything you made in free (events, containers, buses, zones, prefabs) works as before.

**10. Remove this package** (`Window ▸ Package Manager ▸ In Project ▸ Pepper.SFX Upgrade From Free ▸ Remove`). It's
only needed once. Keep your backup and the zip in `Backups/` until you're happy.

---

## Troubleshooting

| Problem | Fix |
|---|---|
| You already swapped free for full, and your own scripts don't compile (*"The type or namespace name 'AudioSystem' could not be found"*) | Your assembly definitions don't have the full version yet. 1. Install this package (step 1), or update it: `Window ▸ Package Manager ▸ In Project ▸ Pepper.SFX Upgrade From Free ▸ Update`. 2. **Close Unity and open the project again.** Unity loads no new code while scripts have errors, only when it starts. If it asks to save the scene, choose **Don't Save**. If it asks *Enter Safe Mode?*, choose **Ignore**. 3. In the pop-up, click **Open Upgrade Window** (or open `Window ▸ PepperSFX ▸ Setup ▸ Upgrade From Free` and run Preflight). 4. Click **Add the full version to my assembly definitions**, then go on from step 5. |
| You installed or updated this package, but the window isn't in the menu, or it hasn't changed | Your project has scripts that don't compile, and Unity loads no new code until they do. Close Unity without saving the scene and open the project again, as above. |
| You're in Safe Mode and the PepperSFX menu isn't there | Click **Exit Safe Mode** at the top of the editor, then do the same as above. |
| Preflight: *these packages use Pepper … but Unity keeps them read-only* | A package from GitHub or a registry uses Pepper. Copy its folder from `Library/PackageCache` into your project's `Packages` folder, which makes it yours to change, and run Preflight again: the button then does the rest. |
| Preflight: *files that use Pepper are saved in binary*, and **free is already gone** | Nothing is lost, but don't switch to Force Text yet: with free gone, Unity leaves your prefabs in binary. 1. If the full version is in the project, delete its folder. 2. Install free again. 3. Set Asset Serialization to Mixed, then to Force Text. 4. Run Preflight; when the line is ✓, go on from step 3. |
| You switched to Force Text after removing free (older versions of this guide said to) | The same fix as above. It works even if you already ran Apply. |
| Preflight: *UpgradeMap.json not found* | This package didn't install completely. Remove it and install it again (step 1). |
| Preflight: *the free version is still installed*, after you removed it | The free package is still installed. Remove it in the Package Manager; deleting its files by hand isn't the same. |
| Preflight: *the full version isn't in the project yet* | Import it (step 4) and wait for Unity to finish compiling. |
| Preflight: *the full version was imported while the free version was still here* | Remove free, then import the full version again: some of its files were left out the first time. |
| Preflight: *Unity can't load it until every script compiles* | Your assembly definitions are ready, so something else is wrong. Fix the errors in the Console; any script in the project counts, not only yours. |
| The full version's icons are missing, or its convolution reverb doesn't work | It was imported while free was still installed. Import it again. |
| Dry run finds 0 references but my assets are missing scripts | Either the missing scripts belong to something else, or the assets were saved while missing. Restore them from your backup and run it again. |
| *… couldn't be written, so nothing was changed* | Another program has that file open. Close it and try again. |
| *… file(s) are read-only, so nothing was changed* | Your version control (Perforce, for example) locks files until you check them out. Check out the ones listed and try again. |
| Something sounds wrong after upgrading | Restore your backup and get in touch with the window's report and the Console log. |
| I need to undo everything | Go back to your backup from step 0. Without one: unzip every `Backups/UpgradeFromFree_<date>.zip` over the project folder, the newest first, remove the full version and reinstall free. A folder named `OutsideTheProject` in a zip holds files of a package you keep elsewhere on your disk: copy those back there. |

**Safe to run again:** after a successful upgrade, Dry Run and Apply simply find nothing to do.

---

## License

Free to use in any of your projects, and to change for your own use. You can't resell or re-upload the package
itself. It never goes into your builds. See [LICENSE.txt](./LICENSE.txt).

---

## About

Made by Amir Pepper. The free and full versions, the guides and support: [peppersfx.com](https://peppersfx.com).
