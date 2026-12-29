# Pepper.SFX: Upgrade From Free

Moves a Unity project from the **free version** of [Pepper.SFX](https://peppersfx.com) to the **full version**
without losing anything you made in free.

The free version ships as compiled DLLs; the full version is C# source. Unity tracks your assets' script references
by *asset identity*, so swapping the DLLs for source makes every Audio Event, container, bus and scene component show
**"Missing (Mono Script)"**. Your data is **not** lost: the references just point at an asset that no longer exists.
This package's **Upgrade From Free** window rewrites them all, once. It takes about five minutes.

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

A dialog says the free version is in the project and lists these steps. That's this package; click **Later** and
carry on.

**2. Run Preflight now, BEFORE you remove free.** Open `Window ▸ PepperSFX ▸ Setup ▸ Upgrade From Free` and click **Run
Preflight**. You want the box under the checks to say **"✓ Ready: you can remove the free version now"**. Lines marked
**▸** are steps you haven't come to yet, not errors.
   - **If *"files that use Pepper are saved in binary"* is ✗, fix it now, while free is still installed:** set
     `Edit ▸ Project Settings ▸ Editor ▸ Asset Serialization ▸ Mode` to **Force Text**. If it says that already, choose
     Mixed, then Force Text again. Run Preflight again.
   - **Don't go on until it says Ready.** Once free is gone, Unity can't convert your prefabs to text any more, and the tool
     can't read them.

**3. Remove the free package.**
`Window ▸ Package Manager ▸ In Project ▸ Pepper's SFX System ▸ Remove`.
Your audio assets now show *Missing (Mono Script)*, and if your own scripts use Pepper, the Console shows errors in them.
**Both are expected.** Remember rule 2.

**4. Import the full version** from the Asset Store (`Window ▸ Package Manager ▸ My Assets ▸ Pepper.SFX ▸ Download ▸
Import`), and wait for Unity to finish compiling. The errors in your scripts go away.
   - **Never import it before removing free.** Some of its files (the icons and the reverb plugin) can't be copied in while
     free holds the same ones, so they're left out. If you did, remove free, then import the full version again.
   - **If your scripts are in assembly definitions of your own,** their errors stay. Free's DLLs were added to them
     automatically; the full version has to be added by hand. Select each of those assembly definitions, add
     **SFXSystem.Runtime** under *Assembly Definition References* (and **SFXSystem.Editor** if its code uses
     `AudioSystemEditor`), and click Apply. Preflight lists the ones to change.

**5. Run Preflight again,** in the same window (it starts empty each time Unity reloads your scripts). Now it must say
**"✓ Everything is in place"**. If it doesn't:
   - *UpgradeMap.json*: it comes with this package. If it isn't found, see Troubleshooting.
   - *Every file that uses Pepper is saved as text*: if it's ✗ now, **don't switch to Force Text**. Free has to come back
     first; see Troubleshooting.
   - *The free version is still installed*: finish step 3.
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
`<project>/Backups/UpgradeFromFree_<date>.zip` first.

**8. Verify.** Click Verify. You want *"✓ Verified: no references to the free DLLs remain."*

**9. Reopen your scene** (`File ▸ Open Scene`) so the editor reloads the fixed references, then **press Play**.
Everything you made in free (events, containers, buses, zones, prefabs) works as before.

**10. Remove this package** (`Window ▸ Package Manager ▸ In Project ▸ Pepper.SFX Upgrade From Free ▸ Remove`). It's
only needed once. Keep your backup and the zip in `Backups/` until you're happy.

---

## Troubleshooting

| Problem | Fix |
|---|---|
| Preflight: *files that use Pepper are saved in binary*, and **free is already gone** | Nothing is lost, but don't switch to Force Text yet: with free gone, Unity leaves your prefabs in binary. 1. If the full version is in the project, delete its folder. 2. Install free again. 3. Set Asset Serialization to Mixed, then to Force Text. 4. Run Preflight; when the line is ✓, go on from step 3. |
| You switched to Force Text after removing free (older versions of this guide said to) | The same fix as above. It works even if you already ran Apply. |
| Preflight: *UpgradeMap.json not found* | This package didn't install completely. Remove it and install it again (step 1). |
| Preflight: *the free version is still installed*, after you removed it | The free package is still installed. Remove it in the Package Manager; deleting its files by hand isn't the same. |
| Preflight: *the full version isn't in the project yet* | Import it (step 4) and wait for Unity to finish compiling. |
| Preflight: *the full version was imported while the free version was still here* | Remove free, then import the full version again: some of its files were left out the first time. |
| Preflight: *Unity can't load it until every script compiles* | Fix the errors in the Console. If the line lists assembly definitions of yours, add the full version to them (step 4). |
| The full version's icons are missing, or its convolution reverb doesn't work | It was imported while free was still installed. Import it again. |
| Dry run finds 0 references but my assets are missing scripts | Either the missing scripts belong to something else, or the assets were saved while missing. Restore them from your backup and run it again. |
| Report: *your asmdef references the free DLLs* | One of your own assembly definitions lists the DLL under `precompiledReferences`. Change it to an assembly-definition reference yourself (step 4): the tool never edits your code. |
| Something sounds wrong after upgrading | Restore your backup and get in touch with the window's report and the Console log. |
| I need to undo everything | Go back to your backup from step 0. Without one: unzip `Backups/UpgradeFromFree_<date>.zip` over the project folder, remove the full version and reinstall free. |

**Safe to run again:** after a successful upgrade, Dry Run and Apply simply find nothing to do.

---

## License

Free to use in any of your projects, and to change for your own use. You can't resell or re-upload the package
itself. It never goes into your builds. See [LICENSE.txt](./LICENSE.txt).

---

## About

Made by Amir Pepper. The free and full versions, the guides and support: [peppersfx.com](https://peppersfx.com).
