using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEngine;

namespace Conjinn.Blender
{
    /// <summary>
    /// Finds a Blender installation: a path set in Settings, the official installer locations,
    /// PATH, and every Steam library (Steam can keep games on several drives).
    /// </summary>
    internal static class BlenderLocator
    {
        public const string PathPrefKey = "Conjinn.BlenderPath";

        public static string Find()
        {
            var custom = EditorPrefs.GetString(PathPrefKey, "").Trim().Trim('"');
            if (!string.IsNullOrEmpty(custom)) return File.Exists(custom) ? custom : null;
            return Candidates().FirstOrDefault(File.Exists);
        }

        static IEnumerable<string> Candidates()
        {
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            switch (Application.platform)
            {
                case RuntimePlatform.WindowsEditor:
                {
                    // Official installer: "Blender Foundation\Blender 4.2\blender.exe" etc. Newest version first.
                    foreach (var root in new[]
                             {
                                 Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                                 Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
                             })
                    {
                        var foundation = Path.Combine(root, "Blender Foundation");
                        if (!Directory.Exists(foundation)) continue;
                        foreach (var dir in Directory.GetDirectories(foundation).OrderByDescending(d => d, StringComparer.OrdinalIgnoreCase))
                            yield return Path.Combine(dir, "blender.exe");
                    }
                    foreach (var lib in SteamLibraries(WindowsSteamRoots()))
                        yield return Path.Combine(lib, "steamapps", "common", "Blender", "blender.exe");
                    foreach (var d in PathDirs()) yield return Path.Combine(d, "blender.exe");
                    break;
                }
                case RuntimePlatform.OSXEditor:
                {
                    yield return "/Applications/Blender.app/Contents/MacOS/Blender";
                    yield return Path.Combine(home, "Applications", "Blender.app", "Contents", "MacOS", "Blender");
                    var steam = Path.Combine(home, "Library", "Application Support", "Steam");
                    foreach (var lib in SteamLibraries(new[] { steam }))
                        yield return Path.Combine(lib, "steamapps", "common", "Blender", "Blender.app", "Contents", "MacOS", "Blender");
                    break;
                }
                default: // Linux
                {
                    var roots = new[]
                    {
                        Path.Combine(home, ".steam", "steam"),
                        Path.Combine(home, ".local", "share", "Steam"),
                        Path.Combine(home, ".var", "app", "com.valvesoftware.Steam", ".local", "share", "Steam"), // Flatpak
                    };
                    foreach (var lib in SteamLibraries(roots))
                        yield return Path.Combine(lib, "steamapps", "common", "Blender", "blender");
                    yield return "/snap/bin/blender";
                    foreach (var d in PathDirs()) yield return Path.Combine(d, "blender");
                    break;
                }
            }
        }

        static IEnumerable<string> WindowsSteamRoots()
        {
            var roots = new List<string>();
            try
            {
                // Steam records its own install folder here (e.g. "d:/steam").
                using (var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam"))
                    if (key?.GetValue("SteamPath") is string p && p.Length > 0) roots.Add(p.Replace('/', '\\'));
            }
            catch { /* no registry access; fall back to the default location */ }
            roots.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Steam"));
            return roots;
        }

        /// <summary>Each Steam root plus every extra library listed in steamapps/libraryfolders.vdf.</summary>
        static IEnumerable<string> SteamLibraries(IEnumerable<string> steamRoots)
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var root in steamRoots)
            {
                if (string.IsNullOrEmpty(root) || !Directory.Exists(root)) continue;
                if (seen.Add(Path.GetFullPath(root))) yield return root;

                var vdf = Path.Combine(root, "steamapps", "libraryfolders.vdf");
                if (!File.Exists(vdf)) continue;
                string text;
                try { text = File.ReadAllText(vdf); } catch { continue; }
                // Lines look like:  "path"		"E:\\SteamLibrary"
                foreach (Match m in Regex.Matches(text, "\"path\"\\s+\"([^\"]+)\""))
                {
                    var lib = m.Groups[1].Value.Replace("\\\\", "\\");
                    if (Directory.Exists(lib) && seen.Add(Path.GetFullPath(lib))) yield return lib;
                }
            }
        }

        static IEnumerable<string> PathDirs() =>
            (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator)
            .Where(d => !string.IsNullOrWhiteSpace(d)).Select(d => d.Trim('"'));
    }
}
