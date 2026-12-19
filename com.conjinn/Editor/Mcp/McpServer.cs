using System;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;

namespace Conjinn.Mcp
{
    /// <summary>
    /// A minimal MCP server (Streamable HTTP transport, JSON responses only) hosted inside
    /// the Unity Editor. Claude Code connects to it and calls the tools in <see cref="ToolRegistry"/>.
    /// Listens on 127.0.0.1 only, and the URL contains a random secret so other programs
    /// (or web pages making requests to localhost) cannot drive the editor.
    /// </summary>
#if UNITY_6000_7_OR_NEWER
    // Editor state must survive entering Play mode, so opt out of Unity 6.7's automatic static reset.
    [Unity.Scripting.LifecycleManagement.NoAutoStaticsCleanup]
#endif
    internal static class McpServer
    {
        const int DefaultPort = 47801;
        const string TokenKey = "Conjinn.McpToken";

        static TcpListener _listener;
        static CancellationTokenSource _cts;

        public static int Port { get; private set; }
        public static string Url => $"http://127.0.0.1:{Port}/mcp/{Token}";
        public static bool IsRunning => _listener != null;

        static string Token
        {
            get
            {
                var t = SessionState.GetString(TokenKey, "");
                if (string.IsNullOrEmpty(t))
                {
                    t = Guid.NewGuid().ToString("N");
                    SessionState.SetString(TokenKey, t);
                }
                return t;
            }
        }

        [InitializeOnLoadMethod]
        static void HookLifecycle()
        {
            AssemblyReloadEvents.beforeAssemblyReload += Stop;
            EditorApplication.quitting += Stop;
        }

        public static void EnsureRunning()
        {
            if (IsRunning) return;
            _ = Token; // create on main thread (SessionState is main-thread only)
            for (int port = DefaultPort; port < DefaultPort + 20; port++)
            {
                try
                {
                    var l = new TcpListener(IPAddress.Loopback, port);
                    l.Start();
                    _listener = l;
                    Port = port;
                    break;
                }
                catch (SocketException) { /* port taken, try the next one */ }
            }
            if (_listener == null) throw new Exception("Conjinn: no free port found for the MCP bridge.");

            _cts = new CancellationTokenSource();
            var token = Token;
            var ct = _cts.Token;
            var listener = _listener;
            Task.Run(() => AcceptLoop(listener, token, ct));
        }

        public static void Stop()
        {
            try { _cts?.Cancel(); } catch { }
            try { _listener?.Stop(); } catch { }
            _listener = null;
            _cts = null;
        }

        static async Task AcceptLoop(TcpListener listener, string token, CancellationToken ct)
        {
            while (!ct.IsCancellationRequested)
            {
                TcpClient client;
                try { client = await listener.AcceptTcpClientAsync(); }
                catch { break; } // listener stopped
                _ = Task.Run(() => HandleClient(client, token));
            }
        }

        static async Task HandleClient(TcpClient client, string token)
        {
            using (client)
            {
                try
                {
                    var stream = client.GetStream();
                    var (method, path, headers, body) = await ReadRequest(stream);

                    if (path != $"/mcp/{token}") { await Respond(stream, 404, null); return; }
                    if (headers.IndexOf("\norigin:", StringComparison.OrdinalIgnoreCase) >= 0)
                    { await Respond(stream, 403, null); return; } // browsers send Origin; Claude Code does not
                    if (method != "POST") { await Respond(stream, 405, null); return; }

                    var msg = JToken.Parse(body);
                    JToken reply;
                    if (msg is JArray batch)
                    {
                        var arr = new JArray();
                        foreach (var m in batch)
                        {
                            var r = await Dispatch((JObject)m);
                            if (r != null) arr.Add(r);
                        }
                        reply = arr.Count > 0 ? arr : null;
                    }
                    else reply = await Dispatch((JObject)msg);

                    if (reply == null) await Respond(stream, 202, null);
                    else await Respond(stream, 200, reply.ToString(Formatting.None));
                }
                catch (Exception e) when (e is IOException || e is SocketException || e is ObjectDisposedException)
                {
                    // Claude Code closed the connection (normal at the end of a turn, or when it
                    // drops a stream it doesn't need). Nothing went wrong; don't alarm the user.
                }
                catch (Exception e)
                {
                    Debug.LogWarning($"[Conjinn] MCP request failed: {e.Message}");
                }
            }
        }

        static async Task<JObject> Dispatch(JObject msg)
        {
            var id = msg["id"];
            var method = (string)msg["method"];
            var p = msg["params"] as JObject;
            if (id == null) return null; // notification

            try
            {
                switch (method)
                {
                    case "initialize":
                        return Result(id, new JObject
                        {
                            ["protocolVersion"] = (string)p?["protocolVersion"] ?? "2025-06-18",
                            ["capabilities"] = new JObject { ["tools"] = new JObject() },
                            ["serverInfo"] = new JObject { ["name"] = "unity", ["version"] = "0.1.0" },
                            ["instructions"] = "Tools that read and change the open Unity Editor scene and project.",
                        });
                    case "ping":
                        return Result(id, new JObject());
                    case "tools/list":
                        return Result(id, new JObject { ["tools"] = ToolRegistry.ListTools() });
                    case "tools/call":
                    {
                        var name = (string)p?["name"];
                        var args = p?["arguments"] as JObject ?? new JObject();
                        var result = await ToolRegistry.Call(name, args);
                        return Result(id, result);
                    }
                    default:
                        // Includes "server/discover": answering "not found" makes Claude Code
                        // fall back to the classic initialize handshake (verified against 2.1.353).
                        return Error(id, -32601, $"Method not found: {method}");
                }
            }
            catch (Exception e)
            {
                return Error(id, -32603, e.Message);
            }
        }

        static JObject Result(JToken id, JObject result) =>
            new JObject { ["jsonrpc"] = "2.0", ["id"] = id, ["result"] = result };

        static JObject Error(JToken id, int code, string message) =>
            new JObject { ["jsonrpc"] = "2.0", ["id"] = id, ["error"] = new JObject { ["code"] = code, ["message"] = message } };

        // ---- tiny HTTP/1.1 handling (one request per connection) ----

        static async Task<(string method, string path, string headers, string body)> ReadRequest(NetworkStream stream)
        {
            var buffer = new MemoryStream();
            var chunk = new byte[8192];
            int headerEnd = -1;
            while (headerEnd < 0)
            {
                int n = await stream.ReadAsync(chunk, 0, chunk.Length);
                if (n == 0) throw new IOException("connection closed before headers");
                buffer.Write(chunk, 0, n);
                headerEnd = IndexOf(buffer.GetBuffer(), (int)buffer.Length, "\r\n\r\n");
                if (buffer.Length > 1 << 20) throw new IOException("headers too large");
            }

            var all = buffer.ToArray();
            var headerText = Encoding.ASCII.GetString(all, 0, headerEnd);
            var lines = headerText.Split(new[] { "\r\n" }, StringSplitOptions.None);
            var requestLine = lines[0].Split(' ');

            int contentLength = 0;
            foreach (var line in lines)
                if (line.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase))
                    int.TryParse(line.Substring(15).Trim(), out contentLength);
            if (contentLength > 32 << 20) throw new IOException("body too large");

            var body = new MemoryStream();
            body.Write(all, headerEnd + 4, all.Length - headerEnd - 4);
            while (body.Length < contentLength)
            {
                int n = await stream.ReadAsync(chunk, 0, chunk.Length);
                if (n == 0) break;
                body.Write(chunk, 0, n);
            }

            return (requestLine[0], requestLine.Length > 1 ? requestLine[1] : "/", "\n" + headerText,
                Encoding.UTF8.GetString(body.ToArray(), 0, Math.Min((int)body.Length, contentLength)));
        }

        static async Task Respond(NetworkStream stream, int status, string json)
        {
            var bodyBytes = json == null ? Array.Empty<byte>() : Encoding.UTF8.GetBytes(json);
            var reason = status == 200 ? "OK" : status == 202 ? "Accepted" : status == 403 ? "Forbidden"
                : status == 404 ? "Not Found" : status == 405 ? "Method Not Allowed" : "Error";
            var head = $"HTTP/1.1 {status} {reason}\r\nContent-Length: {bodyBytes.Length}\r\nConnection: close\r\n" +
                       (json != null ? "Content-Type: application/json\r\n" : "") + "\r\n";
            var headBytes = Encoding.ASCII.GetBytes(head);
            await stream.WriteAsync(headBytes, 0, headBytes.Length);
            if (bodyBytes.Length > 0) await stream.WriteAsync(bodyBytes, 0, bodyBytes.Length);
            await stream.FlushAsync();
        }

        static int IndexOf(byte[] data, int length, string pattern)
        {
            var p = Encoding.ASCII.GetBytes(pattern);
            for (int i = 0; i <= length - p.Length; i++)
            {
                int j = 0;
                while (j < p.Length && data[i + j] == p[j]) j++;
                if (j == p.Length) return i;
            }
            return -1;
        }
    }
}
