using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading.Tasks;
using Conjinn.Mcp;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;
using static Conjinn.Mcp.ToolRegistry;
using Tool = Conjinn.Mcp.Tool; // UnityEditor also has a type named Tool

namespace Conjinn
{
    /// <summary>The tools Claude can call. Every change goes through Undo so Ctrl+Z reverts it.</summary>
#if UNITY_6000_7_OR_NEWER
    // Editor state must survive entering Play mode, so opt out of Unity 6.7's automatic static reset.
    [Unity.Scripting.LifecycleManagement.NoAutoStaticsCleanup]
#endif
    internal static class UnityTools
    {
        const string GeneratedFolder = "Assets/Conjinn";

        public static void Register(Action<Tool> add)
        {
            add(Sync("get_scene_hierarchy",
                "List GameObjects in the open scene(s) as an indented tree with their paths, components, active state and position. " +
                "Call this first to learn exact paths before changing anything.",
                Obj(new JObject
                {
                    ["root"] = Str("Optional path of a GameObject to list only its children."),
                    ["max_depth"] = Num("How many levels deep to go (default 6)."),
                }),
                GetHierarchy));

            add(Sync("create_gameobject",
                "Create a GameObject in the open scene, optionally as a primitive shape, under a parent, at a position.",
                Obj(new JObject
                {
                    ["name"] = Str("Name of the new GameObject."),
                    ["primitive"] = Choice("Shape to create (default Empty).", "Empty", "Cube", "Sphere", "Capsule", "Cylinder", "Plane", "Quad"),
                    ["parent"] = Str("Optional path of the parent GameObject."),
                    ["position"] = Vec3("Local position [x,y,z]."),
                    ["rotation"] = Vec3("Local rotation as Euler angles in degrees [x,y,z]."),
                    ["scale"] = Vec3("Local scale [x,y,z]."),
                }, "name"),
                CreateGameObject));

            add(Sync("modify_gameobject",
                "Rename, re-parent, move, rotate, scale, or activate/deactivate a GameObject. Only the fields you pass change.",
                Obj(new JObject
                {
                    ["path"] = Str("Path of the GameObject, e.g. 'Level/Player'."),
                    ["name"] = Str("New name."),
                    ["parent"] = Str("New parent path; empty string moves it to the scene root."),
                    ["position"] = Vec3("Local position [x,y,z]."),
                    ["rotation"] = Vec3("Local rotation as Euler angles in degrees [x,y,z]."),
                    ["scale"] = Vec3("Local scale [x,y,z]."),
                    ["active"] = Bool("Whether the GameObject is active."),
                }, "path"),
                ModifyGameObject));

            add(Sync("delete_gameobject",
                "Delete a GameObject and its children.",
                Obj(new JObject { ["path"] = Str("Path of the GameObject.") }, "path"),
                DeleteGameObject));

            add(Sync("get_components",
                "List the components on a GameObject and their editable properties with current values. " +
                "Use the property names shown here with set_component_properties.",
                Obj(new JObject { ["path"] = Str("Path of the GameObject.") }, "path"),
                GetComponents));

            add(Sync("add_component",
                "Add a component to a GameObject, e.g. Rigidbody, BoxCollider, Light, AudioSource, or one of the project's own scripts. " +
                "If the script was just written with create_script, it is attached automatically when this turn ends and Unity has compiled it.",
                Obj(new JObject
                {
                    ["path"] = Str("Path of the GameObject."),
                    ["type"] = Str("Component type name, e.g. 'Rigidbody' or 'PlayerController'."),
                }, "path", "type"),
                AddComponent));

            add(Sync("remove_component",
                "Remove a component from a GameObject.",
                Obj(new JObject
                {
                    ["path"] = Str("Path of the GameObject."),
                    ["type"] = Str("Component type name."),
                }, "path", "type"),
                RemoveComponent));

            add(Sync("set_component_properties",
                "Set properties on a component. Values: numbers, booleans, strings, enum names, [x,y,z] vectors, colors " +
                "('#ff0000' or [r,g,b,a] 0-1), or for references a scene path ('Level/Player') or asset path ('Assets/...').",
                Obj(new JObject
                {
                    ["path"] = Str("Path of the GameObject."),
                    ["component"] = Str("Component type name, e.g. 'Rigidbody'."),
                    ["properties"] = new JObject
                    {
                        ["type"] = "object", ["additionalProperties"] = true,
                        ["description"] = "Property name to value, e.g. {\"mass\": 2, \"useGravity\": false}.",
                    },
                }, "path", "component", "properties"),
                SetComponentProperties));

            add(Sync("set_color",
                "Give a GameObject's renderer a color by creating a material for it (saved under Assets/Conjinn/Materials). " +
                "Works with the built-in, URP and HDRP render pipelines.",
                Obj(new JObject
                {
                    ["path"] = Str("Path of the GameObject (must have a Renderer)."),
                    ["color"] = new JObject { ["description"] = "Hex like '#ff3300', a name like 'red', or [r,g,b] / [r,g,b,a] floats 0-1." },
                }, "path", "color"),
                SetColor));

            add(Sync("create_script",
                "Create or overwrite a C# script in the project. After writing scripts, call wait_for_compilation to see compiler errors. " +
                "A MonoBehaviour's class name must match its file name.",
                Obj(new JObject
                {
                    ["path"] = Str("Path under Assets ending in .cs, e.g. 'Assets/Scripts/PlayerController.cs'."),
                    ["contents"] = Str("Full C# source of the file."),
                }, "path", "contents"),
                CreateScript));

            add(new Tool
            {
                Name = "wait_for_compilation",
                Description = "Wait until Unity has finished compiling scripts and return any compiler errors and warnings.",
                Schema = Obj(new JObject()),
                Handler = WaitForCompilation,
            });

            add(Sync("read_console",
                "Read recent messages from the Unity Console (logs, warnings, errors, exceptions).",
                Obj(new JObject
                {
                    ["count"] = Num("How many recent messages (default 30)."),
                    ["errors_only"] = Bool("Only errors and exceptions."),
                }),
                args =>
                {
                    var lines = LogCapture.Recent((int?)args["count"] ?? 30, (bool?)args["errors_only"] ?? false);
                    return lines.Count > 0 ? string.Join("\n", lines) : "The console is empty.";
                }));

            add(Sync("save_project_notes",
                "Save the project notes (CLAUDE.md in the project root), which you read at the start of every chat. " +
                "Pass the whole file. To update existing notes, Read them first and keep what is already there.",
                Obj(new JObject { ["contents"] = Str("Full Markdown text of the notes.") }, "contents"),
                SaveProjectNotes));

            add(Sync("save_scene",
                "Save the open scene(s).",
                Obj(new JObject()),
                _ =>
                {
                    if (EditorApplication.isPlaying) throw new ToolException("Can't save while in Play mode.");
                    return EditorSceneManager.SaveOpenScenes() ? "Saved." : "Save was cancelled or failed.";
                }));
        }

        // ---------------- scene ----------------

        static string GetHierarchy(JObject args)
        {
            int maxDepth = (int?)args["max_depth"] ?? 6;
            var sb = new StringBuilder();
            var rootPath = (string)args["root"];
            if (!string.IsNullOrEmpty(rootPath))
            {
                var root = SceneUtil.Require(rootPath);
                Describe(root.transform, 0, maxDepth, sb);
            }
            else
            {
                for (int s = 0; s < SceneManager.sceneCount; s++)
                {
                    var scene = SceneManager.GetSceneAt(s);
                    if (!scene.isLoaded) continue;
                    sb.AppendLine($"Scene '{scene.name}'{(scene.isDirty ? " (unsaved)" : "")}:");
                    foreach (var go in scene.GetRootGameObjects()) Describe(go.transform, 1, maxDepth, sb);
                }
            }
            if (EditorApplication.isPlaying) sb.AppendLine("Note: the editor is in Play mode; changes are lost when it stops.");
            return sb.Length > 0 ? sb.ToString() : "The scene is empty.";
        }

        static void Describe(Transform t, int depth, int maxDepth, StringBuilder sb)
        {
            var comps = t.GetComponents<Component>().Where(c => c != null && !(c is Transform)).Select(c => c.GetType().Name);
            sb.Append(' ', depth * 2).Append("- ").Append(SceneUtil.PathOf(t));
            if (!t.gameObject.activeSelf) sb.Append(" [inactive]");
            sb.Append(" pos=").Append(SceneUtil.Fmt(t.localPosition));
            var c = string.Join(", ", comps);
            if (c.Length > 0) sb.Append(" {").Append(c).Append('}');
            sb.AppendLine();
            if (depth >= maxDepth)
            {
                if (t.childCount > 0) sb.Append(' ', depth * 2 + 2).AppendLine($"... {t.childCount} more children");
                return;
            }
            foreach (Transform child in t) Describe(child, depth + 1, maxDepth, sb);
        }

        static string CreateGameObject(JObject args)
        {
            var name = (string)args["name"];
            var primitive = (string)args["primitive"] ?? "Empty";
            GameObject go;
            if (primitive == "Empty") go = new GameObject(name);
            else
            {
                if (!System.Enum.TryParse(primitive, true, out PrimitiveType pt))
                    throw new ToolException($"Unknown primitive '{primitive}'.");
                go = GameObject.CreatePrimitive(pt);
                go.name = name;
            }
            Undo.RegisterCreatedObjectUndo(go, $"Create {name}");

            var parentPath = (string)args["parent"];
            if (!string.IsNullOrEmpty(parentPath))
                Undo.SetTransformParent(go.transform, SceneUtil.Require(parentPath).transform, false, "Parent");

            go.transform.localPosition = SceneUtil.ToVector3(args["position"], Vector3.zero);
            go.transform.localEulerAngles = SceneUtil.ToVector3(args["rotation"], Vector3.zero);
            go.transform.localScale = SceneUtil.ToVector3(args["scale"], Vector3.one);
            SceneUtil.Reveal(go);
            return $"Created '{SceneUtil.PathOf(go.transform)}' ({primitive}) at {SceneUtil.Fmt(go.transform.position)}.";
        }

        static string ModifyGameObject(JObject args)
        {
            var go = SceneUtil.Require((string)args["path"]);
            var t = go.transform;
            Undo.RecordObject(go, "Modify GameObject");
            Undo.RecordObject(t, "Modify GameObject");

            if (args["name"] != null) go.name = (string)args["name"];
            if (args["parent"] != null)
            {
                var p = (string)args["parent"];
                Undo.SetTransformParent(t, string.IsNullOrEmpty(p) ? null : SceneUtil.Require(p).transform, true, "Re-parent");
            }
            if (args["position"] != null) t.localPosition = SceneUtil.ToVector3(args["position"], t.localPosition);
            if (args["rotation"] != null) t.localEulerAngles = SceneUtil.ToVector3(args["rotation"], t.localEulerAngles);
            if (args["scale"] != null) t.localScale = SceneUtil.ToVector3(args["scale"], t.localScale);
            if (args["active"] != null) go.SetActive((bool)args["active"]);
            SceneUtil.Reveal(go);
            return $"Updated '{SceneUtil.PathOf(t)}': pos={SceneUtil.Fmt(t.localPosition)} rot={SceneUtil.Fmt(t.localEulerAngles)} " +
                   $"scale={SceneUtil.Fmt(t.localScale)} active={go.activeSelf}.";
        }

        static string DeleteGameObject(JObject args)
        {
            var go = SceneUtil.Require((string)args["path"]);
            var path = SceneUtil.PathOf(go.transform);
            Undo.DestroyObjectImmediate(go);
            return $"Deleted '{path}'.";
        }

        // ---------------- components ----------------

        static string GetComponents(JObject args)
        {
            var go = SceneUtil.Require((string)args["path"]);
            var sb = new StringBuilder();
            foreach (var c in go.GetComponents<Component>())
            {
                if (c == null) { sb.AppendLine("- (missing script)"); continue; }
                sb.AppendLine($"- {c.GetType().Name}");
                var so = new SerializedObject(c);
                var it = so.GetIterator();
                bool enter = true;
                int shown = 0;
                while (it.NextVisible(enter) && shown < 40)
                {
                    enter = false;
                    if (it.name == "m_Script" || it.name == "m_ObjectHideFlags") continue;
                    sb.AppendLine($"    {it.name} ({it.propertyType}) = {Short(it)}");
                    shown++;
                }
            }
            return sb.ToString();
        }

        static string Short(SerializedProperty p)
        {
            switch (p.propertyType)
            {
                case SerializedPropertyType.Integer: return p.intValue.ToString();
                case SerializedPropertyType.Boolean: return p.boolValue ? "true" : "false";
                case SerializedPropertyType.Float: return p.floatValue.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);
                case SerializedPropertyType.String: return $"\"{p.stringValue}\"";
                case SerializedPropertyType.Enum:
                    return p.enumValueIndex >= 0 && p.enumValueIndex < p.enumNames.Length ? p.enumNames[p.enumValueIndex] : p.intValue.ToString();
                case SerializedPropertyType.Vector3: return SceneUtil.Fmt(p.vector3Value);
                case SerializedPropertyType.Vector2: return p.vector2Value.ToString();
                case SerializedPropertyType.Color: return "#" + ColorUtility.ToHtmlStringRGBA(p.colorValue);
                case SerializedPropertyType.ObjectReference: return p.objectReferenceValue ? p.objectReferenceValue.name : "None";
                default: return p.isArray ? $"[{p.arraySize} items]" : $"({p.propertyType})";
            }
        }

        static string AddComponent(JObject args)
        {
            var path = (string)args["path"];
            var typeName = ((string)args["type"]).Trim();
            var go = SceneUtil.Require(path);
            var type = SceneUtil.FindComponentType(typeName);
            if (type == null)
            {
                // A script written this turn isn't compiled into a loadable type yet.
                var guids = AssetDatabase.FindAssets($"{typeName} t:MonoScript");
                if (guids.Any(g => Path.GetFileNameWithoutExtension(AssetDatabase.GUIDToAssetPath(g)) == typeName))
                {
                    PendingActions.QueueAttach(SceneUtil.PathOf(go.transform), typeName);
                    return $"'{typeName}' exists as a script but isn't loaded yet. It will be attached to '{path}' automatically " +
                           "when this turn ends and Unity reloads scripts. Do not try to attach it again.";
                }
                throw new ToolException($"No component type named '{typeName}'. If it's a new script, create it with create_script first.");
            }
            if (typeof(Transform).IsAssignableFrom(type)) throw new ToolException("Every GameObject already has a Transform.");
            var comp = Undo.AddComponent(go, type);
            if (comp == null) throw new ToolException($"Unity refused to add {type.Name} (it may conflict with an existing component).");
            SceneUtil.Reveal(go);
            return $"Added {type.Name} to '{SceneUtil.PathOf(go.transform)}'.";
        }

        static string RemoveComponent(JObject args)
        {
            var go = SceneUtil.Require((string)args["path"]);
            var type = SceneUtil.FindComponentType((string)args["type"])
                       ?? throw new ToolException($"No component type named '{args["type"]}'.");
            var comp = go.GetComponent(type);
            if (comp == null) throw new ToolException($"'{args["path"]}' has no {type.Name}.");
            Undo.DestroyObjectImmediate(comp);
            return $"Removed {type.Name} from '{SceneUtil.PathOf(go.transform)}'.";
        }

        static string SetComponentProperties(JObject args)
        {
            var go = SceneUtil.Require((string)args["path"]);
            var compName = (string)args["component"];
            var type = SceneUtil.FindComponentType(compName) ?? throw new ToolException($"No component type named '{compName}'.");
            var comp = go.GetComponent(type);
            if (comp == null) throw new ToolException($"'{args["path"]}' has no {type.Name}. Add it first.");
            var props = args["properties"] as JObject ?? throw new ToolException("'properties' must be an object.");

            Undo.RecordObject(comp, $"Set {type.Name} properties");
            var so = new SerializedObject(comp);
            var results = new List<string>();
            foreach (var kv in props)
            {
                try
                {
                    var sp = so.FindProperty(kv.Key)
                             ?? so.FindProperty("m_" + char.ToUpperInvariant(kv.Key[0]) + kv.Key.Substring(1));
                    if (sp != null)
                    {
                        SetSerialized(sp, kv.Value);
                        results.Add($"{kv.Key} = {kv.Value.ToString(Newtonsoft.Json.Formatting.None)}");
                    }
                    else if (SetByReflection(comp, kv.Key, kv.Value)) results.Add($"{kv.Key} = {kv.Value.ToString(Newtonsoft.Json.Formatting.None)}");
                    else results.Add($"{kv.Key}: not found (use get_components to see property names)");
                }
                catch (Exception e) { results.Add($"{kv.Key}: failed ({e.Message})"); }
            }
            so.ApplyModifiedProperties();
            SceneUtil.Reveal(go);
            return $"{type.Name} on '{SceneUtil.PathOf(go.transform)}':\n" + string.Join("\n", results);
        }

        static void SetSerialized(SerializedProperty p, JToken v)
        {
            switch (p.propertyType)
            {
                case SerializedPropertyType.Integer:
                case SerializedPropertyType.LayerMask: p.intValue = (int)v; break;
                case SerializedPropertyType.Boolean: p.boolValue = (bool)v; break;
                case SerializedPropertyType.Float: p.floatValue = (float)v; break;
                case SerializedPropertyType.String: p.stringValue = (string)v; break;
                case SerializedPropertyType.Color: p.colorValue = SceneUtil.ToColor(v); break;
                case SerializedPropertyType.Vector3: p.vector3Value = SceneUtil.ToVector3(v, p.vector3Value); break;
                case SerializedPropertyType.Vector2:
                    var a2 = (JArray)v; p.vector2Value = new Vector2((float)a2[0], (float)a2[1]); break;
                case SerializedPropertyType.Quaternion: p.quaternionValue = Quaternion.Euler(SceneUtil.ToVector3(v, Vector3.zero)); break;
                case SerializedPropertyType.Enum:
                    if (v.Type == JTokenType.Integer) { p.intValue = (int)v; break; }
                    var s = ((string)v).Replace(" ", "");
                    int idx = Array.FindIndex(p.enumNames, n => string.Equals(n.Replace(" ", ""), s, StringComparison.OrdinalIgnoreCase));
                    if (idx < 0) idx = Array.FindIndex(p.enumDisplayNames, n => string.Equals(n.Replace(" ", ""), s, StringComparison.OrdinalIgnoreCase));
                    if (idx < 0) throw new ToolException($"'{v}' is not one of: {string.Join(", ", p.enumNames)}");
                    p.enumValueIndex = idx; break;
                case SerializedPropertyType.ObjectReference: p.objectReferenceValue = ResolveReference(p, (string)v); break;
                default: throw new ToolException($"Setting {p.propertyType} properties isn't supported yet.");
            }
        }

        static UnityEngine.Object ResolveReference(SerializedProperty p, string s)
        {
            if (string.IsNullOrEmpty(s) || s == "None" || s == "null") return null;
            var candidates = new List<UnityEngine.Object>();
            if (s.StartsWith("Assets/") || s.StartsWith("Packages/"))
                candidates.AddRange(AssetDatabase.LoadAllAssetsAtPath(s));
            else
            {
                var go = SceneUtil.Require(s);
                candidates.Add(go);
                candidates.AddRange(go.GetComponents<Component>());
            }
            // Assign each candidate until one sticks: Unity rejects objects of the wrong type.
            foreach (var c in candidates)
            {
                p.objectReferenceValue = c;
                if (p.objectReferenceValue == c) return c;
            }
            throw new ToolException($"Nothing at '{s}' fits property '{p.name}' ({p.type}).");
        }

        static bool SetByReflection(Component comp, string name, JToken v)
        {
            const BindingFlags flags = BindingFlags.Public | BindingFlags.Instance | BindingFlags.IgnoreCase;
            var type = comp.GetType();
            var prop = type.GetProperty(name, flags);
            if (prop != null && prop.CanWrite) { prop.SetValue(comp, Convert(v, prop.PropertyType)); return true; }
            var field = type.GetField(name, flags);
            if (field != null) { field.SetValue(comp, Convert(v, field.FieldType)); return true; }
            return false;
        }

        static object Convert(JToken v, Type t)
        {
            if (t == typeof(Vector3)) return SceneUtil.ToVector3(v, Vector3.zero);
            if (t == typeof(Color)) return SceneUtil.ToColor(v);
            if (t == typeof(Quaternion)) return Quaternion.Euler(SceneUtil.ToVector3(v, Vector3.zero));
            if (t.IsEnum) return System.Enum.Parse(t, (string)v, true);
            return v.ToObject(t);
        }

        // ---------------- materials ----------------

        static string SetColor(JObject args)
        {
            var go = SceneUtil.Require((string)args["path"]);
            var renderer = go.GetComponent<Renderer>();
            if (renderer == null) throw new ToolException($"'{args["path"]}' has no Renderer to color.");
            var color = SceneUtil.ToColor(args["color"]);

            var source = renderer.sharedMaterial;
            if (source == null)
            {
                var rp = GraphicsSettings.currentRenderPipeline;
                source = rp != null ? rp.defaultMaterial : AssetDatabase.GetBuiltinExtraResource<Material>("Default-Material.mat");
            }
            var mat = new Material(source);
            bool set = false;
            foreach (var prop in new[] { "_BaseColor", "_Color" })
                if (mat.HasProperty(prop)) { mat.SetColor(prop, color); set = true; }
            if (!set) throw new ToolException($"The shader '{mat.shader.name}' has no color property.");

            EnsureFolder(GeneratedFolder + "/Materials");
            var hex = ColorUtility.ToHtmlStringRGB(color);
            var assetPath = AssetDatabase.GenerateUniqueAssetPath($"{GeneratedFolder}/Materials/{Safe(go.name)}_{hex}.mat");
            AssetDatabase.CreateAsset(mat, assetPath);
            Undo.RecordObject(renderer, "Set color");
            renderer.sharedMaterial = mat;
            SceneUtil.Reveal(go);
            return $"Colored '{SceneUtil.PathOf(go.transform)}' #{hex} using new material {assetPath}.";
        }

        // ---------------- scripts ----------------

        static double _lastScriptWrite = -1;

        static string CreateScript(JObject args)
        {
            var path = ((string)args["path"]).Replace('\\', '/').Trim();
            if (!path.StartsWith("Assets/") || !path.EndsWith(".cs") || path.Contains(".."))
                throw new ToolException("Script path must be under Assets/ and end in .cs.");
            var dir = Path.GetDirectoryName(path)?.Replace('\\', '/');
            if (!string.IsNullOrEmpty(dir)) EnsureFolder(dir);
            bool existed = File.Exists(path);
            File.WriteAllText(path, (string)args["contents"], new UTF8Encoding(false));
            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceUpdate);
            _lastScriptWrite = EditorApplication.timeSinceStartup;
            return $"{(existed ? "Updated" : "Created")} {path}. Call wait_for_compilation to check for errors.";
        }

        static async Task<string> WaitForCompilation(JObject args)
        {
            var start = await MainThread.Run(() => EditorApplication.timeSinceStartup);
            bool refreshed = false;
            double refreshedAt = 0;
            while (true)
            {
                var state = await MainThread.Run(() => (
                    now: EditorApplication.timeSinceStartup,
                    compiling: EditorApplication.isCompiling,
                    started: LogCapture.LastCompileStarted,
                    finished: LogCapture.LastCompileFinished));

                // Rely on the compilationFinished event, not isCompiling: while assembly reload is
                // locked (it is, during a Claude turn) isCompiling may not reflect a finished compile.
                bool startedSinceWrite = state.started >= _lastScriptWrite;
                bool compiledSinceWrite = startedSinceWrite && state.finished >= state.started;
                if (compiledSinceWrite || (_lastScriptWrite < 0 && !state.compiling)) break;

                if (!startedSinceWrite && !refreshed && state.now - start > 3)
                {
                    // Nothing has started compiling; nudge Unity once.
                    await MainThread.Run(() => { AssetDatabase.Refresh(); return 0; });
                    refreshed = true;
                    refreshedAt = state.now;
                }
                // Unchanged source doesn't trigger a compile at all; don't wait forever for one.
                if (refreshed && !startedSinceWrite && !state.compiling && state.now - refreshedAt > 5) break;
                if (state.now - start > 150) return "Still compiling after 150 seconds; call wait_for_compilation again.";
                await Task.Delay(250);
            }

            var errors = LogCapture.LastCompileErrors;
            var warnings = LogCapture.LastCompileWarnings;
            if (errors.Count == 0)
            {
                // SessionState may only be touched on the main thread.
                bool queued = await MainThread.Run(() => PendingActions.HasQueued);
                return "Compiled with no errors." + (warnings.Count > 0 ? $" {warnings.Count} warning(s):\n" + string.Join("\n", warnings.Take(10)) : "") +
                       (queued ? "\nQueued components will be attached when this turn ends." : "");
            }
            return $"{errors.Count} compiler error(s):\n" + string.Join("\n", errors.Take(20));
        }

        // ---------------- project notes ----------------

        // Marks notes that Conjinn wrote. Anyone else's CLAUDE.md is only replaced after the user says yes.
        const string NotesMarker = "<!-- Project notes created with Conjinn -->";

        static string ProjectRoot => Path.GetFullPath(Path.Combine(Application.dataPath, ".."));
        static string NotesPath => Path.Combine(ProjectRoot, "CLAUDE.md");

        /// <summary>True if Claude Code already has a notes file for this project.</summary>
        internal static bool HasProjectNotes =>
            File.Exists(NotesPath) || File.Exists(Path.Combine(ProjectRoot, ".claude", "CLAUDE.md"));

        static string SaveProjectNotes(JObject args)
        {
            var contents = ((string)args["contents"])?.Trim();
            if (string.IsNullOrEmpty(contents)) throw new ToolException("The notes are empty; nothing was saved.");
            if (!contents.Contains(NotesMarker)) contents = NotesMarker + "\n" + contents;

            bool existed = File.Exists(NotesPath);
            if (existed)
            {
                var old = File.ReadAllText(NotesPath);
                if (!old.Contains(NotesMarker) && !EditorUtility.DisplayDialog("Replace CLAUDE.md?",
                        "This project already has a CLAUDE.md that Conjinn didn't create. Replace it with Claude's new version?",
                        "Replace", "Keep mine"))
                    throw new ToolException("The user chose to keep their own CLAUDE.md. Nothing was saved; don't try again.");

                // Not covered by Unity's Undo, so keep the previous version.
                var backupDir = Path.Combine(ProjectRoot, "Library", "Conjinn");
                Directory.CreateDirectory(backupDir);
                File.Copy(NotesPath, Path.Combine(backupDir, "CLAUDE.md.bak"), true);
            }

            File.WriteAllText(NotesPath, contents + "\n", new UTF8Encoding(false));
            return existed
                ? "Updated the project notes (CLAUDE.md). The previous version is in Library/Conjinn/CLAUDE.md.bak."
                : "Created the project notes (CLAUDE.md in the project folder).";
        }

        // ---------------- helpers ----------------

        static void EnsureFolder(string folder)
        {
            if (AssetDatabase.IsValidFolder(folder)) return;
            var parent = Path.GetDirectoryName(folder)?.Replace('\\', '/');
            if (!string.IsNullOrEmpty(parent)) EnsureFolder(parent);
            AssetDatabase.CreateFolder(parent, Path.GetFileName(folder));
        }

        static string Safe(string s) => string.Concat(s.Select(ch => Path.GetInvalidFileNameChars().Contains(ch) ? '_' : ch));
    }
}
