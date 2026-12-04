using UnityEditor;
using UnityEditor.Build.Profile;

namespace Exerussus.AppCore.Editor.Build
{
    /// <summary>Носитель версии: глобальные Player Settings или профиль сборки с переопределением.</summary>
    public sealed class VersionCarrier
    {
        public string         Label;       // для UI: «Project Settings» / «профиль X»
        public string         AssetPath;   // ProjectSettings/ProjectSettings.asset или путь профиля
        public BuildProfile   Profile;     // null для глобальных
        public PlayerSettings Settings;    // null — фолбэк на статический PlayerSettings
        public string         Version;
        public int            AndroidCode;
        public string         IosBuild;
    }
}
