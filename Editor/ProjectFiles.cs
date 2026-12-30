#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Threading;
using UnityEngine;
using PackageInfo = UnityEditor.PackageManager.PackageInfo;
using PackageSource = UnityEditor.PackageManager.PackageSource;

namespace AudioSystem.UpdateToPaid.Editor
{
    /// <summary>
    /// The user's files: which ones there are, and changing them all or not at all.
    /// </summary>
    internal static class ProjectFiles
    {
        private static string Root => Path.GetDirectoryName(Path.GetFullPath(Application.dataPath));

        // =========================================================================================
        //  Which files (PLAN F2): Assets, the project's settings, and the packages that are the user's own.
        // =========================================================================================

        // In the project's Packages folder, or added from a folder on disk. Every other package is read-only.
        internal static bool IsUsersOwn(PackageInfo package)
            => (package.source == PackageSource.Embedded || package.source == PackageSource.Local)
               && !package.name.StartsWith("com.pepper.sfx", StringComparison.OrdinalIgnoreCase);

        private static List<PackageInfo> UsersPackages()
        {
            var own = new List<PackageInfo>();
            foreach (var p in PackageInfo.GetAllRegisteredPackages()) if (IsUsersOwn(p)) own.Add(p);
            return own;
        }

        internal static List<string> All(string extension) => Find(f => f.EndsWith(extension, StringComparison.OrdinalIgnoreCase), settings: false);

        // Always looked at, text or binary. Anything else counts if it's one of Unity's text files.
        private static readonly string[] AssetExtensions = { ".unity", ".prefab", ".asset", ".preset", ".playable", ".controller", ".overridecontroller", ".scenetemplate" };

        /// <summary>Every file of the user's that can point at a script.</summary>
        internal static List<string> Assets() => Find(f =>
        {
            string extension = Path.GetExtension(f).ToLowerInvariant();
            if (extension == ".meta" || extension == ".cs") return false;
            return Array.IndexOf(AssetExtensions, extension) >= 0 || IsText(f);
        }, settings: true);

        private static List<string> Find(Predicate<string> wanted, bool settings)
        {
            var roots = new List<string> { Path.GetFullPath(Application.dataPath) };
            foreach (var p in UsersPackages()) roots.Add(Path.GetFullPath(p.resolvedPath));
            string projectSettings = Path.Combine(Root, "ProjectSettings");
            if (settings && Directory.Exists(projectSettings)) roots.Add(projectSettings);

            var files = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string root in roots)
                foreach (string f in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
                    if (wanted(f) && seen.Add(f)) files.Add(f);
            return files;
        }

        // Unity's text assets start with "%YAML".
        internal static bool IsText(string path)
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            var head = new byte[8];
            int n = fs.Read(head, 0, head.Length);
            return Encoding.ASCII.GetString(head, 0, n).Contains("%YAML");
        }

        // One character per byte. Everything this tool looks for is plain ASCII, so a file read and written this way keeps
        // every byte that wasn't meant to change, whatever is in it.
        private static readonly Encoding Bytes = Encoding.GetEncoding("iso-8859-1");
        internal static string ReadBytes(string path) => Bytes.GetString(File.ReadAllBytes(path));

        // For files whose text is read (assembly definitions).
        internal static string ReadText(string path, out bool bom)
        {
            var bytes = File.ReadAllBytes(path);
            bom = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF;
            return new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(bytes, bom ? 3 : 0, bytes.Length - (bom ? 3 : 0));
        }

        /// <summary>The name to show: from the project's folder, or Packages/&lt;name&gt;/… for a package kept elsewhere.</summary>
        internal static string Name(string full)
        {
            full = Path.GetFullPath(full);
            if (Inside(full, Root, out string rest)) return rest;
            foreach (var p in UsersPackages())
                if (Inside(full, Path.GetFullPath(p.resolvedPath), out rest)) return $"Packages/{p.name}/{rest}";
            return full.Replace('\\', '/');
        }

        private static bool Inside(string full, string folder, out string rest)
        {
            folder = folder.TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
            bool inside = full.StartsWith(folder, StringComparison.OrdinalIgnoreCase);
            rest = inside ? full.Substring(folder.Length).Replace('\\', '/') : null;
            return inside;
        }

        // =========================================================================================
        //  Changing them (PLAN F1): originals zipped first, then every file or none.
        // =========================================================================================

        internal readonly struct Change
        {
            public readonly string File;
            public readonly byte[] To;
            private Change(string file, byte[] to) { File = file; To = to; }
            /// <summary>For what <see cref="ReadBytes"/> read.</summary>
            public static Change FromBytes(string file, string text) => new Change(file, Bytes.GetBytes(text));
            /// <summary>For what <see cref="ReadText"/> read.</summary>
            public static Change FromText(string file, string text, bool bom) => new Change(file, new UTF8Encoding(false).GetBytes(bom ? "\uFEFF" + text : text));
        }

        /// <summary>
        /// Zips the originals, then writes every change. If one can't be written, the ones before it are put back and this
        /// throws, so a project is never left half changed.
        /// </summary>
        /// <returns>The zip, or null with nothing to write.</returns>
        internal static string WriteAll(List<Change> changes)
        {
            if (changes.Count == 0) return null;

            var locked = new List<string>();
            foreach (var c in changes) if ((File.GetAttributes(c.File) & FileAttributes.ReadOnly) != 0) locked.Add(Name(c.File));
            if (locked.Count > 0)
                throw new IOException($"{locked.Count} file(s) are read-only, so nothing was changed. If your version control locks files, check these out first:\n  "
                                      + string.Join("\n  ", locked.GetRange(0, Math.Min(10, locked.Count))) + (locked.Count > 10 ? $"\n  and {locked.Count - 10} more" : ""));

            string zip = Backup(changes);
            var before = new List<(string file, byte[] bytes)>();
            try
            {
                foreach (var c in changes)
                {
                    before.Add((c.File, File.ReadAllBytes(c.File)));
                    Write(c.File, c.To);
                }
                return zip;
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                var stuck = new List<string>();
                foreach (var (file, bytes) in before)
                    try { Write(file, bytes); }
                    catch (Exception again) when (again is IOException || again is UnauthorizedAccessException)
                    {
                        // The one that couldn't be written is most likely untouched.
                        if (!Same(file, bytes)) stuck.Add(Name(file));
                    }
                string failed = Name(before[before.Count - 1].file);
                throw new IOException(stuck.Count == 0
                    ? $"{failed} couldn't be written ({e.Message}), so nothing was changed. Close any program that may have it open, then try again."
                    : $"{failed} couldn't be written ({e.Message}), and these couldn't be put back: {string.Join(", ", stuck)}. Restore them from {zip}.", e);
            }
        }

        private static bool Same(string file, byte[] bytes)
        {
            try { return File.ReadAllBytes(file).AsSpan().SequenceEqual(bytes); }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) { return false; }
        }

        // Virus scanners and version control hold a file for a moment: wait for them, up to two seconds.
        private static void Write(string file, byte[] bytes)
        {
            for (int attempt = 1; ; attempt++)
                try
                {
                    // Opened without emptying it, so a file that's locked keeps what it holds.
                    using var fs = new FileStream(file, FileMode.Open, FileAccess.Write, FileShare.Read);
                    fs.Write(bytes, 0, bytes.Length);
                    fs.SetLength(bytes.Length);
                    return;
                }
                catch (Exception e) when (attempt < 10 && (e is IOException || e is UnauthorizedAccessException)) { Thread.Sleep(200); }
        }

        // <project>/Backups/UpgradeFromFree_<time>.zip: outside Assets, so Unity never imports it.
        private static string Backup(List<Change> changes)
        {
            string dir = Path.Combine(Root, "Backups");
            Directory.CreateDirectory(dir);
            string stamp = Path.Combine(dir, $"UpgradeFromFree_{DateTime.Now:yyyyMMdd_HHmmss}"), path = stamp + ".zip";
            for (int n = 2; File.Exists(path); n++) path = $"{stamp}_{n}.zip";
            using var fs = new FileStream(path, FileMode.CreateNew);
            using var zip = new ZipArchive(fs, ZipArchiveMode.Create);
            foreach (var c in changes)
            {
                // A package kept outside the project gets a folder of its own: unzipped as Packages/…, it would become a second copy.
                string name = Inside(Path.GetFullPath(c.File), Root, out string rest) ? rest : "OutsideTheProject/" + Name(c.File).Replace(":", "");
                using var entry = zip.CreateEntry(name, System.IO.Compression.CompressionLevel.Optimal).Open();
                var bytes = File.ReadAllBytes(c.File);
                entry.Write(bytes, 0, bytes.Length);
            }
            return path;
        }
    }
}
#endif
