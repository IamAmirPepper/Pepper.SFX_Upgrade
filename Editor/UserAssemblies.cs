#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEditor.Compilation;
using UnityEngine;
using PackageInfo = UnityEditor.PackageManager.PackageInfo;

namespace AudioSystem.UpdateToPaid.Editor
{
    /// <summary>
    /// The user's own assembly definitions that need the full version added to them (PLAN F5). Unity adds free's DLLs to
    /// every assembly definition by itself, but never source code, so without this their scripts stop compiling at the swap.
    ///
    /// <para>The reference can go in while free is still installed: Unity passes over a reference to an assembly that isn't
    /// there yet. So the swap itself never breaks anything. It works after the swap too.</para>
    ///
    /// <para>It gives them no more than free did (free's DLLs were visible to every one of them), so adding it where it
    /// turns out not to be needed changes nothing.</para>
    /// </summary>
    internal static class UserAssemblies
    {
        private const string RuntimeName = "SFXSystem.Runtime", EditorName = "SFXSystem.Editor";

        // The full version's own ids, for assembly definitions that write references as ids and get theirs before the full
        // version is in the project. release_upgrade_package.ps1 checks them against the full version's .meta files.
        private const string RuntimeGuid = "f4ca3639a4e8c4540a3bf5800c17fbef", EditorGuid = "44ac287fa4efac24481d7e152425be34";

        // The namespaces of free's DLLs: AudioSystem (and below) and AudioSystemEditor (and below).
        private static readonly Regex NamesPepper = new Regex(@"\bAudioSystem(Editor)?\b", RegexOptions.Compiled);
        private static readonly Regex NamesPepperEditor = new Regex(@"\bAudioSystemEditor\b|\bAudioSystem\s*\.\s*Editor\b", RegexOptions.Compiled);

        internal sealed class Result
        {
            public int Using;                                               // how many use Pepper, ready or not
            public readonly List<Asmdef> ToChange = new List<Asmdef>();
            public readonly List<string> CantChange = new List<string>();   // in packages Unity keeps read-only
        }

        internal sealed class Asmdef
        {
            public string Path;                                             // as Unity names it: Assets/… or Packages/…
            public readonly List<string> Add = new List<string>();          // assembly names
            internal Json Data;
            internal bool ReadOnly, UsesRuntime, UsesEditor;
        }

        // Every field Unity writes, so that a change can be checked against the whole file.
        [Serializable]
        internal sealed class Json
        {
            public string name, rootNamespace;
            public string[] references, includePlatforms, excludePlatforms, precompiledReferences, defineConstraints, optionalUnityReferences;
            public bool allowUnsafeCode, overrideReferences, noEngineReferences;
            public bool autoReferenced = true;
        }

        // =========================================================================================
        //  Finding them
        // =========================================================================================

        internal static Result Find()
        {
            var byPath = new Dictionary<string, Asmdef>();
            var byReference = new Dictionary<string, Asmdef>(StringComparer.OrdinalIgnoreCase); // "Name" and "GUID:…"
            string fullRoot = FullVersionRoot();
            foreach (string guid in AssetDatabase.FindAssets("t:AssemblyDefinitionAsset"))
            {
                string path = AssetDatabase.GUIDToAssetPath(guid);
                if (IsPeppers(path, fullRoot)) continue;
                Json data;
                try { data = JsonUtility.FromJson<Json>(File.ReadAllText(FileUtil.GetPhysicalPath(path))); }
                catch (Exception e) when (e is ArgumentException || e is IOException) { continue; } // broken: Unity's own error names it
                if (data == null || string.IsNullOrEmpty(data.name) || data.name.StartsWith("SFXSystem.", StringComparison.Ordinal)) continue;

                var a = new Asmdef { Path = path, Data = data, ReadOnly = !CanChange(path) };
                byPath[path] = a;
                byReference[data.name] = a;
                byReference["GUID:" + guid] = a;
            }

            // Whose code names Pepper. Unity says which assembly a script is in, so folders that join another one count for it.
            foreach (string guid in AssetDatabase.FindAssets("t:MonoScript"))
            {
                string path = AssetDatabase.GUIDToAssetPath(guid);
                if (!path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase) || !CanChange(path) || IsPeppers(path, fullRoot)) continue;
                string owner = CompilationPipeline.GetAssemblyDefinitionFilePathFromScriptPath(path);
                if (owner == null || !byPath.TryGetValue(owner, out var a) || (a.UsesRuntime && a.UsesEditor)) continue;
                string code = File.ReadAllText(FileUtil.GetPhysicalPath(path));
                if (!NamesPepper.IsMatch(code)) continue;
                a.UsesRuntime = true;
                a.UsesEditor |= NamesPepperEditor.IsMatch(code);
            }

            // What Unity compiled says it exactly, for the code above and for packages that can't be changed.
            foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
            {
                if (assembly.IsDynamic) continue;
                string path = CompilationPipeline.GetAssemblyDefinitionFilePathFromAssemblyName(assembly.GetName().Name);
                if (path == null || !byPath.TryGetValue(path, out var a)) continue;
                foreach (var r in assembly.GetReferencedAssemblies())
                {
                    if (r.Name == RuntimeName) a.UsesRuntime = true;
                    else if (r.Name == EditorName) a.UsesRuntime = a.UsesEditor = true;
                }
            }

            // Code that uses a class built on one of Pepper's needs Pepper too, without ever naming it.
            for (bool found = true; found;)
            {
                found = false;
                foreach (var a in byPath.Values)
                    foreach (string r in a.Data.references ?? Array.Empty<string>())
                    {
                        if (!byReference.TryGetValue(r, out var used)) continue;
                        if (used.UsesRuntime && !a.UsesRuntime) a.UsesRuntime = found = true;
                        if (used.UsesEditor && !a.UsesEditor) a.UsesEditor = found = true;
                    }
            }

            var result = new Result();
            foreach (var a in byPath.Values)
            {
                if (!a.UsesRuntime) continue;
                result.Using++;
                if (!References(a.Data, RuntimeName, RuntimeGuid)) a.Add.Add(RuntimeName);
                if (a.UsesEditor && !References(a.Data, EditorName, EditorGuid)) a.Add.Add(EditorName);
                if (a.Add.Count == 0) continue;
                if (a.ReadOnly) result.CantChange.Add(a.Path);
                else result.ToChange.Add(a);
            }
            result.ToChange.Sort((x, y) => string.CompareOrdinal(x.Path, y.Path));
            return result;
        }

        // The full version's folder, once it's in the project: its RunTime folder holds SFXSystem.Runtime's definition.
        private static string FullVersionRoot()
        {
            string runtime = CompilationPipeline.GetAssemblyDefinitionFilePathFromAssemblyName(RuntimeName);
            if (string.IsNullOrEmpty(runtime)) return null;
            string root = Path.GetDirectoryName(Path.GetDirectoryName(runtime))?.Replace('\\', '/');
            return string.IsNullOrEmpty(root) || root == "Assets" || root == "Packages" ? null : root + "/";
        }

        private static bool IsPeppers(string path, string fullRoot)
            => path.StartsWith("Packages/com.pepper.sfx", StringComparison.OrdinalIgnoreCase)
               || (fullRoot != null && path.StartsWith(fullRoot, StringComparison.OrdinalIgnoreCase));

        // Assets, and the packages that are the user's own: in the project's Packages folder, or added from disk.
        private static bool CanChange(string path)
        {
            if (path.StartsWith("Assets/", StringComparison.OrdinalIgnoreCase)) return true;
            var package = PackageInfo.FindForAssetPath(path);
            return package != null && ProjectFiles.IsUsersOwn(package);
        }

        private static string GuidOf(string assembly, string shipped)
        {
            string path = CompilationPipeline.GetAssemblyDefinitionFilePathFromAssemblyName(assembly);
            string guid = string.IsNullOrEmpty(path) ? null : AssetDatabase.AssetPathToGUID(path);
            return string.IsNullOrEmpty(guid) ? shipped : guid;
        }

        private static bool References(Json data, string assembly, string shipped)
        {
            string byId = "GUID:" + GuidOf(assembly, shipped);
            return data.references != null && Array.Exists(data.references, r => r == assembly || r.Equals(byId, StringComparison.OrdinalIgnoreCase));
        }

        // =========================================================================================
        //  Changing them
        // =========================================================================================

        /// <summary>Adds the full version to them. All of them or none; the originals are zipped first.</summary>
        /// <returns>The zip.</returns>
        internal static string AddFullVersion(List<Asmdef> asmdefs)
        {
            var writes = new List<ProjectFiles.Change>();
            foreach (var a in asmdefs)
            {
                string file = Path.GetFullPath(FileUtil.GetPhysicalPath(a.Path));
                string text = ProjectFiles.ReadText(file, out bool bom);
                var references = new List<string>(a.Data.references ?? Array.Empty<string>());
                bool ids = references.Exists(r => r.StartsWith("GUID:", StringComparison.OrdinalIgnoreCase)); // Unity's Use GUIDs box is for the whole file
                foreach (string assembly in a.Add)
                    references.Add(ids ? "GUID:" + GuidOf(assembly, assembly == EditorName ? EditorGuid : RuntimeGuid) : assembly);
                writes.Add(ProjectFiles.Change.FromText(file, With(a.Path, text, "references", references), bom));
            }
            return ProjectFiles.WriteAll(writes);
        }

        /// <summary>For each assembly definition that lists free's DLLs by hand, the change that takes them off.</summary>
        internal static List<ProjectFiles.Change> WithoutFreeDlls()
        {
            var writes = new List<ProjectFiles.Change>();
            foreach (string file in ProjectFiles.All(".asmdef"))
            {
                string text = ProjectFiles.ReadText(file, out bool bom);
                if (!text.Contains("SFXSystem.")) continue;
                Json data;
                try { data = JsonUtility.FromJson<Json>(text); } catch (ArgumentException) { continue; }
                if (data?.precompiledReferences == null) continue;
                var kept = new List<string>(data.precompiledReferences);
                if (kept.RemoveAll(r => r == RuntimeName + ".dll" || r == EditorName + ".dll") > 0)
                    writes.Add(ProjectFiles.Change.FromText(file, With(ProjectFiles.Name(file), text, "precompiledReferences", kept), bom));
            }
            return writes;
        }

        // The file with one of its lists replaced and everything else as it was, or an exception that names the file.
        private static string With(string path, string text, string key, List<string> values)
        {
            string changed = SetList(text, key, values);
            var expected = JsonUtility.FromJson<Json>(text);
            if (key == "references") expected.references = values.ToArray(); else expected.precompiledReferences = values.ToArray();
            string got;
            try { got = JsonUtility.ToJson(JsonUtility.FromJson<Json>(changed)); } catch (ArgumentException) { got = null; }
            if (got != JsonUtility.ToJson(expected))
                throw new InvalidDataException($"{path} is written in a way this tool can't change safely. Select it, set its {key} to {string.Join(", ", values)} yourself, and click Apply.");
            return changed;
        }

        internal static string SetList(string text, string key, List<string> values)
        {
            string line = text.Contains("\r\n") ? "\r\n" : "\n";
            bool oneLine = text.Trim().IndexOf('\n') < 0;
            if (!FindList(text, key, out int keyAt, out int open, out int close))
            {
                int brace = text.IndexOf('{') + 1;
                return text.Insert(brace, (oneLine ? " " : line + "    ") + $"\"{key}\": " + List(values, oneLine, line, "    ") + ",");
            }
            int start = keyAt;
            while (start > 0 && (text[start - 1] == ' ' || text[start - 1] == '\t')) start--;
            bool ownLine = start == 0 || text[start - 1] == '\n';
            return text.Substring(0, open) + List(values, oneLine, line, ownLine ? text.Substring(start, keyAt - start) : "    ") + text.Substring(close + 1);
        }

        private static string List(List<string> values, bool oneLine, string line, string indent)
        {
            if (values.Count == 0) return "[]";
            var quoted = values.ConvertAll(v => "\"" + v.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"");
            if (oneLine) return "[ " + string.Join(", ", quoted) + " ]";
            string inner = indent + (indent.Contains("\t") ? "\t" : "    ");
            return "[" + line + inner + string.Join("," + line + inner, quoted) + line + indent + "]";
        }

        // A list at the top level of the file: where its name starts, and its brackets.
        private static bool FindList(string text, string key, out int keyAt, out int open, out int close)
        {
            keyAt = open = close = -1;
            int depth = 0;
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (c == '{' || c == '[') depth++;
                else if (c == '}' || c == ']')
                {
                    depth--;
                    if (open >= 0 && depth == 1) { close = i; return true; }
                }
                else if (c == '"')
                {
                    int end = i + 1;
                    while (end < text.Length && text[end] != '"') end += text[end] == '\\' ? 2 : 1;
                    if (open < 0 && depth == 1 && end < text.Length && text.Substring(i + 1, end - i - 1) == key)
                    {
                        int next = end + 1;
                        while (next < text.Length && (char.IsWhiteSpace(text[next]) || text[next] == ':')) next++;
                        if (next < text.Length && text[next] == '[') { keyAt = i; open = next; depth++; i = next; continue; }
                    }
                    i = end;
                }
            }
            return false;
        }
    }
}
#endif
