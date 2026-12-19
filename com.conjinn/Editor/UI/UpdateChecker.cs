using System;
using UnityEditor;
using UnityEditor.PackageManager;
using UnityEngine;
using UnityEngine.Networking;
using PackageInfo = UnityEditor.PackageManager.PackageInfo;

namespace Conjinn.UI
{
    /// <summary>
    /// Unity never updates git packages by itself: it stays on the commit it first downloaded.
    /// This checks GitHub at most once a day for a newer commit and lets the user update in one click.
    /// Only active for git installs (not for local "from disk" development copies).
    /// </summary>
#if UNITY_6000_7_OR_NEWER
    [Unity.Scripting.LifecycleManagement.NoAutoStaticsCleanup]
#endif
    internal static class UpdateChecker
    {
        const string RepoApi = "https://api.github.com/repos/Wolvender/Conjinn/commits/main";
        const string InstallUrl = "https://github.com/Wolvender/Conjinn.git?path=com.conjinn";
        public const string EnabledPrefKey = "Conjinn.CheckForUpdates";
        const string LastCheckKey = "Conjinn.LastUpdateCheck";
        const string LatestShaKey = "Conjinn.LatestSha";

        static UnityWebRequest _request;
        static bool _updating;

        public static bool Enabled
        {
            get => EditorPrefs.GetBool(EnabledPrefKey, true);
            set => EditorPrefs.SetBool(EnabledPrefKey, value);
        }

        public static bool IsUpdating => _updating;

        static PackageInfo Installed => PackageInfo.FindForAssembly(typeof(UpdateChecker).Assembly);

        /// <summary>True when GitHub has a newer commit than the installed one.</summary>
        public static bool UpdateAvailable
        {
            get
            {
                var info = Installed;
                if (info == null || info.source != PackageSource.Git || info.git == null) return false;
                var latest = EditorPrefs.GetString(LatestShaKey, "");
                return latest.Length > 0 && !string.Equals(latest, info.git.hash, StringComparison.OrdinalIgnoreCase);
            }
        }

        /// <summary>Starts a background check if due. Call from the window's OnEnable.</summary>
        public static void CheckIfDue(bool force = false)
        {
            if (!Enabled || _request != null) return;
            var info = Installed;
            if (info == null || info.source != PackageSource.Git) return;

            var last = EditorPrefs.GetString(LastCheckKey, "");
            if (!force && DateTime.TryParse(last, null, System.Globalization.DateTimeStyles.RoundtripKind, out var when)
                && DateTime.UtcNow - when < TimeSpan.FromHours(24)) return;

            _request = UnityWebRequest.Get(RepoApi);
            _request.SetRequestHeader("User-Agent", "Conjinn-update-check");
            _request.SetRequestHeader("Accept", "application/vnd.github+json");
            _request.SendWebRequest();
            EditorApplication.update += Poll;
        }

        static void Poll()
        {
            if (_request == null || !_request.isDone) return;
            EditorApplication.update -= Poll;
            try
            {
                if (_request.result == UnityWebRequest.Result.Success)
                {
                    var sha = (string)Newtonsoft.Json.Linq.JObject.Parse(_request.downloadHandler.text)["sha"];
                    if (!string.IsNullOrEmpty(sha)) EditorPrefs.SetString(LatestShaKey, sha);
                    EditorPrefs.SetString(LastCheckKey, DateTime.UtcNow.ToString("o"));
                }
                // Offline or rate-limited: stay quiet and try again next time.
            }
            catch { /* unexpected response; ignore */ }
            finally
            {
                _request.Dispose();
                _request = null;
            }
        }

        /// <summary>Re-adds the package from GitHub, which makes Unity fetch the latest commit.</summary>
        public static void UpdateNow()
        {
            if (_updating) return;
            _updating = true;
            var add = Client.Add(InstallUrl);
            EditorApplication.CallbackFunction wait = null;
            wait = () =>
            {
                if (!add.IsCompleted) return;
                EditorApplication.update -= wait;
                _updating = false;
                if (add.Status == StatusCode.Failure)
                    Debug.LogWarning($"[Conjinn] Update failed: {add.Error?.message}");
                // On success Unity recompiles and reloads; the banner disappears because the hashes now match.
            };
            EditorApplication.update += wait;
        }
    }
}
