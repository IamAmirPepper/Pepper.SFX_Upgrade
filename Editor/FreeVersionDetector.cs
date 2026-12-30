#if UNITY_EDITOR
using UnityEditor;
using UnityEngine;

namespace AudioSystem.UpdateToPaid.Editor
{
    /// <summary>
    /// Install-time guide (Slice 4, docs/UpdateToPaid/PLAN.md §4). This package is installed next to
    /// the FREE package (precompiled DLLs), so the usual moment this fires is right after installing
    /// it: it walks the user through removing free, importing full (source) and running the window.
    /// It fires again if free is still there once full is imported (the two collide on assembly
    /// names), and when free is gone but the user's assembly definitions don't have the full version yet,
    /// so their scripts don't compile (someone who skipped Preflight). Instructs only; never changes anything.
    /// Once per editor session; the free-version one can be turned off for the project.
    ///
    /// <para>Best-effort by nature: if a duplicate-assembly error blocks this assembly from
    /// compiling too, the dialog can't show; the README's steps remain the fallback.</para>
    /// </summary>
    [InitializeOnLoad]
    internal static class FreeVersionDetector
    {
        private const string SessionKey = "SFXSystem.UpdateToPaid.PromptShown";
        private const string SuppressKey = "SFXSystem.UpdateToPaid.SuppressPrompt";

        static FreeVersionDetector()
        {
            // Deferred: AssetDatabase isn't reliable during static construction on domain reload. Not with delayCall: Unity
            // drops it when it starts with scripts that don't compile and shows dialogs of its own (seen on 6000.3.2f1).
            EditorApplication.update += CheckWhenIdle;
        }

        private static void CheckWhenIdle()
        {
            if (EditorApplication.isCompiling || EditorApplication.isUpdating) return;
            EditorApplication.update -= CheckWhenIdle;
            Check();
        }

        private static void Check()
        {
            if (SessionState.GetBool(SessionKey, false)) return;
            SessionState.SetBool(SessionKey, true);
            if (EditorPrefs.GetBool(ProjectScopedSuppressKey(), false)) return;

            if (!UpgradeFromFreeWindow.TryLoadMap(out var map, out _, out _)) return;

            string foundPath = null;
            foreach (var dll in map.dlls)
            {
                // Same stale-mapping guard as the window's preflight: GUIDToAssetPath keeps
                // returning a removed asset's old path, so confirm the asset actually loads.
                string p = AssetDatabase.GUIDToAssetPath(dll.guid);
                if (!string.IsNullOrEmpty(p) && AssetDatabase.LoadMainAssetAtPath(p) != null) { foundPath = p; break; }
            }
            if (foundPath == null)
            {
                // Clean project, or already migrated: stay silent. Unless the scripts are broken for a reason the window can fix.
                if (EditorUtility.scriptCompilationFailed && UserAssemblies.Find().ToChange.Count > 0 && EditorUtility.DisplayDialog(
                        "PepperSFX — one step left",
                        "Your scripts don't compile because your assembly definitions don't have the full version of Pepper yet. " +
                        "The Upgrade From Free window adds it to all of them for you.\n\n" +
                        "Don't save scenes or assets until the upgrade is done.",
                        "Open Upgrade Window", "Later"))
                    UpgradeFromFreeWindow.OpenAndRunPreflight();
                return;
            }

            int choice = EditorUtility.DisplayDialogComplex(
                "PepperSFX — free version detected",
                "The FREE package's compiled DLLs are in this project:\n\n" +
                $"    {foundPath}\n\n" +
                "Free and full can't be in one project (same assembly names). To move to full:\n\n" +
                "1.  Back up: commit to version control, or copy the whole project folder.\n" +
                "2.  BEFORE you remove free: open  Window ▸ PepperSFX ▸ Setup ▸ Upgrade From Free\n" +
                "     and run Preflight. It gets your project ready, and says when to remove free.\n" +
                "3.  Remove the free package (Package Manager). Your audio assets will show\n" +
                "     'Missing (Mono Script)': that's EXPECTED and recoverable.\n" +
                "4.  Do NOT save scenes or assets in that state.\n" +
                "5.  Import the full version.\n" +
                "6.  Go back to the Upgrade From Free window: Scan Project, then Apply, restores\n" +
                "     every reference.",
                "Open Upgrade Window", "Later", "Don't ask again (this project)");

            if (choice == 0) UpgradeFromFreeWindow.OpenAndRunPreflight();
            else if (choice == 2) EditorPrefs.SetBool(ProjectScopedSuppressKey(), true);
        }

        // EditorPrefs are machine-global; scope the suppression to this project by path hash.
        private static string ProjectScopedSuppressKey()
            => SuppressKey + "." + Application.dataPath.GetHashCode().ToString("X8");
    }
}
#endif
