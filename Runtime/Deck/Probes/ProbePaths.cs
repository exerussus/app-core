using System.IO;
using UnityEngine;

namespace Exerussus.AppCore.Deck
{
    /// <summary>
    /// Где лежат записи проб (PRB). Редактор — <c>&lt;проект&gt;/Probes</c> рядом с Assets, с <c>.gitignore</c>
    /// «*»; сборка — <c>Probes</c> в корне сборки (рядом с exe, на macOS — рядом с .app), если туда можно писать,
    /// иначе <c>persistentDataPath/Probes</c>; WebGL — файлов нет, запись в памяти.
    /// </summary>
    public static class ProbePaths
    {
        public const string FolderName = "Probes";

#if UNITY_EDITOR
        /// <summary>Папка проб проекта: корень проекта (рядом с Assets) / Probes.</summary>
        public static string EditorDirectory => Path.Combine(Path.GetDirectoryName(Application.dataPath) ?? ".", FolderName);

        /// <summary>Создать папку проб и её <c>.gitignore</c> со «*», если их нет.</summary>
        public static void EnsureEditorFolder()
        {
            string dir = EditorDirectory;
            Directory.CreateDirectory(dir);

            string ignore = Path.Combine(dir, ".gitignore");
            if (!File.Exists(ignore)) File.WriteAllText(ignore, "*\n");
        }
#endif

        /// <summary>Папка для записей этого запуска; null — писать в файлы нельзя (WebGL, всё закрыто).</summary>
        internal static string ResolveDirectory()
        {
#if UNITY_EDITOR
            EnsureEditorFolder();
            return EditorDirectory;
#else
            if (Application.platform == RuntimePlatform.WebGLPlayer) return null;

            string root = BuildRoot();
            if (root != null)
            {
                string beside = Path.Combine(root, FolderName);
                if (TryPrepare(beside)) return beside;
            }

            string persistent = Path.Combine(Application.persistentDataPath, FolderName);
            return TryPrepare(persistent) ? persistent : null;
#endif
        }

#if !UNITY_EDITOR
        private static string BuildRoot()
        {
            switch (Application.platform)
            {
                case RuntimePlatform.WindowsPlayer:
                case RuntimePlatform.LinuxPlayer:
                case RuntimePlatform.WindowsServer:
                case RuntimePlatform.LinuxServer:
                    // <корень>/<Имя>_Data
                    return Path.GetDirectoryName(Application.dataPath);
                case RuntimePlatform.OSXPlayer:
                    // <корень>/<Имя>.app/Contents
                    return Path.GetDirectoryName(Path.GetDirectoryName(Application.dataPath));
                default:
                    return null;
            }
        }

        private static bool TryPrepare(string dir)
        {
            try
            {
                Directory.CreateDirectory(dir);
                string check = Path.Combine(dir, ".write");
                File.WriteAllText(check, string.Empty);
                File.Delete(check);
                return true;
            }
            catch
            {
                return false;
            }
        }
#endif
    }
}
