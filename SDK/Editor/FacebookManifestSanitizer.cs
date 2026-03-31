using System.IO;
using System.Linq;
using System.Xml.Linq;
using UnityEditor;
using UnityEngine;

namespace Facebook.Unity.Editor
{
    public class FacebookManifestSanitizer : AssetPostprocessor
    {
        private const string MANIFEST_PATH = "Assets/Plugins/Android/AndroidManifest.xml";

        static void OnPostprocessAllAssets(string[] importedAssets, string[] deletedAssets, string[] movedAssets, string[] movedFromAssetPaths)
        {
            foreach (string assetPath in importedAssets)
            {
                if (assetPath == MANIFEST_PATH)
                {
                    SanitizeManifest();
                    return;
                }
            }
        }

        [MenuItem("Facebook/Fix Android Manifest (Smart Patch)")]
        public static void SanitizeManifest()
        {
            if (!File.Exists(MANIFEST_PATH)) return;

            // -----------------------------------------------------------
            // DETECT ACTIVITY CLASS FROM PLAYER SETTINGS
            // -----------------------------------------------------------

            // Read the actual androidApplicationEntry bitmask from PlayerSettings
            // instead of using compile-time #if checks. This handles upgraded projects
            // where Unity version suggests GameActivity but the project still uses Activity.
            // Bitmask: 1 = Activity (legacy), 2 = GameActivity, 3 = both.
            string targetActivityName = GetExpectedMainActivity();
            bool isGameActivity = targetActivityName == "com.unity3d.player.UnityPlayerGameActivity";
            string targetTheme = isGameActivity
                ? "@style/BaseUnityGameActivityTheme"
                : "@android:style/Theme.NoTitleBar.Fullscreen";
            bool requiresLibName = isGameActivity;

            try
            {
                XDocument doc = XDocument.Load(MANIFEST_PATH);
                XNamespace android = "http://schemas.android.com/apk/res/android";
                XNamespace tools = "http://schemas.android.com/tools";

                var application = doc.Root?.Element("application");
                if (application == null) return;

                // Find whatever main activity is currently there (Old or New)
                var activity = application.Elements("activity")
                    .FirstOrDefault(e => 
                        (string)e.Attribute(android + "name") == "com.unity3d.player.UnityPlayerActivity" || 
                        (string)e.Attribute(android + "name") == "com.unity3d.player.UnityPlayerGameActivity"
                    );

                if (activity != null)
                {
                    bool changed = false;

                    // 1. ENFORCE CORRECT CLASS NAME (Version Specific)
                    if ((string)activity.Attribute(android + "name") != targetActivityName)
                    {
                        activity.SetAttributeValue(android + "name", targetActivityName);
                        changed = true;
                    }

                    // 2. ENFORCE CORRECT THEME (Version Specific)
                    // Note: Only force theme if it's currently wrong or missing to avoid fighting custom themes in older Unity
                    if (requiresLibName) // GameActivity requires specific theme, stricter check
                    {
                        if ((string)activity.Attribute(android + "theme") != targetTheme)
                        {
                            activity.SetAttributeValue(android + "theme", targetTheme);
                            changed = true;
                        }
                    }

                    // 3. ENFORCE EXPORTED (Required for ALL Unity versions on Android 12+)
                    if ((string)activity.Attribute(android + "exported") != "true")
                    {
                        activity.SetAttributeValue(android + "exported", "true");
                        changed = true;
                    }

                    // 4. HANDLE LIB_NAME (Only for GameActivity/New Unity)
                    var libNameMeta = activity.Elements("meta-data").FirstOrDefault(x => (string)x.Attribute(android + "name") == "android.app.lib_name");
                    if (requiresLibName)
                    {
                        if (libNameMeta == null)
                        {
                            activity.Add(new XElement("meta-data", 
                                new XAttribute(android + "name", "android.app.lib_name"),
                                new XAttribute(android + "value", "game")
                            ));
                            changed = true;
                        }
                    }
                    else
                    {
                        // If we are on Old Unity, remove this if it accidentally got added, just to be clean
                        if (libNameMeta != null)
                        {
                            libNameMeta.Remove();
                            changed = true;
                        }
                    }

                    // 5. CLEANUP TOOLS:NODE
                    var toolsNode = activity.Attributes(tools + "node").FirstOrDefault();
                    if (toolsNode != null)
                    {
                        toolsNode.Remove();
                        changed = true;
                    }

                    if (changed)
                    {
                        Debug.Log($"[Facebook SDK UPM] Smart-Patched AndroidManifest for {Application.unityVersion}. Target: {targetActivityName}");
                        doc.Save(MANIFEST_PATH);
                    }
                }
            }
            catch (System.Exception e)
            {
                Debug.LogError($"[Facebook SDK UPM] Failed to sanitize manifest: {e.Message}");
            }
        }

        /// <summary>
        ///     Read the actual Application Entry Point from PlayerSettings.
        ///     Uses the serialized androidApplicationEntry bitmask (1=Activity, 2=GameActivity, 3=both).
        ///     Falls back to legacy UnityPlayerActivity if the property doesn't exist (Unity 2022).
        /// </summary>
        private static string GetExpectedMainActivity()
        {
            try
            {
                var settings = Unsupported.GetSerializedAssetInterfaceSingleton("PlayerSettings");
                var so = new SerializedObject(settings);
                var prop = so.FindProperty("androidApplicationEntry");
                if (prop != null && (prop.intValue & 2) != 0)
                    return "com.unity3d.player.UnityPlayerGameActivity";
            }
            catch (System.Exception)
            {
                // Property may not exist on very old Unity versions
            }

            return "com.unity3d.player.UnityPlayerActivity";
        }
    }
}