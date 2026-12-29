using Newtonsoft.Json.Linq;
using UnityEngine.Networking;
using UnityEngine;
using System.Collections;

namespace MoSimLib
{
    /// <summary>
    /// A simple utility class to check the game version against a required version.
    /// This can be used to ensure that players are running on the latest version of the game.
    /// </summary>
    public class GameVersionChecker : MonoBehaviour
    {
        private static GameVersionChecker _instance;
        public static GameVersionChecker Instance
        {
            get
            {
                if (_instance == null)
                {
                    _instance = FindFirstObjectByType<GameVersionChecker>();
                }
                return _instance;
            }
        }

        private void Awake()
        {
            // The fetch used to run before this check, so every duplicate loaded with a scene fired
            // its own request at the API on the way to being destroyed.
            if (_instance != null && _instance != this)
            {
                Destroy(this.gameObject);
                return;
            }

            _instance = this;
            DontDestroyOnLoad(this.gameObject);
            StartCoroutine(GetRequest());
        }

        /// <summary>The latest release's version, or empty until (or if never) the check succeeds.</summary>
        public string RequiredVersion { get; private set; } = "";

        /// <summary>
        /// Checks if the current game version matches the required version.
        /// </summary>
        /// <returns>True if the versions match, false otherwise.</returns>
        public bool IsGameVersionValid()
        {
            return Application.version == RequiredVersion;
        }

        /// <summary>Why <see cref="IsGameVersionValid"/> is false, for the log.</summary>
        public string InvalidReason()
        {
            return string.IsNullOrEmpty(RequiredVersion)
                ? $"the latest release's version could not be fetched (this is {Application.version})"
                : $"this is {Application.version} but the latest release is {RequiredVersion}";
        }

        /// <summary>
        /// Fetches the required version, retrying on failure. One dropped request leaves
        /// RequiredVersion empty, which silently blocks every leaderboard submission for the rest of
        /// the session, so a single network blip is not allowed to settle it.
        /// </summary>
        private IEnumerator GetRequest()
        {
            for (var attempt = 0; attempt < 5; attempt++)
            {
                using (UnityWebRequest www = UnityWebRequest.Get("https://api.github.com/repos/mosimulator/mosimulator-public/releases/latest"))
                {
                    yield return www.SendWebRequest();
                    if (www.result == UnityWebRequest.Result.Success)
                    {
                        JObject json = JObject.Parse(www.downloadHandler.text);
                        // Absent when the API answers with an error body rather than a release.
                        var tag = json["tag_name"]?.ToString();
                        if (!string.IsNullOrEmpty(tag))
                        {
                            RequiredVersion = tag.Trim('v');
                            Debug.Log($"[Version] Latest release is {RequiredVersion}; this is {Application.version}.");
                            yield break;
                        }

                        Debug.Log($"[Version] Check attempt {attempt + 1} got no tag_name: {www.downloadHandler.text}");
                    }
                    else
                    {
                        Debug.Log($"[Version] Check attempt {attempt + 1} failed: {www.error}");
                    }
                }

                yield return new WaitForSeconds(5f);
            }

            Debug.LogWarning("[Version] Could not fetch the latest release; leaderboard submissions will be skipped this session.");
        }


    }
}