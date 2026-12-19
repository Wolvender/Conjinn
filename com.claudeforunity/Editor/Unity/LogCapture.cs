using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.Compilation;
using UnityEngine;

namespace ClaudeForUnity
{
    /// <summary>Keeps recent console messages and the latest compiler errors so Claude can read them.</summary>
    [InitializeOnLoad]
#if UNITY_6000_7_OR_NEWER
    // Editor state must survive entering Play mode, so opt out of Unity 6.7's automatic static reset.
    [Unity.Scripting.LifecycleManagement.NoAutoStaticsCleanup]
#endif
    internal static class LogCapture
    {
        const int MaxLogs = 200;
        static readonly LinkedList<string> Logs = new LinkedList<string>();
        static readonly object Lock = new object();
        static readonly List<string> CurrentCompileMessages = new List<string>();

        public static List<string> LastCompileErrors { get; private set; } = new List<string>();
        public static List<string> LastCompileWarnings { get; private set; } = new List<string>();
        public static double LastCompileStarted { get; private set; } = -1;
        public static double LastCompileFinished { get; private set; } = -1;

        static LogCapture()
        {
            Application.logMessageReceivedThreaded += OnLog;
            CompilationPipeline.compilationStarted += _ =>
            {
                LastCompileStarted = EditorApplication.timeSinceStartup;
                lock (Lock) CurrentCompileMessages.Clear();
            };
            CompilationPipeline.assemblyCompilationFinished += (_, messages) =>
            {
                lock (Lock)
                    foreach (var m in messages)
                        CurrentCompileMessages.Add((m.type == CompilerMessageType.Error ? "E|" : "W|") +
                                                   $"{m.file}({m.line},{m.column}): {m.message}");
            };
            CompilationPipeline.compilationFinished += _ =>
            {
                lock (Lock)
                {
                    LastCompileErrors = CurrentCompileMessages.Where(s => s.StartsWith("E|")).Select(s => s.Substring(2)).ToList();
                    LastCompileWarnings = CurrentCompileMessages.Where(s => s.StartsWith("W|")).Select(s => s.Substring(2)).ToList();
                }
                LastCompileFinished = EditorApplication.timeSinceStartup;
            };
        }

        static void OnLog(string condition, string stackTrace, LogType type)
        {
            if (condition.StartsWith("[ClaudeForUnity]")) return;
            var entry = $"[{type}] {condition}";
            if (type == LogType.Exception || type == LogType.Error)
                entry += "\n" + string.Join("\n", (stackTrace ?? "").Split('\n').Take(4));
            lock (Lock)
            {
                Logs.AddLast(entry);
                while (Logs.Count > MaxLogs) Logs.RemoveFirst();
            }
        }

        public static List<string> Recent(int count, bool errorsOnly)
        {
            lock (Lock)
            {
                IEnumerable<string> q = Logs;
                if (errorsOnly) q = q.Where(l => l.StartsWith("[Error]") || l.StartsWith("[Exception]") || l.StartsWith("[Assert]"));
                return q.Reverse().Take(count).Reverse().ToList();
            }
        }
    }
}
