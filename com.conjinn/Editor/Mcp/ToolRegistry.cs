using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;

namespace Conjinn.Mcp
{
    internal sealed class ToolException : Exception
    {
        public ToolException(string message) : base(message) { }
    }

    internal sealed class Tool
    {
        public string Name;
        public string Description;
        public JObject Schema;
        /// <summary>Runs on a background thread; use MainThread.Run for Unity API calls.</summary>
        public Func<JObject, Task<string>> Handler;
    }

#if UNITY_6000_7_OR_NEWER
    // Editor state must survive entering Play mode, so opt out of Unity 6.7's automatic static reset.
    [Unity.Scripting.LifecycleManagement.NoAutoStaticsCleanup]
#endif
    internal static class ToolRegistry
    {
        static readonly Dictionary<string, Tool> Tools = new Dictionary<string, Tool>();

        /// <summary>Raised on the main thread whenever a tool runs, so the chat window can show it.</summary>
        public static event Action<string, JObject, string, bool> ToolCalled;

        static ToolRegistry()
        {
            UnityTools.Register(Add);
            Conjinn.Blender.BlenderTools.Register(Add);
        }

        static void Add(Tool tool) => Tools[tool.Name] = tool;

        /// <summary>Helper for tools whose whole body runs on the main thread.</summary>
        public static Tool Sync(string name, string description, JObject schema, Func<JObject, string> body) =>
            new Tool
            {
                Name = name, Description = description, Schema = schema,
                Handler = args => MainThread.Run(() => body(args)),
            };

        public static JArray ListTools()
        {
            var arr = new JArray();
            foreach (var t in Tools.Values)
                arr.Add(new JObject { ["name"] = t.Name, ["description"] = t.Description, ["inputSchema"] = t.Schema });
            return arr;
        }

        public static async Task<JObject> Call(string name, JObject args)
        {
            string text;
            bool isError = false;
            if (!Tools.TryGetValue(name ?? "", out var tool))
            {
                text = $"Unknown tool '{name}'.";
                isError = true;
            }
            else
            {
                try
                {
                    var task = tool.Handler(args);
                    var finished = await Task.WhenAny(task, Task.Delay(TimeSpan.FromMinutes(3)));
                    if (finished != task) throw new ToolException("Timed out waiting for the Unity Editor. Is it frozen or showing a dialog?");
                    text = await task;
                }
                catch (ToolException e) { text = e.Message; isError = true; }
                catch (Exception e) { text = $"{e.GetType().Name}: {e.Message}"; isError = true; }
            }

            var shownName = name; var shownArgs = args; var shownText = text; var shownError = isError;
            _ = MainThread.Run(() => { ToolCalled?.Invoke(shownName, shownArgs, shownText, shownError); return 0; });

            return new JObject
            {
                ["content"] = new JArray { new JObject { ["type"] = "text", ["text"] = text } },
                ["isError"] = isError,
            };
        }

        // ---- schema helpers ----
        public static JObject Obj(JObject properties, params string[] required) => new JObject
        {
            ["type"] = "object",
            ["properties"] = properties,
            ["required"] = new JArray(required),
            ["additionalProperties"] = false,
        };
        public static JObject Str(string description) => new JObject { ["type"] = "string", ["description"] = description };
        public static JObject Num(string description) => new JObject { ["type"] = "number", ["description"] = description };
        public static JObject Bool(string description) => new JObject { ["type"] = "boolean", ["description"] = description };
        public static JObject Vec3(string description) => new JObject
        {
            ["type"] = "array", ["items"] = new JObject { ["type"] = "number" },
            ["minItems"] = 3, ["maxItems"] = 3, ["description"] = description,
        };
        public static JObject Choice(string description, params string[] values) => new JObject
        {
            ["type"] = "string", ["enum"] = new JArray(values), ["description"] = description,
        };
    }
}
