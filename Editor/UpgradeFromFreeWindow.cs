#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEditor.Compilation;
using UnityEngine;

namespace AudioSystem.UpdateToPaid.Editor
{
    /// <summary>
    /// USER-FACING migration tool (Slices 2–3, docs/UpdateToPaid/PLAN.md §3). Restores every serialized
    /// reference that pointed at the FREE package's precompiled DLLs so it points at the PAID
    /// package's source scripts instead — events, containers, buses, scenes, prefabs all come back.
    ///
    /// <para>Strictly ordered: Preflight → Dry Run (always, no opt-out) → Apply (zip backup +
    /// typed confirmation, F1) → Verify. The rewrite matches each <c>{fileID, guid}</c> PAIR in one
    /// pattern — never the id or guid independently — so an unrelated asset can't be corrupted.
    /// Idempotent: a second Apply finds nothing to do.</para>
    ///
    /// <para>This assembly deliberately references nothing of SFXSystem (PLAN F6): it must compile
    /// and run while the project is mid-migration with dangling script references everywhere. It
    /// ships in its own package (com.pepper.sfx.upgrade), installed next to free, so removing free
    /// doesn't remove it; neither free nor full contains it.</para>
    /// </summary>
    public sealed class UpgradeFromFreeWindow : EditorWindow
    {
        private const string ConfirmToken = "UPGRADE";

        // Unity keeps an open window's plain fields through a script reload, but not the lists below. Removing free
        // and importing full both reload, so results must go with their lists: every result is [NonSerialized].

        // ---- Map / resolution state ------------------------------------------------------------
        [NonSerialized] private UpgradeMapGenerator.UpgradeMap _map;
        [NonSerialized] private string _mapPath, _mapError;

        // One rewrite unit per shipped DLL: its guid-anchored regex + fileId → source-script guid.
        private sealed class DllRewrite
        {
            public string Assembly;
            public string Guid;
            public Regex Pattern;
            public readonly Dictionary<long, string> IdToSourceGuid = new Dictionary<long, string>();
            public int MappedTypes, UnmatchedTypes;
        }
        private readonly List<DllRewrite> _rewrites = new List<DllRewrite>();
        private readonly List<string> _unmatched = new List<string>();   // F3: in map, no source counterpart
        private readonly List<string> _duplicates = new List<string>();  // same FullName on two source scripts

        // ---- Preflight state -------------------------------------------------------------------
        // Next: a step the user hasn't come to yet, which isn't an error.
        private enum CheckState { Ok, Next, Problem }
        private struct Check { public CheckState State; public string Label; }
        private readonly List<Check> _preflight = new List<Check>();
        [NonSerialized] private bool _preflightRan, _preflightOk;
        [NonSerialized] private string _whatNow; // under the checks: what to do next

        // ---- Scan / apply state ----------------------------------------------------------------
        private sealed class FileHit { public string Path; public int Rewrites; public int UnknownIds; }
        private readonly List<FileHit> _hits = new List<FileHit>();
        private readonly List<string> _asmdefUsers = new List<string>(); // F5: user asmdefs on the DLLs
        [NonSerialized] private int _totalUnknownIds, _strippedRefs, _filesScanned;
        [NonSerialized] private bool _dryRunDone, _applied, _scanCancelled;
        [NonSerialized] private string _currentFile;

        // GUI counts are ALWAYS derived from the hit list of the same pass, so the report can
        // never show contradictory numbers (e.g. "6 references in 0 files") after a partial pass.
        private int HitRewriteTotal { get { int n = 0; foreach (var h in _hits) n += h.Rewrites; return n; } }
        [NonSerialized] private string _confirmText = "";
        [NonSerialized] private string _backupZip, _applyError, _verifyResult;
        private Vector2 _scroll;

        [MenuItem("Window/PepperSFX/Setup/Upgrade From Free", priority = 1047)]
        public static void Open()
        {
            var w = GetWindow<UpgradeFromFreeWindow>("Upgrade From Free");
            w.minSize = new Vector2(560, 480);
        }

        // =========================================================================================
        //  Map loading (shared with FreeVersionDetector)
        // =========================================================================================

        /// <summary>Locate and parse UpgradeMap.json anywhere in the project. False + error if absent/invalid.</summary>
        internal static bool TryLoadMap(out UpgradeMapGenerator.UpgradeMap map, out string path, out string error)
        {
            map = null; path = null; error = null;
            foreach (string guid in AssetDatabase.FindAssets("UpgradeMap"))
            {
                string p = AssetDatabase.GUIDToAssetPath(guid);
                if (!Path.GetFileName(p).Equals("UpgradeMap.json", StringComparison.OrdinalIgnoreCase)) continue;
                try
                {
                    map = JsonUtility.FromJson<UpgradeMapGenerator.UpgradeMap>(File.ReadAllText(p));
                    if (map == null || map.dlls == null || map.dlls.Count == 0)
                    { error = $"'{p}' parsed but contains no DLL entries."; map = null; return false; }
                    path = p;
                    return true;
                }
                catch (Exception e) { error = $"Failed to parse '{p}': {e.Message}"; return false; }
            }
            error = "UpgradeMap.json not found in the project. It comes with the Pepper.SFX Upgrade From Free package: reinstall that package.";
            return false;
        }

        // =========================================================================================
        //  Step 1 — Preflight (PLAN §3.1)
        // =========================================================================================

        private void Add(CheckState state, string label) => _preflight.Add(new Check { State = state, Label = label });

        private void RunPreflight()
        {
            _preflight.Clear(); _whatNow = null;
            _rewrites.Clear(); _unmatched.Clear(); _duplicates.Clear();
            _dryRunDone = _applied = false; _hits.Clear(); _asmdefUsers.Clear();
            _verifyResult = null; _applyError = null;

            // 1. Map present + parseable.
            bool mapOk = TryLoadMap(out _map, out _mapPath, out _mapError);
            Add(mapOk ? CheckState.Ok : CheckState.Problem, mapOk
                ? $"UpgradeMap.json loaded (made from free {_map.version})."
                : $"UpgradeMap.json: {_mapError}");
            if (!mapOk) { _preflightRan = true; _preflightOk = false; _whatNow = FixProblems; return; }

            // Which free DLLs are still here. Worked out first: the advice in check 2 depends on it.
            var dllsPresent = new List<string>();
            foreach (var dll in _map.dlls)
            {
                // GUIDToAssetPath returns the LAST-KNOWN path even after the asset/package is
                // removed (the guid→path table is not purged), so the mapping alone is not proof
                // of presence — confirm the asset actually loads before failing the check.
                string p = AssetDatabase.GUIDToAssetPath(dll.guid);
                if (!string.IsNullOrEmpty(p) && AssetDatabase.LoadMainAssetAtPath(p) != null) dllsPresent.Add(p);
            }
            bool dllsGone = dllsPresent.Count == 0;

            // 2. Every file that points at the free DLLs is text: the rewrite reads nothing else. The files
            // themselves are checked, not the project setting: Unity can't convert a prefab whose scripts are
            // missing, so switching to Force Text after free is gone leaves prefabs in binary with the setting right.
            var binary = FindBinaryUsers(_map);
            bool textOk = binary.Count == 0;
            Add(textOk ? CheckState.Ok : CheckState.Problem, textOk
                ? "Every file that uses Pepper is saved as text."
                : BinaryProblem(binary, dllsGone));

            // 3. Free DLLs must be gone (identical assembly names cannot coexist with the source). Until the user gets
            // there, that's the next step and not an error: Preflight is meant to be run while free is installed.
            string fullAsmdef = CompilationPipeline.GetAssemblyDefinitionFilePathFromAssemblyName("SFXSystem.Runtime");
            bool fullIsIn = !string.IsNullOrEmpty(fullAsmdef);
            if (dllsGone)
                Add(CheckState.Ok, "The free version is removed.");
            else if (fullIsIn)
                Add(CheckState.Problem, $"The full version was imported while the free version was still here ({dllsPresent[0]}), so some of its files were left out. " +
                    "Remove the free version, then import the full version again.");
            else if (!textOk)
                Add(CheckState.Next, "The free version is still installed. Keep it until the line above is fixed.");
            else
                Add(CheckState.Next, $"The free version is still installed ({dllsPresent[0]}). Removing it is your next step.");

            // 4. Paid source present: resolve every map type to its source script's meta GUID.
            var typeToGuid = BuildSourceTypeIndex(_map);
            foreach (var dll in _map.dlls)
            {
                var rw = new DllRewrite
                {
                    Assembly = dll.assembly,
                    Guid = dll.guid,
                    // Unity writes: {fileID: -123, guid: abc…, type: 3}. Tolerant whitespace; the id
                    // and the guid are captured together so replacements can never mismatch (PLAN §3).
                    Pattern = new Regex(@"\{fileID:\s*(-?\d+),\s*guid:\s*" + Regex.Escape(dll.guid) + @"\s*,\s*type:\s*3\}",
                                        RegexOptions.Compiled),
                };
                foreach (var t in dll.types)
                {
                    if (typeToGuid.TryGetValue(t.type, out string srcGuid)) { rw.IdToSourceGuid[t.fileId] = srcGuid; rw.MappedTypes++; }
                    else { rw.UnmatchedTypes++; if (t.type != InspectorWithoutScript) _unmatched.Add(t.type); }
                }
                _rewrites.Add(rw);
            }
            int mapped = 0; foreach (var r in _rewrites) mapped += r.MappedTypes;
            bool sourceOk = mapped > 0 && typeToGuid.ContainsKey("AudioSystem.AudioManager");
            bool compiling = dllsGone && !sourceOk && EditorApplication.isCompiling;
            if (sourceOk)
                Add(CheckState.Ok, $"The full version is in the project ({mapped} script types matched).");
            else if (compiling)
                Add(CheckState.Next, "Unity is still compiling.");
            else if (!fullIsIn)
                Add(CheckState.Next, dllsGone
                    ? "The full version isn't in the project yet. Importing it is your next step."
                    : "The full version isn't in the project yet. It comes after you remove the free version.");
            else if (dllsGone) // with both in the project, check 3 says what to do
                Add(CheckState.Problem, SourceProblem(fullAsmdef));

            // Without the full version nothing matches, so the count would only alarm.
            if (sourceOk && _unmatched.Count > 0)
                Add(CheckState.Ok, $"⚠ {_unmatched.Count} type(s) from the free version have no script of their own in the full version. The scan reports any file that uses them, and leaves it alone: {string.Join(", ", _unmatched)}");
            if (_duplicates.Count > 0)
                Add(CheckState.Ok, $"⚠ {_duplicates.Count} type(s) are in more than one of the full version's scripts. The scan reports any file that uses them, and leaves it alone: {string.Join(", ", _duplicates)}");

            _preflightOk = mapOk && textOk && dllsGone && sourceOk;
            _preflightRan = true;

            if (_preflightOk) _whatNow = "✓ Everything is in place. Go on to 2 and click Scan Project.";
            else if (_preflight.Exists(c => c.State == CheckState.Problem)) _whatNow = FixProblems;
            else if (compiling) _whatNow = "Wait for Unity to finish compiling, then run Preflight again.";
            else if (dllsGone) _whatNow = "Next: import the full version, wait for Unity to finish compiling, then run Preflight again.\n" + DontSave;
            else _whatNow =
                "✓ Ready: you can remove the free version now. The lines marked ▸ are your next steps, not errors.\n" +
                "1. Check that you have a backup: a commit, or a copy of the whole project folder.\n" +
                "2. Remove the free version: Window ▸ Package Manager ▸ In Project ▸ Pepper's SFX System ▸ Remove.\n" +
                "3. Import the full version, and wait for Unity to finish compiling.\n" +
                "4. Come back here and run Preflight again.\n" + DontSave;
        }

        private const string FixProblems = "Fix what's marked ✗, then run Preflight again.";
        private const string DontSave =
            "Until Apply is done, your audio assets show \"Missing (Mono Script)\" and your own scripts may show errors. " +
            "Both are expected. Don't save scenes or assets while they do.";

        // ---- Check 2: files the rewrite can't read ---------------------------------------------

        // Files saved in binary that point at the free DLLs. Others Unity always keeps in binary (terrain,
        // baked lighting) don't point at them, so they don't count.
        private static List<string> FindBinaryUsers(UpgradeMapGenerator.UpgradeMap map)
        {
            var ids = new List<byte[]>();
            foreach (var d in map.dlls) ids.Add(BinaryGuid(d.guid));

            var found = new List<string>();
            var files = CandidateFiles();
            try
            {
                for (int i = 0; i < files.Count; i++)
                {
                    if (i % 100 == 0) EditorUtility.DisplayProgressBar("Upgrade From Free — preflight", files[i], (float)i / files.Count);
                    if (IsTextAsset(files[i])) continue;
                    byte[] bytes = File.ReadAllBytes(files[i]);
                    foreach (var id in ids)
                        if (bytes.AsSpan().IndexOf(id) >= 0) { found.Add(ToRelative(files[i])); break; }
                }
            }
            finally { EditorUtility.ClearProgressBar(); }
            return found;
        }

        // Unity's text assets start with "%YAML".
        private static bool IsTextAsset(string path)
        {
            using var fs = File.OpenRead(path);
            var head = new byte[8];
            int n = fs.Read(head, 0, head.Length);
            return Encoding.ASCII.GetString(head, 0, n).Contains("%YAML");
        }

        // A binary asset holds a guid as 16 bytes, each with its two hex digits swapped ("18" is 0x81).
        private static byte[] BinaryGuid(string guid)
        {
            var bytes = new byte[16];
            for (int i = 0; i < 16; i++)
                bytes[i] = (byte)(Convert.ToInt32(guid.Substring(i * 2 + 1, 1), 16) << 4 | Convert.ToInt32(guid.Substring(i * 2, 1), 16));
            return bytes;
        }

        private static string BinaryProblem(List<string> files, bool freeGone)
        {
            const string toText = "Edit ▸ Project Settings ▸ Editor ▸ Asset Serialization ▸ Mode = Force Text (if it says that already, choose Mixed, then Force Text again)";
            return $"{files.Count} file(s) that use Pepper are saved in binary, and this tool can only read text. " +
                (freeGone
                    ? "Unity can only convert all of them while the free version is installed, so DON'T switch to Force Text now. Nothing is lost:\n" +
                      "1. If the full version is in the project, delete its folder.\n" +
                      "2. Install the free version again.\n" +
                      $"3. {toText}.\n" +
                      "4. Run Preflight. When this line is ✓, remove free, import full and carry on."
                    : $"Do this now, BEFORE you remove the free version: {toText}. Then run Preflight again.") +
                "\n" + ListFiles(files);
        }

        private static string ListFiles(List<string> files)
        {
            const int max = 10;
            string list = "  " + string.Join("\n  ", files.GetRange(0, Math.Min(max, files.Count)));
            return files.Count > max ? $"{list}\n  and {files.Count - max} more" : list;
        }

        // ---- Check 4: why the full version's scripts can't be found ----------------------------

        [Serializable] private sealed class AsmdefJson { public string[] references = null; public string[] precompiledReferences = null; }

        private static string SourceProblem(string runtime)
        {
            // One script that doesn't compile, anywhere in the project, keeps Unity from loading any new code.
            string label = "The full version is in the project, but Unity can't load it until every script compiles. Fix the errors in the Console, then run Preflight again.";
            var asmdefs = AsmdefsToFix(runtime);
            if (asmdefs.Count > 0)
                label += "\nThese assembly definitions of yours use Pepper. Free's DLLs were added to them automatically; the full version has to be added by hand. " +
                         "Select each one, change it as below under Assembly Definition References, and click Apply:\n  " + string.Join("\n  ", asmdefs);
            return label;
        }

        // The user's own asmdefs whose code uses Pepper without referencing the full version's assemblies.
        private static List<string> AsmdefsToFix(string runtimeAsmdef)
        {
            var result = new List<string>();
            string editorAsmdef = CompilationPipeline.GetAssemblyDefinitionFilePathFromAssemblyName("SFXSystem.Editor");
            string fullRoot = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(runtimeAsmdef) ?? ".", "..")) + Path.DirectorySeparatorChar;
            foreach (string asmdef in CandidateFiles(".asmdef"))
            {
                string dir = Path.GetDirectoryName(Path.GetFullPath(asmdef));
                if (dir == null || (dir + Path.DirectorySeparatorChar).StartsWith(fullRoot, StringComparison.OrdinalIgnoreCase)) continue;

                AsmdefJson json;
                try { json = JsonUtility.FromJson<AsmdefJson>(File.ReadAllText(asmdef)); }
                catch (ArgumentException) { continue; } // broken JSON: Unity's own error names the file
                if (json == null) continue;

                UsesPepper(dir, out bool runtimeCode, out bool editorCode);
                var add = new List<string>();
                if (runtimeCode && !References(json, "SFXSystem.Runtime", runtimeAsmdef)) add.Add("SFXSystem.Runtime");
                if (editorCode && !References(json, "SFXSystem.Editor", editorAsmdef)) add.Add("SFXSystem.Editor");
                if (add.Count == 0) continue;

                bool listsDll = json.precompiledReferences != null && Array.Exists(json.precompiledReferences, r => r.StartsWith("SFXSystem.", StringComparison.Ordinal));
                result.Add($"{ToRelative(asmdef)}: add {string.Join(" and ", add)}" +
                           (listsDll ? ", and take the SFXSystem DLLs off Assembly References" : ""));
            }
            return result;
        }

        private static bool References(AsmdefJson json, string assembly, string asmdefPath)
        {
            if (json.references == null) return false;
            string byGuid = "GUID:" + AssetDatabase.AssetPathToGUID(asmdefPath);
            return Array.Exists(json.references, r => r == assembly || r.Equals(byGuid, StringComparison.OrdinalIgnoreCase));
        }

        private static readonly Regex RuntimeUse = new Regex(@"\busing\s+(static\s+)?AudioSystem\b|\bAudioSystem\.", RegexOptions.Compiled);
        private static readonly Regex EditorUse = new Regex(@"\bAudioSystemEditor\b", RegexOptions.Compiled);

        // Reads the scripts in this asmdef's folder, leaving out folders with an asmdef (or asmref) of their own.
        private static void UsesPepper(string dir, out bool runtimeCode, out bool editorCode)
        {
            runtimeCode = editorCode = false;
            var folders = new Stack<string>();
            folders.Push(dir);
            while (folders.Count > 0 && !(runtimeCode && editorCode))
            {
                string folder = folders.Pop();
                foreach (string f in Directory.GetFiles(folder, "*.cs"))
                {
                    string code = File.ReadAllText(f);
                    runtimeCode |= RuntimeUse.IsMatch(code);
                    editorCode |= EditorUse.IsMatch(code);
                }
                foreach (string sub in Directory.GetDirectories(folder))
                    if (Directory.GetFiles(sub, "*.asmdef").Length == 0 && Directory.GetFiles(sub, "*.asmref").Length == 0) folders.Push(sub);
            }
        }

        // FullName → source .cs meta GUID, restricted to the paid assemblies named in the map.
        private Dictionary<string, string> BuildSourceTypeIndex(UpgradeMapGenerator.UpgradeMap map)
        {
            var allowed = new HashSet<string>();
            var inMap = new HashSet<string>();
            foreach (var d in map.dlls)
            {
                allowed.Add(d.assembly);
                foreach (var t in d.types) inMap.Add(t.type);
            }

            var index = new Dictionary<string, string>();
            var dupes = new HashSet<string>();
            foreach (string guid in AssetDatabase.FindAssets("t:MonoScript"))
            {
                string p = AssetDatabase.GUIDToAssetPath(guid);
                if (!p.EndsWith(".cs", StringComparison.OrdinalIgnoreCase)) continue; // free's DLLs hold the same types
                var script = AssetDatabase.LoadAssetAtPath<MonoScript>(p);
                var cls = script != null ? script.GetClass() : null;
                if (cls == null) continue;
                if (!allowed.Contains(cls.Assembly.GetName().Name)) continue;

                string full = cls.FullName;
                if (index.ContainsKey(full)) { dupes.Add(full); continue; }
                index[full] = guid;
            }
            // A duplicated name is ambiguous → conservative: exclude entirely (F3-style: never guess).
            // Only the ones in the map can be in a user's files, so only those are worth a line.
            foreach (var d in dupes) { index.Remove(d); if (inMap.Contains(d)) _duplicates.Add(d); }
            return index;
        }

        // Shares its file with another class in the full version, so it never matches. An inspector is never saved in a
        // project, so there's nothing to tell the user; the scan would still report a file that pointed at it.
        private const string InspectorWithoutScript = "AudioSystemEditor.Parameters.AudioEmitterEditor";

        // =========================================================================================
        //  Step 2/3 — Scan (dry run) and Apply share one pass (PLAN §3.2–3.3)
        // =========================================================================================

        // F2: Assets/ + embedded local packages (physical folders under Packages/), never the cache.
        private static List<string> CandidateFiles(string extensionFilter = null)
        {
            var files = new List<string>();
            string projectRoot = Path.GetDirectoryName(Application.dataPath);
            var roots = new List<string> { Application.dataPath };
            string packagesDir = Path.Combine(projectRoot ?? ".", "Packages");
            if (Directory.Exists(packagesDir))
                foreach (var d in Directory.GetDirectories(packagesDir)) roots.Add(d);

            string[] exts = extensionFilter != null ? new[] { extensionFilter } : new[] { ".unity", ".prefab", ".asset" };
            foreach (string root in roots)
                foreach (string f in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
                    foreach (string ext in exts)
                        if (f.EndsWith(ext, StringComparison.OrdinalIgnoreCase)) { files.Add(f); break; }
            return files;
        }

        private static readonly Regex StrippedRef = new Regex(@"m_Script:\s*\{fileID:\s*0\}", RegexOptions.Compiled);

        private void Scan(bool write)
        {
            _hits.Clear(); _asmdefUsers.Clear();
            _totalUnknownIds = _strippedRefs = _filesScanned = 0;
            _applyError = null; _scanCancelled = false; _currentFile = null;

            var files = CandidateFiles();
            var toBackup = new List<string>();
            try
            {
                // Pass 1 (dry) / single pass (apply): find + rewrite in memory, collect hits.
                var pending = new List<(string path, string newText, bool hadBom)>();
                for (int i = 0; i < files.Count; i++)
                {
                    if (i % 50 == 0 && EditorUtility.DisplayCancelableProgressBar(
                            write ? "Upgrade From Free — applying" : "Upgrade From Free — dry run",
                            files[i], (float)i / files.Count))
                        throw new OperationCanceledException("Cancelled by user.");

                    _currentFile = files[i];
                    string text = ReadText(files[i], out bool hadBom);
                    _filesScanned++;

                    // Stripped refs are counted on every file (they no longer carry our guid at all).
                    _strippedRefs += StrippedRef.Matches(text).Count;

                    // Cheap reject before regex: none of the DLL guids appear.
                    bool candidate = false;
                    foreach (var rw in _rewrites) if (text.Contains(rw.Guid)) { candidate = true; break; }
                    if (!candidate) continue;

                    int fileRewrites = 0, fileUnknown = 0;
                    string newText = text;
                    foreach (var rw in _rewrites)
                    {
                        newText = rw.Pattern.Replace(newText, m =>
                        {
                            long id = long.Parse(m.Groups[1].Value);
                            if (rw.IdToSourceGuid.TryGetValue(id, out string srcGuid))
                            { fileRewrites++; return $"{{fileID: 11500000, guid: {srcGuid}, type: 3}}"; }
                            fileUnknown++;            // references the DLL but the type has no source home (F3)
                            return m.Value;           // leave untouched — visible is fixable, guessed is corrupted
                        });
                    }

                    if (fileRewrites == 0 && fileUnknown == 0) continue;
                    _hits.Add(new FileHit { Path = ToRelative(files[i]), Rewrites = fileRewrites, UnknownIds = fileUnknown });
                    _totalUnknownIds += fileUnknown;

                    if (write && fileRewrites > 0)
                    {
                        toBackup.Add(files[i]);
                        pending.Add((files[i], newText, hadBom));
                    }
                }

                if (write)
                {
                    // F1: zip the untouched originals BEFORE the first write.
                    _backupZip = WriteBackupZip(toBackup);
                    foreach (var (path, newText, hadBom) in pending)
                        File.WriteAllText(path, newText, new UTF8Encoding(hadBom));
                    AssetDatabase.Refresh();
                    _applied = true;
                }

                // F5: user asmdefs that precompiled-reference the free DLLs — report only, never edit.
                foreach (string asmdef in CandidateFiles(".asmdef"))
                {
                    _currentFile = asmdef;
                    string t = File.ReadAllText(asmdef);
                    foreach (var rw in _rewrites)
                        if (t.Contains(rw.Assembly + ".dll")) { _asmdefUsers.Add(ToRelative(asmdef)); break; }
                }

                _dryRunDone = true;
            }
            catch (OperationCanceledException) { _scanCancelled = true; /* partial report shown as such */ }
            catch (Exception e)
            {
                _applyError = $"{e.GetType().Name}: {e.Message} (while processing '{_currentFile ?? "n/a"}')";
                Debug.LogError($"[UpgradeFromFree] {(write ? "Apply" : "Dry run")} failed on '{_currentFile}': {e}");
            }
            finally { EditorUtility.ClearProgressBar(); }
        }

        // =========================================================================================
        //  Step 4 — Verify (PLAN §3.4): success = zero surviving DLL-guid references.
        // =========================================================================================

        private void Verify()
        {
            int survivors = 0; var where = new List<string>();
            var files = CandidateFiles();
            try
            {
                for (int i = 0; i < files.Count; i++)
                {
                    if (i % 100 == 0) EditorUtility.DisplayProgressBar("Upgrade From Free — verifying", files[i], (float)i / files.Count);
                    string text = ReadText(files[i], out _);
                    foreach (var rw in _rewrites)
                    {
                        int c = rw.Pattern.Matches(text).Count;
                        if (c > 0) { survivors += c; if (where.Count < 10) where.Add($"{ToRelative(files[i])} ({c})"); }
                    }
                }
            }
            finally { EditorUtility.ClearProgressBar(); }

            // The rewrite passes over binary files, so they have to be looked for on their own.
            var binary = FindBinaryUsers(_map);
            var problems = new List<string>();
            if (survivors > 0)
                problems.Add($"✗ {survivors} reference(s) still point at the free DLLs" +
                  (_totalUnknownIds > 0 ? " (expected if types were reported as unmatched — those are left for manual review)" : "") +
                  ":\n  " + string.Join("\n  ", where));
            if (binary.Count > 0)
                problems.Add("✗ " + BinaryProblem(binary, freeGone: true));
            _verifyResult = problems.Count == 0
                ? "✓ Verified: no references to the free DLLs remain. Migration complete."
                : string.Join("\n", problems);
        }

        // =========================================================================================
        //  Helpers
        // =========================================================================================

        private static string ReadText(string path, out bool hadBom)
        {
            var bytes = File.ReadAllBytes(path);
            hadBom = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF;
            return Encoding.UTF8.GetString(bytes, hadBom ? 3 : 0, bytes.Length - (hadBom ? 3 : 0));
        }

        private static string ToRelative(string full)
        {
            string root = Path.GetDirectoryName(Application.dataPath) ?? "";
            full = Path.GetFullPath(full);
            return full.StartsWith(root) ? full.Substring(root.Length + 1).Replace('\\', '/') : full;
        }

        // F1: zip originals to <project>/Backups/UpgradeFromFree_<stamp>.zip (outside Assets — never imports).
        private static string WriteBackupZip(List<string> files)
        {
            if (files.Count == 0) return null;
            string root = Path.GetDirectoryName(Application.dataPath) ?? ".";
            string dir = Path.Combine(root, "Backups");
            Directory.CreateDirectory(dir);
            string zipPath = Path.Combine(dir, $"UpgradeFromFree_{DateTime.Now:yyyyMMdd_HHmmss}.zip");
            using (var fs = new FileStream(zipPath, FileMode.CreateNew))
            using (var zip = new ZipArchive(fs, ZipArchiveMode.Create))
            {
                foreach (string f in files)
                {
                    var entry = zip.CreateEntry(ToRelative(f), System.IO.Compression.CompressionLevel.Optimal);
                    using var es = entry.Open();
                    var bytes = File.ReadAllBytes(f);
                    es.Write(bytes, 0, bytes.Length);
                }
            }
            return zipPath;
        }

        // =========================================================================================
        //  GUI
        // =========================================================================================

        private void OnGUI()
        {
            _scroll = EditorGUILayout.BeginScrollView(_scroll);

            EditorGUILayout.HelpBox(
                "Moves a project from the free version to the full one without losing what you made.\n" +
                "Run Preflight first, while the free version is still installed: it says when you can remove it, and what comes next. " +
                "Nothing is written until Apply, which zips every file it changes into Backups/ first.",
                MessageType.Info);

            // ---- 1. Preflight ----
            EditorGUILayout.Space(4);
            EditorGUILayout.LabelField("1 — Preflight", EditorStyles.boldLabel);
            if (GUILayout.Button("Run Preflight", GUILayout.Height(24))) RunPreflight();
            if (_preflightRan)
            {
                foreach (var c in _preflight)
                    EditorGUILayout.HelpBox((c.State == CheckState.Ok ? "✓  " : c.State == CheckState.Next ? "▸  " : "✗  ") + c.Label,
                                            c.State == CheckState.Problem ? MessageType.Error : MessageType.None);
                EditorGUILayout.HelpBox(_whatNow, _whatNow == FixProblems ? MessageType.Warning : MessageType.Info);
            }

            // ---- 2. Dry run ----
            using (new EditorGUI.DisabledScope(!_preflightRan || !_preflightOk))
            {
                EditorGUILayout.Space(6);
                EditorGUILayout.LabelField("2 — Dry Run (nothing is written)", EditorStyles.boldLabel);
                if (GUILayout.Button("Scan Project (Dry Run)", GUILayout.Height(24))) Scan(write: false);
            }
            if (_dryRunDone) DrawReport();

            // ---- 3. Apply ----
            using (new EditorGUI.DisabledScope(!_dryRunDone || _applied || HitRewriteTotal == 0))
            {
                EditorGUILayout.Space(6);
                EditorGUILayout.LabelField("3 — Apply", EditorStyles.boldLabel);
                if (_dryRunDone && !_applied && HitRewriteTotal > 0)
                    EditorGUILayout.HelpBox(
                        $"Will rewrite {HitRewriteTotal} reference(s) across {_hits.Count} file(s). A zip of the " +
                        "originals is written to Backups/ first. Commit or back up your project before applying. " +
                        $"Type {ConfirmToken} to enable the button.", MessageType.Warning);
                _confirmText = EditorGUILayout.TextField("Confirmation", _confirmText);
                using (new EditorGUI.DisabledScope(_confirmText != ConfirmToken))
                {
                    if (GUILayout.Button(_dryRunDone && !_applied ? $"Apply — rewrite {HitRewriteTotal} reference(s)" : "Apply", GUILayout.Height(28)))
                        if (EditorUtility.DisplayDialog("Upgrade From Free",
                                $"Rewrite {HitRewriteTotal} reference(s) in {_hits.Count} file(s)?\n\nOriginals are zipped to Backups/ first.",
                                "Apply", "Cancel"))
                            Scan(write: true);
                }
            }
            if (_applied)
            {
                EditorGUILayout.HelpBox($"✓ Applied. Backup: {_backupZip}\n" +
                    "If a scene was open during Apply, reopen it (File ▸ Open Scene) so the editor reloads the fixed references.",
                    MessageType.Info);
            }
            if (_applyError != null) EditorGUILayout.HelpBox($"Failed: {_applyError} — nothing partial was refreshed; restore from Backups/ if needed.", MessageType.Error);

            // ---- 4. Verify ----
            using (new EditorGUI.DisabledScope(!_applied))
            {
                EditorGUILayout.Space(6);
                EditorGUILayout.LabelField("4 — Verify", EditorStyles.boldLabel);
                if (GUILayout.Button("Verify (re-scan for surviving references)", GUILayout.Height(24))) Verify();
            }
            if (_verifyResult != null)
                EditorGUILayout.HelpBox(_verifyResult, _verifyResult.StartsWith("✓") ? MessageType.Info : MessageType.Error);

            EditorGUILayout.EndScrollView();
        }

        private void DrawReport()
        {
            EditorGUILayout.Space(2);
            if (_scanCancelled)
                EditorGUILayout.HelpBox("Scan was CANCELLED — this report is partial. Re-run the dry run before applying.", MessageType.Warning);
            EditorGUILayout.HelpBox(
                (_applied
                    ? $"Rewrote {HitRewriteTotal} reference(s) in {_hits.Count} file(s)."
                    : _hits.Count == 0
                        ? $"Scanned {_filesScanned} file(s). None of them points at the free version, so there's nothing to change. " +
                          "If your audio assets still show missing scripts, see Troubleshooting in the guide."
                        : $"Scanned {_filesScanned} file(s): {HitRewriteTotal} reference(s) to rewrite in {_hits.Count} file(s).") +
                (_totalUnknownIds > 0 ? $"\n⚠ {_totalUnknownIds} reference(s) to types with no script of their own in the full version, left alone." : "") +
                (_strippedRefs > 0 ? $"\n{_strippedRefs} script reference(s) are empty and were left alone. Some of Unity's own files always have a few, so this only matters if one of your audio assets still shows a missing script at the end." : ""),
                _totalUnknownIds > 0 ? MessageType.Warning : MessageType.Info);

            foreach (var h in _hits)
                EditorGUILayout.LabelField($"  {h.Path}   —   {h.Rewrites} rewrite(s)" + (h.UnknownIds > 0 ? $", {h.UnknownIds} unmatched" : ""),
                                           EditorStyles.miniLabel);

            if (_unmatched.Count > 0)
            {
                EditorGUILayout.LabelField($"Types with no script of their own in the full version ({_unmatched.Count}):", EditorStyles.miniBoldLabel);
                foreach (var t in _unmatched) EditorGUILayout.LabelField("  " + t, EditorStyles.miniLabel);
            }
            if (_asmdefUsers.Count > 0)
                EditorGUILayout.HelpBox(
                    "Your own asmdef(s) reference the free DLLs under precompiledReferences — switch them to " +
                    "assembly-definition references manually (this tool never edits your code):\n  " +
                    string.Join("\n  ", _asmdefUsers), MessageType.Warning);
        }
    }
}
#endif
