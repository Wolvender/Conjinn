using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Conjinn.Mcp;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;
using static Conjinn.Mcp.ToolRegistry;
using Tool = Conjinn.Mcp.Tool;

namespace Conjinn.Blender
{
    /// <summary>
    /// Lets Claude model in Blender without the user opening it: runs a Python script in headless Blender,
    /// exports an FBX, imports it into the project and optionally places it in the scene.
    /// </summary>
    internal static class BlenderTools
    {
        // Runs inside Blender: builds the model from the user's script, then exports FBX with Unity-friendly axes.
        const string Wrapper = @"
import bpy, sys, traceback
argv = sys.argv[sys.argv.index('--') + 1:]
script_path, out_path = argv
bpy.ops.wm.read_factory_settings(use_empty=True)
src = open(script_path, encoding='utf-8').read()
try:
    exec(compile(src, 'model_script.py', 'exec'), {'bpy': bpy, '__name__': '__main__'})
except Exception:
    traceback.print_exc()
    sys.exit(2)
objs = [o for o in bpy.context.scene.objects if o.type in {'MESH', 'ARMATURE', 'EMPTY'}]
if not objs:
    print('CONJINN_ERROR: the script created no objects')
    sys.exit(3)
bpy.ops.export_scene.fbx(filepath=out_path, object_types={'MESH', 'ARMATURE', 'EMPTY'},
    apply_scale_options='FBX_SCALE_ALL', bake_space_transform=True,
    axis_forward='-Z', axis_up='Y', path_mode='COPY', embed_textures=True,
    add_leaf_bones=False, bake_anim_use_nla_strips=False, bake_anim_use_all_actions=True)
import json
def _inp(b, *names):
    for n in names:
        if n in b.inputs: return b.inputs[n].default_value
    return None
mats = {}
for m in bpy.data.materials:
    if not m.use_nodes: continue
    b = next((n for n in m.node_tree.nodes if n.type == 'BSDF_PRINCIPLED'), None)
    if b is None: continue
    em = _inp(b, 'Emission Color', 'Emission')
    mats[m.name] = {'metallic': float(_inp(b, 'Metallic') or 0), 'roughness': float(_inp(b, 'Roughness') if _inp(b, 'Roughness') is not None else 0.5),
        'emission': [float(x) for x in em][:3] if em is not None else [0, 0, 0],
        'emission_strength': float(_inp(b, 'Emission Strength') or 0)}
with open(out_path + '.materials.json', 'w') as f: json.dump(mats, f)
print('CONJINN_OK', len(objs))
";

        public static void Register(Action<Tool> add)
        {
            add(new Tool
            {
                Name = "blender_create_model",
                Description =
                    "Model a 3D object with a Blender Python (bpy) script, run in the background (the user never sees Blender), " +
                    "and import it into the Unity project as an FBX. The script starts from an EMPTY scene (no default cube/camera/light). " +
                    "Use Z-up Blender coordinates, 1 unit = 1 meter, put the model's origin at its base/pivot, and give materials a " +
                    "Principled BSDF base color. Don't call bpy.ops.export_* or save files; export is automatic. " +
                    "ORIENTATION: Z is UP in Blender, so anything that stands (characters, trees, swords held point-up) must be TALL ALONG Z, never along Y. " +
                    "Its front must face -Y (Blender's front view looks along +Y). Export converts to Unity's axes automatically; do not rotate to compensate. " +
                    "Returns Blender's error output if the script fails so you can fix it and call again.",
                Schema = Obj(new JObject
                {
                    ["asset_path"] = Str("Where to save in Unity: path under Assets ending in .fbx, e.g. 'Assets/Models/Crate.fbx'."),
                    ["script"] = Str("Full Python source using bpy that creates the objects."),
                    ["place_in_scene"] = Bool("Also add the model to the open scene (default true). Ignored when re-exporting an asset_path that already has instances in the scene: those update in place."),
                    ["position"] = Vec3("Scene position [x,y,z] if placed (default [0,0,0])."),
                }, "asset_path", "script"),
                Handler = CreateModel,
            });
        }

        static Process _running;
        static volatile bool _cancelRequested;

        /// <summary>Called when the user presses Stop: ends a Blender run in progress and stops its result from importing.</summary>
        public static void CancelRunning()
        {
            _cancelRequested = true;
            try { _running?.Kill(); } catch { /* already gone */ }
        }

        static async Task<string> CreateModel(JObject args)
        {
            _cancelRequested = false;
            var assetPath = ((string)args["asset_path"] ?? "").Replace('\\', '/').Trim();
            if (!assetPath.StartsWith("Assets/") || !assetPath.EndsWith(".fbx", StringComparison.OrdinalIgnoreCase) || assetPath.Contains(".."))
                throw new ToolException("asset_path must be under Assets/ and end in .fbx.");
            var script = (string)args["script"];
            if (string.IsNullOrWhiteSpace(script)) throw new ToolException("script is empty.");

            var blender = await MainThread.Run(BlenderLocator.Find);
            if (blender == null)
                throw new ToolException("Blender was not found. Set 'Blender path' in the Conjinn window settings (Blender is free from blender.org or Steam).");

            var work = Path.Combine(Path.GetTempPath(), "Conjinn-" + Guid.NewGuid().ToString("N").Substring(0, 8));
            Directory.CreateDirectory(work);
            try
            {
                var wrapperFile = Path.Combine(work, "wrapper.py");
                var scriptFile = Path.Combine(work, "model.py");
                var outFile = Path.Combine(work, "out.fbx");
                File.WriteAllText(wrapperFile, Wrapper, new UTF8Encoding(false));
                File.WriteAllText(scriptFile, script, new UTF8Encoding(false));

                var (code, log) = await Task.Run(() => RunBlender(blender, wrapperFile, scriptFile, outFile));
                if (_cancelRequested) throw new ToolException("Cancelled by the user; nothing was imported.");
                if (code != 0 || !File.Exists(outFile))
                    throw new ToolException($"Blender failed (exit code {code}). Output:\n{Tail(log, 40)}");

                return await MainThread.Run(() => Import(outFile, assetPath, args, log));
            }
            finally
            {
                try { Directory.Delete(work, true); } catch { /* temp cleanup is best effort */ }
            }
        }

        static (int code, string log) RunBlender(string exe, string wrapper, string script, string outFile)
        {
            var psi = new ProcessStartInfo(exe)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            foreach (var a in new[] { "-b", "--factory-startup", "--python-exit-code", "1", "--python", wrapper, "--", script, outFile })
                psi.ArgumentList.Add(a);

            var sb = new StringBuilder();
            using (var p = new Process { StartInfo = psi })
            {
                p.OutputDataReceived += (_, e) => { if (e.Data != null) lock (sb) sb.AppendLine(e.Data); };
                p.ErrorDataReceived += (_, e) => { if (e.Data != null) lock (sb) sb.AppendLine(e.Data); };
                p.Start();
                _running = p;
                try
                {
                    if (_cancelRequested) { try { p.Kill(); } catch { } }
                    p.BeginOutputReadLine();
                    p.BeginErrorReadLine();
                    if (!p.WaitForExit(120_000))
                    {
                        try { p.Kill(); } catch { }
                        return (-1, sb + "\nTimed out after 2 minutes.");
                    }
                    p.WaitForExit(); // flush the async output handlers
                    lock (sb) return (p.ExitCode, sb.ToString());
                }
                finally { _running = null; }
            }
        }

        static string Import(string builtFbx, string assetPath, JObject args, string blenderLog)
        {
            var dir = Path.GetDirectoryName(assetPath)?.Replace('\\', '/');
            if (!string.IsNullOrEmpty(dir)) EnsureFolder(dir);
            bool existed = File.Exists(assetPath);
            File.Copy(builtFbx, assetPath, true);
            AssetDatabase.ImportAsset(assetPath, ImportAssetOptions.ForceUpdate);

            try { ExtractAndTuneMaterials(assetPath, builtFbx + ".materials.json"); }
            catch (Exception e) { UnityEngine.Debug.LogWarning("[Conjinn] Could not extract materials: " + e.Message); }

            var model = AssetDatabase.LoadAssetAtPath<GameObject>(assetPath);
            if (model == null) throw new ToolException($"Wrote {assetPath} but Unity could not import it as a model.");

            var msg = $"{(existed ? "Updated" : "Created")} {assetPath}.{OrientationReport(model)}";
            var warnLines = (blenderLog ?? "").Replace("\r", "").Split('\n')
                .Where(l => l.IndexOf("warning", StringComparison.OrdinalIgnoreCase) >= 0).Take(5).ToList();
            if (warnLines.Count > 0) msg += " Blender warnings: " + string.Join(" | ", warnLines.Select(l => l.Trim()));
            // Re-importing an existing model refreshes every instance already in the scene (they're prefab-linked),
            // so adding another copy would leave the user with duplicates.
            int existingInstances = existed ? CountSceneInstances(model) : 0;
            if (existingInstances > 0)
                msg += $" {existingInstances} existing instance(s) in the scene were updated in place; no new copy was added. (For a second object, use a different asset_path.)";
            else if ((bool?)args["place_in_scene"] ?? true)
            {
                var go = (GameObject)PrefabUtility.InstantiatePrefab(model);
                Undo.RegisterCreatedObjectUndo(go, $"Add {model.name}");
                if (args["position"] is JArray pos && pos.Count == 3)
                    go.transform.position = new Vector3((float)pos[0], (float)pos[1], (float)pos[2]);
                Selection.activeGameObject = go;
                msg += $" Added '{go.name}' to the scene at {go.transform.position}.";
            }
            return msg;
        }

        static int CountSceneInstances(GameObject model)
        {
            int n = 0;
            foreach (var t in UnityEngine.Object.FindObjectsByType<Transform>(FindObjectsSortMode.None))
            {
                var go = t.gameObject;
                if (PrefabUtility.IsOutermostPrefabInstanceRoot(go) && PrefabUtility.GetCorrespondingObjectFromSource(go) == model) n++;
            }
            return n;
        }

        /// <summary>
        /// Reports the model's size in Unity (Y is up) and warns when it looks like it was built lying down,
        /// so Claude can fix the script and re-import instead of the user finding a sideways model.
        /// </summary>
        static string OrientationReport(GameObject model)
        {
            GameObject temp = null;
            try
            {
                temp = UnityEngine.Object.Instantiate(model);
                temp.hideFlags = HideFlags.HideAndDontSave;
                Bounds b = default; bool any = false;
                foreach (var r in temp.GetComponentsInChildren<Renderer>())
                {
                    if (!any) { b = r.bounds; any = true; } else b.Encapsulate(r.bounds);
                }
                if (!any) return "";
                var sz = b.size;
                var report = $" Size in Unity: width {sz.x:0.##} m, height {sz.y:0.##} m, depth {sz.z:0.##} m.";
                float longest = Mathf.Max(sz.x, sz.z);
                if (sz.y < longest * 0.6f)
                    report += " WARNING: the model is much wider/deeper than tall. If it should stand upright (character, tree, prop), " +
                              "it was built lying down: Blender Z must be the up axis. Fix the script (rebuild tall along Z, front facing -Y) and call again.";
                return report;
            }
            catch (Exception e) { UnityEngine.Debug.LogWarning("[Conjinn] Orientation check failed: " + e.Message); return ""; }
            finally { if (temp != null) UnityEngine.Object.DestroyImmediate(temp); }
        }

        /// <summary>
        /// FBX doesn't carry Blender's metallic/roughness/emission, and imported materials are read-only. So pull the
        /// materials out next to the model as real .mat assets and apply the values from Blender's Principled BSDF.
        /// </summary>
        static void ExtractAndTuneMaterials(string assetPath, string jsonFile)
        {
            if (!File.Exists(jsonFile)) return;
            var info = JObject.Parse(File.ReadAllText(jsonFile));
            var matDir = (Path.GetDirectoryName(assetPath) ?? "Assets").Replace('\\', '/') + "/Materials";
            EnsureFolder(matDir);

            var importer = AssetImporter.GetAtPath(assetPath) as ModelImporter;
            if (importer == null) return;
            var prefix = Path.GetFileNameWithoutExtension(assetPath) + "_";

            // Materials still embedded in the model get extracted (once); later re-imports reuse the extracted ones.
            foreach (var sub in AssetDatabase.LoadAllAssetsAtPath(assetPath))
            {
                if (!(sub is Material m)) continue;
                var target = AssetDatabase.GenerateUniqueAssetPath($"{matDir}/{prefix}{m.name}.mat");
                var err = AssetDatabase.ExtractAsset(m, target);
                if (!string.IsNullOrEmpty(err)) UnityEngine.Debug.LogWarning("[Conjinn] " + err);
            }
            AssetDatabase.WriteImportSettingsIfDirty(assetPath);
            AssetDatabase.ImportAsset(assetPath, ImportAssetOptions.ForceUpdate);

            foreach (var kv in importer.GetExternalObjectMap())
            {
                if (!(kv.Value is Material mat) || kv.Key.type != typeof(Material)) continue;
                if (!(info[kv.Key.name] is JObject p)) continue;
                float metallic = (float?)p["metallic"] ?? 0f, rough = (float?)p["roughness"] ?? 0.5f;
                if (mat.HasProperty("_Metallic")) mat.SetFloat("_Metallic", metallic);
                if (mat.HasProperty("_Smoothness")) mat.SetFloat("_Smoothness", 1f - rough);      // URP / HDRP
                if (mat.HasProperty("_Glossiness")) mat.SetFloat("_Glossiness", 1f - rough);      // Built-in Standard
                var e = p["emission"] as JArray; float strength = (float?)p["emission_strength"] ?? 0f;
                if (e != null && e.Count >= 3 && strength > 0f && mat.HasProperty("_EmissionColor"))
                {
                    mat.EnableKeyword("_EMISSION");
                    mat.globalIlluminationFlags = MaterialGlobalIlluminationFlags.BakedEmissive;
                    mat.SetColor("_EmissionColor", new Color((float)e[0], (float)e[1], (float)e[2]) * strength);
                }
                EditorUtility.SetDirty(mat);
            }
            AssetDatabase.SaveAssets();
        }

        static void EnsureFolder(string folder)
        {
            if (AssetDatabase.IsValidFolder(folder)) return;
            var parent = Path.GetDirectoryName(folder)?.Replace('\\', '/');
            if (!string.IsNullOrEmpty(parent)) EnsureFolder(parent);
            AssetDatabase.CreateFolder(parent, Path.GetFileName(folder));
        }

        static string Tail(string text, int lines)
        {
            var all = text.Replace("\r", "").Split('\n');
            var start = Math.Max(0, all.Length - lines);
            return string.Join("\n", all, start, all.Length - start).Trim();
        }
    }
}
