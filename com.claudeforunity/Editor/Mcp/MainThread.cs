using System;
using System.Collections.Concurrent;
using System.Threading.Tasks;
using UnityEditor;

namespace ClaudeForUnity.Mcp
{
    /// <summary>
    /// Runs work on Unity's main thread. The MCP server receives requests on a
    /// background thread, but almost every Unity API must be called from the main thread.
    /// </summary>
    [InitializeOnLoad]
#if UNITY_6000_7_OR_NEWER
    // Editor state must survive entering Play mode, so opt out of Unity 6.7's automatic static reset.
    [Unity.Scripting.LifecycleManagement.NoAutoStaticsCleanup]
#endif
    internal static class MainThread
    {
        static readonly ConcurrentQueue<Action> Queue = new ConcurrentQueue<Action>();

        static MainThread()
        {
            EditorApplication.update += Drain;
        }

        public static Task<T> Run<T>(Func<T> work)
        {
            var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
            Queue.Enqueue(() =>
            {
                try { tcs.SetResult(work()); }
                catch (Exception e) { tcs.SetException(e); }
            });
            return tcs.Task;
        }

        static void Drain()
        {
            while (Queue.TryDequeue(out var action)) action();
        }
    }
}
