using System;
using System.IO;
using System.Text;
using UnityEngine;

namespace Exerussus.AppCore.Editor.Build
{
    /// <summary>
    /// Ключ подписи Android этой машины: путь к keystore, алиас и пароли. Личный файл в UserSettings (не в git):
    /// Unity не помнит пароли keystore между запусками, а обновление поверх установленной сборки требует,
    /// чтобы каждый APK был подписан тем же ключом.
    /// </summary>
    [Serializable]
    internal sealed class AndroidSigning
    {
        public const string FileName = "android-signing.json";

        public string keystore = "";
        public string alias = "";
        public string keystorePass = "";
        public string aliasPass = "";

        /// <summary>Файл есть, но не прочитан: полей в нём не видно, и писать поверх нельзя — сотрём пароли.</summary>
        [NonSerialized] public bool Broken;

        public bool Complete => !string.IsNullOrEmpty(keystore) && !string.IsNullOrEmpty(alias) && !string.IsNullOrEmpty(keystorePass) && !string.IsNullOrEmpty(aliasPass);

        public static AndroidSigning Load(string path)
        {
            try
            {
                if (File.Exists(path)) return JsonUtility.FromJson<AndroidSigning>(File.ReadAllText(path, Encoding.UTF8)) ?? new AndroidSigning();
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[Build] Ключ подписи не прочитан ({path}): {ex.Message}");
                return new AndroidSigning { Broken = true };
            }

            return new AndroidSigning();
        }

        public void Save(string path)
        {
            if (Broken) throw new InvalidOperationException($"{path} не читается — не перезаписан, чтобы не потерять пароли. Почините или удалите файл.");
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            // через временный файл: обрыв записи не должен оставить половину
            var temp = path + ".tmp";
            File.WriteAllText(temp, JsonUtility.ToJson(this, true), new UTF8Encoding(false));
            if (File.Exists(path)) File.Replace(temp, path, null);
            else File.Move(temp, path);
        }
    }
}
