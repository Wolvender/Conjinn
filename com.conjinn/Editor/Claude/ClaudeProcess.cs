using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using Conjinn.Mcp;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;
using Debug = UnityEngine.Debug;

namespace Conjinn.Claude
{
    /// <summary>
    /// Runs one turn of the user's own Claude Code CLI ("claude -p") with streaming JSON output,
    /// connected to the Unity MCP bridge. Claude Code handles sign-in: no API key passes through here.
    /// All events are raised on the main thread.
    /// </summary>
    internal sealed class ClaudeProcess
    {
        public const string PathPrefKey = "Conjinn.ClaudePath";
        public const string ModelPrefKey = "Conjinn.Model";
        public const string EffortPrefKey = "Conjinn.Effort";

        public event Action<string> SessionStarted;          // session id
        public event Action<string> AssistantText;
        public event Action<string, JObject> BuiltinToolUsed;  // non-Unity tools such as Read or Grep
        public event Action<bool, string> Finished;          // success, error message (null on success)

        Process _process;
        volatile bool _cancelled;
        readonly StringBuilder _stderr = new StringBuilder();
        string _resultError;
        bool _gotResult;

        public bool IsRunning => _process != null;

        public void Start(string prompt, string resumeSessionId)
        {
            if (IsRunning) throw new InvalidOperationException("A turn is already running.");
            McpServer.EnsureRunning();

            var exe = FindClaude();
            var customPath = EditorPrefs.GetString(PathPrefKey, "").Trim().Trim('"');
            if (exe == null && !string.IsNullOrEmpty(customPath))
            {
                Finished?.Invoke(false, $"The Claude Code path in Conjinn settings doesn't exist: {customPath}. Fix it or clear it to search automatically.");
                return;
            }
            if (exe == null)
            {
                Finished?.Invoke(false,
                    "Couldn't find Claude Code. Install it from https://code.claude.com/docs, sign in once by running `claude` in a terminal, " +
                    "then press Send again. If it's installed somewhere unusual, set its path in Conjinn settings.");
                return;
            }

            var dir = Path.GetFullPath(Path.Combine(Application.dataPath, "..", "Library", "Conjinn"));
            Directory.CreateDirectory(dir);
            var mcpConfig = Path.Combine(dir, "mcp.json");
            File.WriteAllText(mcpConfig, new JObject
            {
                ["mcpServers"] = new JObject { ["unity"] = new JObject { ["type"] = "http", ["url"] = McpServer.Url } },
            }.ToString());
            var systemPromptFile = Path.Combine(dir, "system-prompt.md");
            File.WriteAllText(systemPromptFile, SystemPrompt.Build());

            var args = new List<string>
            {
                "-p", "--output-format", "stream-json", "--verbose",
                "--strict-mcp-config", "--mcp-config", mcpConfig,
                "--append-system-prompt-file", systemPromptFile,
                // Built-in tools are read-only; every change to the project goes through Unity tools (with Undo).
                "--tools", "Read,Glob,Grep",
                "--allowedTools", "mcp__unity",
            };
            if (!string.IsNullOrEmpty(resumeSessionId)) { args.Add("--resume"); args.Add(resumeSessionId); }
            var model = EditorPrefs.GetString(ModelPrefKey, "");
            if (!string.IsNullOrEmpty(model)) { args.Add("--model"); args.Add(model); }
            var effort = EditorPrefs.GetString(EffortPrefKey, "");
            if (!string.IsNullOrEmpty(effort)) { args.Add("--effort"); args.Add(effort); }

            var psi = BuildStartInfo(exe, args);
            psi.WorkingDirectory = Path.GetFullPath(Path.Combine(Application.dataPath, ".."));
            psi.UseShellExecute = false;
            psi.CreateNoWindow = true;
            psi.RedirectStandardInput = true;
            psi.RedirectStandardOutput = true;
            psi.RedirectStandardError = true;
            psi.StandardOutputEncoding = Encoding.UTF8;
            psi.StandardErrorEncoding = Encoding.UTF8;

            _cancelled = false;
            _gotResult = false;
            _resultError = null;
            _stderr.Clear();

            try { _process = Process.Start(psi); }
            catch (Exception e)
            {
                _process = null;
                Finished?.Invoke(false, $"Couldn't start Claude Code ({exe}): {e.Message}");
                return;
            }

            var proc = _process;
            // The prompt goes in through stdin, so no quoting issues with what the user typed.
            try
            {
                var bytes = new UTF8Encoding(false).GetBytes(prompt);
                proc.StandardInput.BaseStream.Write(bytes, 0, bytes.Length);
                proc.StandardInput.Close();
            }
            catch (Exception e)
            {
                _process = null;
                try { proc.Kill(); } catch { }
                Finished?.Invoke(false, $"Claude Code closed right after starting ({e.Message}). Run `claude` in a terminal to check it works and is signed in.");
                return;
            }

            new Thread(() => ReadStderr(proc)) { IsBackground = true, Name = "Conjinn stderr" }.Start();
            new Thread(() => ReadStdout(proc)) { IsBackground = true, Name = "Conjinn stdout" }.Start();
        }

        public void Cancel()
        {
            var p = _process;
            if (p == null) return;
            _cancelled = true;
            KillTree(p);
            Conjinn.Blender.BlenderTools.CancelRunning();
        }

        void ReadStdout(Process proc)
        {
            try
            {
                string line;
                while ((line = proc.StandardOutput.ReadLine()) != null)
                {
                    if (string.IsNullOrWhiteSpace(line)) continue;
                    JObject ev;
                    try { ev = JObject.Parse(line); } catch { continue; }
                    var captured = ev;
                    _ = MainThread.Run(() => { HandleEvent(captured); return 0; });
                }
                proc.WaitForExit();
            }
            catch (Exception e) { lock (_stderr) _stderr.AppendLine(e.Message); }

            int exit = -1;
            try { exit = proc.ExitCode; } catch { }
            _ = MainThread.Run(() => { OnExit(exit); return 0; });
        }

        void ReadStderr(Process proc)
        {
            try
            {
                string line;
                while ((line = proc.StandardError.ReadLine()) != null)
                    lock (_stderr) _stderr.AppendLine(line);
            }
            catch { }
        }

        void HandleEvent(JObject ev)
        {
            var type = (string)ev["type"];
            switch (type)
            {
                case "system" when (string)ev["subtype"] == "init":
                    var sid = (string)ev["session_id"];
                    if (!string.IsNullOrEmpty(sid)) SessionStarted?.Invoke(sid);
                    var unity = (ev["mcp_servers"] as JArray)?.FirstOrDefault(s => (string)s["name"] == "unity");
                    if (unity != null && (string)unity["status"] != "connected")
                        Debug.LogWarning($"[Conjinn] Claude Code could not connect to the Unity bridge (status: {unity["status"]}).");
                    break;

                case "assistant":
                    foreach (var block in ev["message"]?["content"] as JArray ?? new JArray())
                    {
                        var bt = (string)block["type"];
                        if (bt == "text")
                        {
                            var text = (string)block["text"];
                            if (!string.IsNullOrWhiteSpace(text)) AssistantText?.Invoke(text);
                        }
                        else if (bt == "tool_use")
                        {
                            var name = (string)block["name"] ?? "";
                            // Unity tools are reported by the bridge itself (with their results); ToolSearch is plumbing.
                            if (!name.StartsWith("mcp__unity__") && name != "ToolSearch")
                                BuiltinToolUsed?.Invoke(name, block["input"] as JObject ?? new JObject());
                        }
                    }
                    break;

                case "result":
                    _gotResult = true;
                    var sid2 = (string)ev["session_id"];
                    if (!string.IsNullOrEmpty(sid2)) SessionStarted?.Invoke(sid2);
                    if ((bool?)ev["is_error"] == true)
                        _resultError = (string)ev["result"] ?? (string)ev["subtype"] ?? "Claude Code reported an error.";
                    break;
            }
        }

        void OnExit(int exitCode)
        {
            _process = null;
            string err;
            lock (_stderr) err = _stderr.ToString().Trim();

            if (_cancelled) { Finished?.Invoke(false, "Stopped."); return; }
            if (_resultError != null) { Finished?.Invoke(false, WithSignInHint(_resultError)); return; }
            if (!_gotResult || exitCode != 0)
            {
                var msg = string.IsNullOrEmpty(err) ? $"Claude Code exited with code {exitCode}." : err;
                Finished?.Invoke(false, WithSignInHint(msg));
                return;
            }
            Finished?.Invoke(true, null);
        }

        static string WithSignInHint(string msg)
        {
            foreach (var key in new[] { "log in", "login", "logged in", "authenticat", "invalid api key", "401" })
                if (msg.IndexOf(key, StringComparison.OrdinalIgnoreCase) >= 0)
                    return msg + "\n\nOpen a terminal, run `claude`, and sign in with your Claude account. Then try again.";
            return msg;
        }

        // ---------------- finding and launching the CLI ----------------

        static bool IsWindows => Application.platform == RuntimePlatform.WindowsEditor;

        public static string FindClaude()
        {
            var custom = EditorPrefs.GetString(PathPrefKey, "").Trim().Trim('"');
            if (!string.IsNullOrEmpty(custom)) return File.Exists(custom) ? custom : null;

            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            var dirs = (Environment.GetEnvironmentVariable("PATH") ?? "")
                .Split(Path.PathSeparator).Where(d => !string.IsNullOrWhiteSpace(d)).ToList();
            if (IsWindows)
            {
                dirs.Add(Path.Combine(home, ".local", "bin"));
                dirs.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "npm"));
                foreach (var d in dirs)
                foreach (var name in new[] { "claude.exe", "claude.cmd" })
                {
                    var p = Path.Combine(d.Trim('"'), name);
                    if (File.Exists(p)) return p;
                }
            }
            else
            {
                // Unity launched from the Dock/desktop often has a minimal PATH, so check common install spots too.
                dirs.AddRange(new[]
                {
                    Path.Combine(home, ".local", "bin"), Path.Combine(home, ".claude", "local"),
                    "/opt/homebrew/bin", "/usr/local/bin", Path.Combine(home, ".npm-global", "bin"), "/usr/bin",
                });
                foreach (var d in dirs)
                {
                    var p = Path.Combine(d, "claude");
                    if (File.Exists(p)) return p;
                }
            }
            return null;
        }

        static ProcessStartInfo BuildStartInfo(string exe, List<string> args)
        {
            if (IsWindows && exe.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase))
            {
                // npm installs a .cmd shim, which must run through cmd.exe. With /s, cmd strips the outer
                // quotes and runs the rest exactly as written.
                var line = Quote(exe) + " " + string.Join(" ", args.Select(Quote));
                return new ProcessStartInfo("cmd.exe", "/d /s /c \"" + line + "\"");
            }
            return new ProcessStartInfo(exe, string.Join(" ", args.Select(Quote)));
        }

        static string Quote(string a)
        {
            if (a.Length > 0 && a.IndexOfAny(new[] { ' ', '\t', '"', '&', '|', '<', '>', '^', '(', ')' }) < 0) return a;
            return "\"" + a.Replace("\"", "\\\"") + "\"";
        }

        static void KillTree(Process p)
        {
            try
            {
                if (IsWindows)
                {
                    // Process.Kill only ends cmd.exe, not the node/claude process under it.
                    using (var k = Process.Start(new ProcessStartInfo("taskkill", $"/T /F /PID {p.Id}")
                           { CreateNoWindow = true, UseShellExecute = false }))
                        k?.WaitForExit(5000);
                }
                else p.Kill();
            }
            catch (Exception e) { Debug.LogWarning($"[Conjinn] Could not stop Claude Code: {e.Message}"); }
        }
    }
}
