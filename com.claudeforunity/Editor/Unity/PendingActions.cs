using System;
using System.Collections.Generic;
using Newtonsoft.Json;
using UnityEditor;

namespace ClaudeForUnity
{
    /// <summary>
    /// A script Claude just wrote can't be attached until Unity reloads its assemblies, and
    /// reloading is held off while Claude is working. So "attach PlayerController to Player"
    /// is queued here, survives the reload (SessionState), and runs right after it.
    /// </summary>
    [InitializeOnLoad]
#if UNITY_6000_7_OR_NEWER
    // Editor state must survive entering Play mode, so opt out of Unity 6.7's automatic static reset.
    [Unity.Scripting.LifecycleManagement.NoAutoStaticsCleanup]
#endif
    internal static class PendingActions
    {
        const string QueueKey = "ClaudeForUnity.PendingAttach";
        const string ReportKey = "ClaudeForUnity.PendingReport";

        [Serializable]
        class Attach { public string objectPath; public string typeName; }

        /// <summary>Messages describing what happened after the last reload; the chat shows and clears them.</summary>
        public static event Action<List<string>> Applied;

        static PendingActions()
        {
            EditorApplication.delayCall += ApplyQueued;
        }

        public static void QueueAttach(string objectPath, string typeName)
        {
            var list = Load<List<Attach>>(QueueKey) ?? new List<Attach>();
            list.Add(new Attach { objectPath = objectPath, typeName = typeName });
            SessionState.SetString(QueueKey, JsonConvert.SerializeObject(list));
        }

        public static bool HasQueued => (Load<List<Attach>>(QueueKey)?.Count ?? 0) > 0;

        public static List<string> TakeReport()
        {
            var r = Load<List<string>>(ReportKey) ?? new List<string>();
            SessionState.EraseString(ReportKey);
            return r;
        }

        static void ApplyQueued()
        {
            if (EditorApplication.isCompiling || EditorApplication.isUpdating)
            {
                EditorApplication.delayCall += ApplyQueued;
                return;
            }
            var list = Load<List<Attach>>(QueueKey);
            if (list == null || list.Count == 0) return;
            SessionState.EraseString(QueueKey);

            var report = Load<List<string>>(ReportKey) ?? new List<string>();
            foreach (var a in list)
            {
                try
                {
                    var go = SceneUtil.FindByPath(a.objectPath);
                    var type = SceneUtil.FindComponentType(a.typeName);
                    if (go == null) report.Add($"Could not attach {a.typeName}: no GameObject at '{a.objectPath}'.");
                    else if (type == null) report.Add($"Could not attach {a.typeName} to {a.objectPath}: the script did not compile or has no MonoBehaviour named {a.typeName}.");
                    else if (go.GetComponent(type) != null) report.Add($"{a.objectPath} already has {type.Name}.");
                    else
                    {
                        Undo.AddComponent(go, type);
                        report.Add($"Attached {type.Name} to {a.objectPath}.");
                    }
                }
                catch (Exception e) { report.Add($"Could not attach {a.typeName} to {a.objectPath}: {e.Message}"); }
            }
            SessionState.SetString(ReportKey, JsonConvert.SerializeObject(report));
            Applied?.Invoke(report);
        }

        static T Load<T>(string key) where T : class
        {
            var s = SessionState.GetString(key, "");
            return string.IsNullOrEmpty(s) ? null : JsonConvert.DeserializeObject<T>(s);
        }
    }
}
