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
