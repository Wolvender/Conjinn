using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Conjinn.Claude;
using Conjinn.Mcp;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;

namespace Conjinn.UI
{
    public sealed class ConjinnWindow : EditorWindow
    {
        enum Kind { User, Assistant, Tool, ToolError, Info, Error }

        [Serializable]
        class Entry
        {
            public Kind kind;
            public string text;
        }

        // Serialized fields survive script reloads, so the conversation stays visible.
        [SerializeField] List<Entry> _entries = new List<Entry>();
        [SerializeField] string _input = "";
        [SerializeField] string _sessionId;
        [SerializeField] string _noteForNextTurn;
        [SerializeField] bool _showSettings;
        [SerializeField] Vector2 _scroll;

        ClaudeProcess _claude;
        int _undoGroup = -1;
        bool _reloadLocked;
        bool _scrollToBottom;
        // Not serialized: Unity would keep old styles across a reload and InitStyles would skip any newly added one.
        [NonSerialized] GUIStyle _bubble, _inputStyle, _toolStyle, _infoStyle, _header, _headerRight, _workingStyle;

        static readonly string[] Efforts = { "", "low", "medium", "high", "xhigh", "max" };

        [MenuItem("Window/Conjinn/Chat %#k")]
        public static void Open()
        {
            var w = GetWindow<ConjinnWindow>();
            w.titleContent = new GUIContent("Conjinn");
            w.minSize = new Vector2(320, 300);
            w.Show();
        }

        // Also under Tools, for people who look there first instead of using the shortcut.
        [MenuItem("Tools/Conjinn/Open Chat", priority = 0)]
        static void OpenFromTools() => Open();

        bool Busy => _claude != null && _claude.IsRunning;

        void OnEnable()
        {
            ToolRegistry.ToolCalled += OnToolCalled;
            EditorApplication.update += PollPending;
            UpdateChecker.CheckIfDue();
        }

        void OnDisable()
        {
            ToolRegistry.ToolCalled -= OnToolCalled;
            EditorApplication.update -= PollPending;
            if (Busy) _claude.Cancel();
            EndTurn();
        }

        // ---------------- turn lifecycle ----------------

        const string NotesRequest =
            "[Conjinn] The user pressed 'Create project notes'. Look through the project (scripts, scenes, folders) first. " +
            "Then ask them a few short questions about what the game is and the art style they want, and stop to wait for the answers. " +
            "After they answer, call save_project_notes with short notes covering: what the game is, art style, " +
            "how the project is organised, and what is already built. Only write what you checked or they told you.";

        void Send()
        {
            var text = _input.Trim();
            if (text.Length == 0 || Busy) return;
            _input = "";
            Send(text, text);
        }

        /// <summary>Shows <paramref name="text"/> in the chat and sends <paramref name="request"/> to Claude.</summary>
        void Send(string text, string request)
        {
            if (Busy) return;
            if (EditorApplication.isPlaying)
                Add(Kind.Info, "Note: you're in Play mode, so changes will be lost when you stop playing.");

            GUI.FocusControl(null);
            Add(Kind.User, text);

            var prompt = request;
            if (!string.IsNullOrEmpty(_noteForNextTurn))
            {
                prompt = $"[Conjinn] {_noteForNextTurn}\n\n{request}";
                _noteForNextTurn = null;
            }

            // One undo group per turn: Ctrl+Z reverts everything Claude did for this message.
            Undo.IncrementCurrentGroup();
            _undoGroup = Undo.GetCurrentGroup();
            Undo.SetCurrentGroupName("Claude: " + (text.Length > 40 ? text.Substring(0, 40) + "…" : text));

            // Hold off script reloads while Claude works; a reload would cut the connection mid-turn.
            if (!_reloadLocked) { EditorApplication.LockReloadAssemblies(); _reloadLocked = true; }

            _claude = new ClaudeProcess();
            _claude.SessionStarted += id => _sessionId = id;
            _claude.AssistantText += t => Add(Kind.Assistant, t);
            _claude.BuiltinToolUsed += (name, input) => Add(Kind.Tool, $"{name} {Describe(input)}");
            _claude.Finished += OnFinished;
            _claude.Start(prompt, _sessionId);
        }

        void OnFinished(bool success, string error)
        {
            if (!success && !string.IsNullOrEmpty(error))
            {
                // A session that no longer exists (e.g. deleted) shouldn't block every future message.
                if (error.IndexOf("No conversation found", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    _sessionId = null;
                    error += "\nStarted a new conversation; please send your message again.";
                }
                Add(error == "Stopped." ? Kind.Info : Kind.Error, error);
            }
            EndTurn();
        }

        void EndTurn()
        {
            if (_undoGroup >= 0)
            {
                Undo.CollapseUndoOperations(_undoGroup);
                _undoGroup = -1;
            }
            if (_reloadLocked)
            {
                _reloadLocked = false;
                EditorApplication.UnlockReloadAssemblies();
                // Picks up scripts Claude wrote; triggers the reload that lets queued components attach.
                AssetDatabase.Refresh();
            }
            Repaint();
        }

        void NewChat()
        {
            if (Busy) return;
            _entries.Clear();
            _sessionId = null;
            _noteForNextTurn = null;
        }

        // ---------------- events ----------------

        void OnToolCalled(string name, JObject args, string result, bool isError)
        {
            Add(isError ? Kind.ToolError : Kind.Tool, result);
        }

        void PollPending()
        {
            var report = PendingActions.TakeReport();
            if (report.Count == 0) return;
            foreach (var r in report) Add(Kind.Info, r);
            _noteForNextTurn = "After your last turn, Unity reloaded scripts: " + string.Join(" ", report);
        }

        void Add(Kind kind, string text)
        {
            _entries.Add(new Entry { kind = kind, text = text });
            _scrollToBottom = true;
            Repaint();
        }

        static string Describe(JObject input)
        {
            var v = input["file_path"] ?? input["pattern"] ?? input["path"];
            return v != null ? v.ToString() : "";
        }

        // ---------------- drawing ----------------

        void InitStyles()
        {
            if (_bubble != null) return;
            _bubble = new GUIStyle(EditorStyles.label) { wordWrap = true, richText = true, padding = new RectOffset(8, 8, 6, 6) };
            _inputStyle = new GUIStyle(EditorStyles.textArea) { wordWrap = true };
            _toolStyle = new GUIStyle(EditorStyles.miniLabel) { wordWrap = true, richText = false, padding = new RectOffset(18, 8, 1, 1) };
            _infoStyle = new GUIStyle(EditorStyles.miniLabel) { wordWrap = true, fontStyle = FontStyle.Italic, padding = new RectOffset(8, 8, 2, 2) };
            _header = new GUIStyle(EditorStyles.miniBoldLabel) { padding = new RectOffset(8, 8, 6, 0) };
            _headerRight = new GUIStyle(_header) { alignment = TextAnchor.UpperRight };
            _workingStyle = new GUIStyle(EditorStyles.boldLabel) { alignment = TextAnchor.MiddleCenter, fontSize = 13 };
        }

        void OnGUI()
        {
            InitStyles();
            HandleEnterKey();
            DrawToolbar();
            if (_showSettings) DrawSettings();
            DrawUpdateBanner();
            if (ClaudePath == null) { DrawSetup(); return; }
            DrawMessages();
            DrawWorkingBanner();
            DrawInput();
        }

        // ---------------- first-run setup ----------------

        const string SetupGuideUrl = "https://code.claude.com/docs/en/setup";
        string _claudePath;
        bool _claudeChecked;
        string _blenderPath;
        bool _blenderChecked;

        /// <summary>Cached: checking the disk on every repaint is wasteful. "Check again" refreshes it.</summary>
        string ClaudePath
        {
            get
            {
                if (!_claudeChecked) { _claudePath = ClaudeProcess.FindClaude(); _claudeChecked = true; }
                return _claudePath;
            }
        }

        void DrawSetup()
        {
            bool windows = Application.platform == RuntimePlatform.WindowsEditor;
            // Official installer commands from code.claude.com/docs/en/setup (verified 2026-12-19).
            string command = windows
                ? "irm https://claude.ai/install.ps1 | iex"
                : "curl -fsSL https://claude.ai/install.sh | bash";

            GUILayout.Space(8);
            GUILayout.Label("Welcome to Conjinn! One-time setup", EditorStyles.boldLabel);
            EditorGUILayout.HelpBox(
                "Conjinn uses Claude Code, Anthropic's free command-line app, with your own Claude account. " +
                "It isn't installed on this computer yet. Setup takes about two minutes.", MessageType.Info);

            GUILayout.Label($"1. Open {(windows ? "PowerShell (press Start, type PowerShell)" : "Terminal")} and run:", _bubble);
            using (new EditorGUILayout.HorizontalScope())
            {
                EditorGUILayout.SelectableLabel(command, EditorStyles.textField, GUILayout.Height(EditorGUIUtility.singleLineHeight + 4));
                if (GUILayout.Button("Copy", GUILayout.Width(60))) EditorGUIUtility.systemCopyBuffer = command;
            }
            GUILayout.Label("2. When it finishes, type  claude  and press Enter, then sign in with your Claude account in the browser.", _bubble);
            GUILayout.Label("3. Come back here and press Check again.", _bubble);

            GUILayout.Space(6);
            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Button("Check again", GUILayout.Height(28))) _claudeChecked = false;
                if (GUILayout.Button("Open the official install guide", GUILayout.Height(28))) Application.OpenURL(SetupGuideUrl);
            }
            GUILayout.Label("Already installed somewhere unusual? Open Settings above and set the Claude Code path.", EditorStyles.centeredGreyMiniLabel);
        }

        void DrawToolbar()
        {
            using (new EditorGUILayout.HorizontalScope(EditorStyles.toolbar))
            {
                using (new EditorGUI.DisabledScope(Busy))
                    if (GUILayout.Button("New chat", EditorStyles.toolbarButton, GUILayout.Width(70))) NewChat();
                GUILayout.FlexibleSpace();
                _showSettings = GUILayout.Toggle(_showSettings, "Settings", EditorStyles.toolbarButton, GUILayout.Width(65));
            }
        }

        void DrawSettings()
        {
            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                DrawModelPicker();

                var effort = EditorPrefs.GetString(ClaudeProcess.EffortPrefKey, "");
                int idx = Mathf.Max(0, Array.IndexOf(Efforts, effort));
                int newIdx = EditorGUILayout.Popup(new GUIContent("Effort", "How hard Claude thinks. Blank uses the default."), idx,
                    Efforts.Select(e => e == "" ? "(default)" : e).ToArray());
                if (newIdx != idx) EditorPrefs.SetString(ClaudeProcess.EffortPrefKey, Efforts[newIdx]);

                var path = EditorPrefs.GetString(ClaudeProcess.PathPrefKey, "");
                var newPath = EditorGUILayout.TextField(new GUIContent("Claude Code path", "Leave blank to find it automatically."), path);
                if (newPath != path) { EditorPrefs.SetString(ClaudeProcess.PathPrefKey, newPath.Trim()); _claudeChecked = false; }
                var bpath = EditorPrefs.GetString(Conjinn.Blender.BlenderLocator.PathPrefKey, "");
                var newBPath = EditorGUILayout.TextField(new GUIContent("Blender path", "Leave blank to find it automatically (also in Steam libraries)."), bpath);
                if (newBPath != bpath) { EditorPrefs.SetString(Conjinn.Blender.BlenderLocator.PathPrefKey, newBPath.Trim()); _blenderChecked = false; }
                if (!_blenderChecked) { _blenderPath = Conjinn.Blender.BlenderLocator.Find(); _blenderChecked = true; }
                using (new EditorGUILayout.HorizontalScope())
                {
                    EditorGUILayout.LabelField(_blenderPath != null ? $"Blender: {_blenderPath}" : "Blender not found (optional, for 3D models later)", EditorStyles.miniLabel);
                    if (GUILayout.Button("Find again", EditorStyles.miniButton, GUILayout.Width(80))) _blenderChecked = false;
                }

                using (new EditorGUILayout.HorizontalScope())
                {
                    UpdateChecker.Enabled = EditorGUILayout.Toggle(new GUIContent("Check for updates", "Asks GitHub once a day whether a newer Conjinn exists."), UpdateChecker.Enabled);
                    using (new EditorGUI.DisabledScope(!UpdateChecker.Enabled))
                        if (GUILayout.Button("Check now", EditorStyles.miniButton, GUILayout.Width(80))) UpdateChecker.CheckIfDue(force: true);
                }
                EditorGUILayout.LabelField(ClaudePath != null ? $"Using: {ClaudePath}" : "Claude Code not found (see setup steps below)",
                    EditorStyles.miniLabel);
            }
        }

        void DrawUpdateBanner()
        {
            if (!UpdateChecker.UpdateAvailable) return;
            using (new EditorGUILayout.HorizontalScope(EditorStyles.helpBox))
            {
                GUILayout.Label(UpdateChecker.IsUpdating ? "Updating Conjinn…" : "A new version of Conjinn is available.", EditorStyles.wordWrappedLabel);
                using (new EditorGUI.DisabledScope(Busy || UpdateChecker.IsUpdating))
                    if (GUILayout.Button("Update now", GUILayout.Width(90))) UpdateChecker.UpdateNow();
            }
        }

        // Claude Code model aliases always point at the latest model of each family.
        static readonly string[] ModelValues = { "", "opus", "sonnet", "haiku", "fable" };
        static readonly string[] ModelLabels =
        {
            "Default (your Claude Code setting)",
            "Opus: strongest all-rounder",
            "Sonnet: fast, uses less of your plan",
            "Haiku: fastest, for simple tasks",
            "Fable: most capable, uses the most",
            "Custom…",
        };
        [SerializeField] bool _customModel;

        void DrawModelPicker()
        {
            var model = EditorPrefs.GetString(ClaudeProcess.ModelPrefKey, "");
            int idx = Array.IndexOf(ModelValues, model);
            if (idx < 0 || _customModel) idx = ModelLabels.Length - 1; // stored value isn't a known alias

            int newIdx = EditorGUILayout.Popup(new GUIContent("Model", "Which Claude model answers. Applies from your next message."), idx, ModelLabels);
            if (newIdx != idx)
            {
                _customModel = newIdx == ModelLabels.Length - 1;
                if (!_customModel) EditorPrefs.SetString(ClaudeProcess.ModelPrefKey, ModelValues[newIdx]);
            }

            if (newIdx == ModelLabels.Length - 1)
            {
                var typed = EditorGUILayout.TextField(new GUIContent("Model name", "A full model name, e.g. claude-opus-5-5."), model);
                if (typed != model) EditorPrefs.SetString(ClaudeProcess.ModelPrefKey, typed.Trim());
            }
        }

        void DrawMessages()
        {
            _scroll = EditorGUILayout.BeginScrollView(_scroll);
            if (_entries.Count == 0)
            {
                DrawStatus();
                DrawNotesOffer();
                EditorGUILayout.HelpBox(
                    "Ask Claude to build something, for example:\n" +
                    "• \"Make a player capsule that I can move with WASD\"\n" +
                    "• \"Add a floor and some colorful obstacles\"\n" +
                    "• \"Why is my player falling through the ground?\"\n\n" +
                    "Changes appear live. Press Ctrl+Z to undo everything from Claude's last reply.",
                    MessageType.None);
            }

            float width = position.width - 24;
            foreach (var e in _entries)
            {
                switch (e.kind)
                {
                    case Kind.User:
                        DrawBubble("You", e.text, true, width);
                        break;
                    case Kind.Assistant:
                        DrawBubble("Claude", Markdown(e.text), false, width);
                        break;
                    case Kind.Tool:
                        Selectable("✓ " + e.text, _toolStyle, width);
                        break;
                    case Kind.ToolError:
                        Selectable("✗ " + e.text, _toolStyle, width);
                        break;
                    case Kind.Info:
                        Selectable(e.text, _infoStyle, width);
                        break;
                    case Kind.Error:
                        EditorGUILayout.HelpBox(e.text, MessageType.Error);
                        break;
                }
            }
            EditorGUILayout.EndScrollView();
            if (_scrollToBottom && Event.current.type == EventType.Repaint)
            {
                _scroll.y = float.MaxValue;
                _scrollToBottom = false;
                Repaint();
            }
        }

        /// <summary>Quick "is everything set up?" checklist, shown on an empty chat.</summary>
        void DrawStatus()
        {
            if (!_blenderChecked) { _blenderPath = Conjinn.Blender.BlenderLocator.Find(); _blenderChecked = true; }
            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                GUILayout.Label("Setup status", EditorStyles.miniBoldLabel);
                StatusRow(true, "Claude Code found");
                StatusRow(McpServer.IsRunning, McpServer.IsRunning ? "Unity bridge running" : "Unity bridge (starts with your first message)", neutralWhenOff: true);
                StatusRow(_blenderPath != null, _blenderPath != null ? "Blender found (3D modeling available)" : "Blender not found (optional; only needed for 3D models. Set it in Settings)", neutralWhenOff: true);
            }
        }

        /// <summary>Offered until the project has notes. A button, so no usage is spent unasked.</summary>
        void DrawNotesOffer()
        {
            if (UnityTools.HasProjectNotes) return;
            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                GUILayout.Label("This project has no notes yet. Notes tell Claude your game, art style and what's already built, " +
                    "so you don't have to repeat it in every new chat.", EditorStyles.wordWrappedMiniLabel);
                if (GUILayout.Button("Create project notes"))
                {
                    // Sending changes the layout, so do it after this repaint has finished.
                    EditorApplication.delayCall += () => Send("Create project notes for this project.", NotesRequest);
                }
            }
        }

        static void StatusRow(bool ok, string text, bool neutralWhenOff = false)
        {
            var mark = ok ? "<color=#5fd35f>✓</color>" : neutralWhenOff ? "<color=#999999>○</color>" : "<color=#ff6b6b>✗</color>";
            var style = new GUIStyle(EditorStyles.miniLabel) { richText = true, wordWrap = true };
            GUILayout.Label($"{mark}  {text}", style);
        }

        /// <summary>A rounded chat bubble: yours on the right (blue), Claude's on the left (grey).</summary>
        void DrawBubble(string who, string text, bool isUser, float width)
        {
            float bubbleWidth = width * 0.88f;
            float h = _bubble.CalcHeight(new GUIContent(text), bubbleWidth);

            _headerRight.alignment = isUser ? TextAnchor.UpperRight : TextAnchor.UpperLeft;
            GUILayout.Label(who, isUser ? _headerRight : _header);

            var row = GUILayoutUtility.GetRect(0, h + 2, GUILayout.ExpandWidth(true));
            var rect = new Rect(isUser ? row.xMax - bubbleWidth - 6 : row.x + 6, row.y, bubbleWidth, h);
            if (Event.current.type == EventType.Repaint)
            {
                var color = isUser ? new Color(0.20f, 0.48f, 0.95f, 0.38f) : new Color(0.55f, 0.55f, 0.55f, 0.22f);
                GUI.DrawTexture(rect, Texture2D.whiteTexture, ScaleMode.StretchToFill, true, 0f, color, Vector4.zero, new Vector4(9, 9, 9, 9));
            }
            EditorGUI.SelectableLabel(rect, text, _bubble);
            GUILayout.Space(4);
        }

        /// <summary>A big, animated "Claude is working" banner above the input box.</summary>
        void DrawWorkingBanner()
        {
            if (!Busy) return;
            int dots = (int)(EditorApplication.timeSinceStartup * 2.5) % 4;
            var r = GUILayoutUtility.GetRect(0, 30, GUILayout.ExpandWidth(true));
            if (Event.current.type == EventType.Repaint)
                GUI.DrawTexture(r, Texture2D.whiteTexture, ScaleMode.StretchToFill, true, 0f, new Color(0.20f, 0.48f, 0.95f, 0.30f), Vector4.zero, new Vector4(6, 6, 6, 6));
            // A small bar that sweeps back and forth, so it's obvious something is happening.
            float t = Mathf.PingPong((float)EditorApplication.timeSinceStartup * 0.9f, 1f);
            var bar = new Rect(r.x + 8 + t * (r.width - 16 - 60), r.yMax - 5, 60, 3);
            EditorGUI.DrawRect(bar, new Color(0.35f, 0.65f, 1f, 0.95f));
            GUI.Label(r, "Claude is working" + new string('.', dots), _workingStyle);
        }

        // OnGUI only runs on events; keep repainting while Claude works so the animation moves.
        void OnInspectorUpdate()
        {
            if (Busy) Repaint();
        }

        static void Selectable(string text, GUIStyle style, float width)
        {
            var h = style.CalcHeight(new GUIContent(text), width);
            EditorGUILayout.SelectableLabel(text, style, GUILayout.Height(h));
        }

        const float InputMinHeight = 40, InputMaxHeight = 130;
        Vector2 _inputScroll;
        float _inputWidth = 200;
        int _inputCursor, _inputLength;

        /// <summary>Grows with the text up to a limit, then scrolls and keeps the cursor in view.</summary>
        void DrawInputBox()
        {
            float textHeight = Mathf.Max(InputMinHeight, _inputStyle.CalcHeight(new GUIContent(_input), _inputWidth));
            float viewHeight = Mathf.Min(textHeight, InputMaxHeight);
            _inputScroll = EditorGUILayout.BeginScrollView(_inputScroll, GUILayout.Height(viewHeight));
            GUI.SetNextControlName("ClaudeInput");
            // GUILayout, not EditorGUILayout: it exposes its TextEditor, which Shift+Enter needs.
            _input = GUILayout.TextArea(_input, _inputStyle, GUILayout.Height(textHeight), GUILayout.ExpandWidth(true));
            if (Event.current.type == EventType.Repaint)
            {
                var rect = GUILayoutUtility.GetLastRect();
                if (!Mathf.Approximately(_inputWidth, rect.width)) { _inputWidth = rect.width; Repaint(); }
                if (GUI.GetNameOfFocusedControl() == "ClaudeInput") FollowCursor(rect, viewHeight);
            }
            EditorGUILayout.EndScrollView();
        }

        // Only when typing or moving the cursor, so scrolling by hand still works.
        void FollowCursor(Rect rect, float viewHeight)
        {
            var editor = (TextEditor)GUIUtility.GetStateObject(typeof(TextEditor), GUIUtility.keyboardControl);
            if (editor.cursorIndex == _inputCursor && _input.Length == _inputLength) return;
            _inputCursor = editor.cursorIndex;
            _inputLength = _input.Length;

            float top = _inputStyle.GetCursorPixelPosition(rect, new GUIContent(_input), _inputCursor).y - rect.y;
            float bottom = top + _inputStyle.lineHeight + _inputStyle.padding.bottom;
            if (top < _inputScroll.y) _inputScroll.y = top;
            else if (bottom > _inputScroll.y + viewHeight) _inputScroll.y = bottom - viewHeight;
            Repaint();
        }

        void DrawInput()
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                DrawInputBox();
                using (new EditorGUILayout.VerticalScope(GUILayout.Width(60)))
                {
                    if (Busy)
                    {
                        if (GUILayout.Button("Stop", GUILayout.Height(40))) _claude.Cancel();
                    }
                    else
                    {
                        using (new EditorGUI.DisabledScope(string.IsNullOrWhiteSpace(_input)))
                            if (GUILayout.Button("Send", GUILayout.Height(40))) Send();
                    }
                }
            }
            GUILayout.Label("Enter to send · Shift+Enter for a new line", EditorStyles.centeredGreyMiniLabel);
        }

        /// <summary>Enter sends; Shift+Enter starts a new line at the cursor.</summary>
        void HandleEnterKey()
        {
            var e = Event.current;
            if (e.type != EventType.KeyDown || GUI.GetNameOfFocusedControl() != "ClaudeInput") return;

            if (e.keyCode == KeyCode.Return || e.keyCode == KeyCode.KeypadEnter)
            {
                e.Use();
                if (!e.shift) { Send(); return; }
                var editor = (TextEditor)GUIUtility.GetStateObject(typeof(TextEditor), GUIUtility.keyboardControl);
                editor.ReplaceSelection("\n");
                _input = editor.text;
                Repaint();
            }
            // Enter arrives a second time as a typed character; swallow it so it can't add another line.
            else if (e.keyCode == KeyCode.None && (e.character == '\n' || e.character == '\r' || e.character == 3))
                e.Use();
        }

        /// <summary>Very small Markdown subset for IMGUI rich text: **bold**, `code`, # headings.</summary>
        static string Markdown(string s)
        {
            s = s.Replace("<", "<\u200B"); // stop C# generics like List<int> being read as rich-text tags
            s = Regex.Replace(s, @"^#{1,6}\s*(.+)$", "<b>$1</b>", RegexOptions.Multiline);
            s = Regex.Replace(s, @"\*\*(.+?)\*\*", "<b>$1</b>");
            s = Regex.Replace(s, @"`([^`\n]+)`", "<color=#8fc6ff>$1</color>");
            return s;
        }
    }
}
