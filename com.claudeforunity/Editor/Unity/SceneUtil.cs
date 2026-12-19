using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace ClaudeForUnity
{
    internal static class SceneUtil
    {
        /// <summary>Finds a GameObject by hierarchy path like "Level/Enemies/Goblin", including inactive ones.</summary>
        public static GameObject FindByPath(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return null;
            path = path.Trim().Trim('/');
            var parts = path.Split('/');
            for (int s = 0; s < SceneManager.sceneCount; s++)
            {
                var scene = SceneManager.GetSceneAt(s);
                if (!scene.isLoaded) continue;
                foreach (var root in scene.GetRootGameObjects())
                {
                    if (root.name != parts[0]) continue;
                    if (parts.Length == 1) return root;
                    var t = root.transform.Find(string.Join("/", parts.Skip(1)));
                    if (t != null) return t.gameObject;
                }
            }
            return null;
        }

        public static GameObject Require(string path)
        {
            var go = FindByPath(path);
            if (go == null) throw new Mcp.ToolException($"No GameObject at path '{path}'. Use get_scene_hierarchy to see the exact paths.");
            return go;
        }

        public static string PathOf(Transform t)
        {
            var names = new List<string>();
            for (; t != null; t = t.parent) names.Add(t.name);
            names.Reverse();
            return string.Join("/", names);
        }

        public static Type FindComponentType(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return null;
            var candidates = TypeCache.GetTypesDerivedFrom<Component>()
                .Where(t => !t.IsAbstract && !t.IsGenericType &&
                            (string.Equals(t.FullName, name, StringComparison.OrdinalIgnoreCase) ||
                             string.Equals(t.Name, name, StringComparison.OrdinalIgnoreCase)))
                .ToList();
            // Prefer exact full name, then the user's own scripts (no namespace), then UnityEngine.
            return candidates.FirstOrDefault(t => t.FullName == name)
                   ?? candidates.FirstOrDefault(t => string.IsNullOrEmpty(t.Namespace))
                   ?? candidates.FirstOrDefault(t => t.Namespace == "UnityEngine")
                   ?? candidates.FirstOrDefault();
        }

        public static Vector3 ToVector3(JToken t, Vector3 fallback)
        {
            if (t is JArray a && a.Count >= 3) return new Vector3((float)a[0], (float)a[1], (float)a[2]);
            if (t is JObject o) return new Vector3((float?)o["x"] ?? 0, (float?)o["y"] ?? 0, (float?)o["z"] ?? 0);
            return fallback;
        }

        /// <summary>Accepts "#ff0000", "red", [1,0,0] or [1,0,0,1] (0-1 floats; values above 1 are read as 0-255).</summary>
        public static Color ToColor(JToken t)
        {
            if (t == null) throw new Mcp.ToolException("Missing color.");
            if (t.Type == JTokenType.String)
            {
                var s = ((string)t).Trim();
                if (ColorUtility.TryParseHtmlString(s, out var c)) return c;
                if (!s.StartsWith("#") && ColorUtility.TryParseHtmlString("#" + s, out c)) return c;
                throw new Mcp.ToolException($"Unrecognized color '{s}'. Use a hex code like #ff8800 or [r,g,b] floats from 0 to 1.");
            }
            if (t is JArray a && a.Count >= 3)
            {
                var v = a.Select(x => (float)x).ToArray();
                bool bytes = v.Any(x => x > 1f);
                float k = bytes ? 1f / 255f : 1f;
                return new Color(v[0] * k, v[1] * k, v[2] * k, v.Length > 3 ? v[3] * k : 1f);
            }
            if (t is JObject o)
                return new Color((float?)o["r"] ?? 0, (float?)o["g"] ?? 0, (float?)o["b"] ?? 0, (float?)o["a"] ?? 1);
            throw new Mcp.ToolException("Unrecognized color format.");
        }

        public static string Fmt(Vector3 v) =>
            string.Format(CultureInfo.InvariantCulture, "({0:0.###}, {1:0.###}, {2:0.###})", v.x, v.y, v.z);

        public static void Reveal(GameObject go)
        {
            Selection.activeGameObject = go;
            EditorGUIUtility.PingObject(go);
        }
    }
}
