// ============================================================
//  VersionBumper.cs — версия игры X.Y.Z и номера сборок (Android versionCode, iOS buildNumber)
//  во всех носителях сразу (AppCore, редактор).
//
//  bundleVersion остаётся чистым semver «X.Y.Z»: iOS/Android не принимают буквенные суффиксы.
//  Префикс/постфикс живут только в BuildInfo. Нечисловые хвосты частей отбрасываются
//  («1.2.3b» → 1.2.3), недостающие части = 0, младшие части при подъёме старшей обнуляются.
//
//  Unity 6 Build Profiles: профиль может переопределять Player Settings — тогда у него СВОЯ копия
//  bundleVersion / versionCode / buildNumber. Статический PlayerSettings.* пишет только в активные
//  настройки (глобальные ИЛИ активного профиля), а билд профиля и штамп BuildInfo читают копию профиля.
//  Поэтому запись идёт во ВСЕ носители: ProjectSettings + каждый профиль с переопределением,
//  плюс активные настройки через статический API. «Текущая» версия и номера = максимум среди носителей.
//  После записи носители перечитываются; не сошлись — второй проход, затем предупреждение.
//
//  Пользуются: страница App в Nexus (кнопки, app.version, выравнивание перед сборкой) и шаг
//  «Android: номер сборки и подпись». Без состояния.
// ============================================================

using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using UnityEditor;
using UnityEditor.Build.Profile;
using UnityEngine;

namespace Exerussus.AppCore.Editor.Build
{
    public static class VersionBumper
    {
        private const string GlobalSettingsPath = "ProjectSettings/ProjectSettings.asset";
        private const string PropVersion        = "bundleVersion";
        private const string PropAndroidCode    = "AndroidBundleVersionCode";
        private const string PropBuildNumber    = "buildNumber";
        private const string IosKey             = "iPhone";

        // ============================================================ semver

        public static bool TryParse(string version, out int major, out int minor, out int patch)
        {
            major = minor = patch = 0;
            if (string.IsNullOrWhiteSpace(version)) return false;

            var parts = version.Trim().Split('.');
            if (!TryLeadingInt(parts[0], out major)) return false;
            if (parts.Length > 1) TryLeadingInt(parts[1], out minor);
            if (parts.Length > 2) TryLeadingInt(parts[2], out patch);
            return true;
        }

        public static bool IsStrictSemver(string version)
        {
            if (!TryParse(version, out var a, out var b, out var c)) return false;
            return version.Trim() == $"{a}.{b}.{c}";
        }

        public static string Bump(string version, BumpKind kind)
        {
            TryParse(version, out var major, out var minor, out var patch);
            switch (kind)
            {
                case BumpKind.Major: major++; minor = 0; patch = 0; break;
                case BumpKind.Minor: minor++; patch = 0;            break;
                default:             patch++;                       break;
            }
            return $"{major}.{minor}.{patch}";
        }

        /// <summary>Сравнение по semver; неразбираемая версия меньше любой разбираемой.</summary>
        public static int Compare(string a, string b)
        {
            var okA = TryParse(a, out var a1, out var a2, out var a3);
            var okB = TryParse(b, out var b1, out var b2, out var b3);
            if (!okA || !okB) return okA.CompareTo(okB);
            if (a1 != b1) return a1.CompareTo(b1);
            if (a2 != b2) return a2.CompareTo(b2);
            return a3.CompareTo(b3);
        }

        // ============================================================ носители

        /// <summary>Все места, где живёт версия: глобальные настройки + профили с переопределением.</summary>
        public static List<VersionCarrier> Carriers()
        {
            var list   = new List<VersionCarrier>();
            var global = GlobalSettings();
            if (global != null) list.Add(Read(global, null, "Project Settings", GlobalSettingsPath));

            foreach (var guid in AssetDatabase.FindAssets("t:BuildProfile"))
            {
                var path    = AssetDatabase.GUIDToAssetPath(guid);
                var profile = AssetDatabase.LoadAssetAtPath<BuildProfile>(path);
                if (profile == null) continue;

                PlayerSettings ps;
                try { ps = profile.GetComponent<PlayerSettings>(); }
                catch (Exception ex)
                {
                    Debug.LogWarning($"[Build] Player Settings профиля {path} не прочитаны: {ex.Message}");
                    continue;
                }

                // Без переопределения GetComponent отдаёт глобальные — это не отдельный носитель.
                if (ps == null || ps == global) continue;
                list.Add(Read(ps, profile, $"профиль «{profile.name}»", path));
            }

            if (list.Count == 0)
            {
                // Фолбэк: глобальный ассет не загрузился — хотя бы статический API.
                list.Add(new VersionCarrier
                {
                    Label       = "Player Settings",
                    AssetPath   = GlobalSettingsPath,
                    Version     = PlayerSettings.bundleVersion,
                    AndroidCode = PlayerSettings.Android.bundleVersionCode,
                    IosBuild    = PlayerSettings.iOS.buildNumber,
                });
            }
            return list;
        }

        /// <summary>Текущая версия игры = максимальная среди носителей.</summary>
        public static string Current() => Current(Carriers());

        public static string Current(List<VersionCarrier> carriers)
        {
            string best = null;
            foreach (var c in carriers)
                if (best == null || Compare(c.Version, best) > 0) best = c.Version;
            return best ?? PlayerSettings.bundleVersion;
        }

        public static int MaxAndroidCode(List<VersionCarrier> carriers)
        {
            var max = 0;
            foreach (var c in carriers) max = Math.Max(max, c.AndroidCode);
            return max;
        }

        public static int MaxIosBuild(List<VersionCarrier> carriers)
        {
            var max = 0;
            foreach (var c in carriers)
                if (int.TryParse(c.IosBuild, out var n)) max = Math.Max(max, n);
            return max;
        }

        /// <summary>
        /// Старший номер сборки iOS среди носителей — как записан: CFBundleVersion бывает и точечным («1.2.17»), и длиннее
        /// int (дата). Пусто — номера нет.
        /// </summary>
        public static string IosBuild(List<VersionCarrier> carriers)
        {
            var best = "";
            foreach (var c in carriers)
                if (CompareIosBuild(c.IosBuild, best) > 0) best = c.IosBuild;
            return best;
        }

        /// <summary>По частям через точку, как магазин; нечисловой номер младше числового.</summary>
        public static int CompareIosBuild(string a, string b)
        {
            a ??= "";
            b ??= "";
            var x = a.Split('.');
            var y = b.Split('.');
            for (var i = 0; i < Math.Max(x.Length, y.Length); i++)
            {
                var c = Part(x, i).CompareTo(Part(y, i));
                if (c != 0) return c;
            }

            return string.CompareOrdinal(a, b);

            // нет части — ноль («1.2» = «1.2.0»), нечисло — младше
            static long Part(string[] parts, int i)
                => i >= parts.Length ? 0 : long.TryParse(parts[i], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var n) ? n : -1;
        }

        /// <summary>Следующий номер iOS: +1 к последней части. <c>null</c> — номер не числовой, менять его нельзя.</summary>
        public static string NextIosBuild(string build)
        {
            if (string.IsNullOrEmpty(build)) return "1";
            var dot = build.LastIndexOf('.');
            var last = build.Substring(dot + 1);
            return long.TryParse(last, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var n) && n < long.MaxValue
                ? build.Substring(0, dot + 1) + (n + 1).ToString(System.Globalization.CultureInfo.InvariantCulture)
                : null;
        }

        /// <summary>Все носители согласованы (версия и номера сборок совпадают).</summary>
        public static bool InSync(List<VersionCarrier> carriers)
        {
            if (carriers.Count < 2) return true;
            var first = carriers[0];
            foreach (var c in carriers)
            {
                if (c.Version != first.Version || c.AndroidCode != first.AndroidCode || (c.IosBuild ?? "") != (first.IosBuild ?? ""))
                    return false;
            }
            return true;
        }

        /// <summary>Носители, которые расходятся с первым, — для сообщений («что именно не так»).</summary>
        public static List<string> Differences(List<VersionCarrier> carriers)
        {
            var list = new List<string>();
            if (carriers.Count < 2) return list;
            var first = carriers[0];
            for (var i = 1; i < carriers.Count; i++)
            {
                var c = carriers[i];
                if (c.Version != first.Version || c.AndroidCode != first.AndroidCode || (c.IosBuild ?? "") != (first.IosBuild ?? ""))
                    list.Add($"{c.Label}: {c.Version} / Android {c.AndroidCode} / iOS {c.IosBuild} (а {first.Label}: {first.Version} / {first.AndroidCode} / {first.IosBuild})");
            }
            return list;
        }

        // ============================================================ запись

        /// <summary>Поднять версию во всех носителях; bumpBuildNumbers — Android и iOS +1, иначе выровнять.</summary>
        public static VersionWriteResult Apply(BumpKind kind, bool bumpBuildNumbers)
        {
            var carriers = Carriers();
            var next     = Bump(Current(carriers), kind);
            return Write(carriers, next, bumpBuildNumbers ? BuildNumbersMode.Increment : BuildNumbersMode.Align);
        }

        /// <summary>Задать версию во всех носителях.</summary>
        public static VersionWriteResult Set(string version, BuildNumbersMode mode = BuildNumbersMode.Align)
            => Write(Carriers(), version.Trim(), mode);

        /// <summary>Выровнять все носители по текущей (максимальной) версии и номерам. null — уже согласованы.</summary>
        public static VersionWriteResult SyncIfNeeded()
        {
            var carriers = Carriers();
            if (InSync(carriers)) return null;
            return Write(carriers, Current(carriers), BuildNumbersMode.Align);
        }

        /// <summary>Android versionCode +1 во всех носителях (версия — выровнена, номер iOS не трогается). Возвращает итог.</summary>
        public static VersionWriteResult IncrementAndroidCode()
        {
            var carriers = Carriers();
            return Write(carriers, Current(carriers), BuildNumbersMode.IncrementAndroid);
        }

        private static VersionWriteResult Write(List<VersionCarrier> carriers, string version, BuildNumbersMode mode)
        {
            var android = MaxAndroidCode(carriers);
            var current = IosBuild(carriers);
            var ios     = current;
            var result  = new VersionWriteResult { Version = version };
            if (mode == BuildNumbersMode.Increment || mode == BuildNumbersMode.IncrementAndroid)
            {
                if (android < int.MaxValue) android++;
                else result.Warnings.Add($"Android versionCode {android} — больше некуда, номер не поднят");
            }

            if (mode == BuildNumbersMode.Increment)
            {
                ios = NextIosBuild(current);
                if (ios == null)
                {
                    ios = current;
                    result.Warnings.Add($"номер сборки iOS «{current}» не числовой — оставлен как есть, поднимите его сами");
                }
            }

            if (string.IsNullOrEmpty(ios)) ios = "0";
            result.AndroidCode = android;
            result.IosBuild    = ios;

            var code      = mode != BuildNumbersMode.Keep ? android : (int?)null;
            // Шаг Android номера iOS не касается: он из другого магазина и бывает не числом.
            var iosNumber = mode != BuildNumbersMode.Keep && mode != BuildNumbersMode.IncrementAndroid ? ios : null;

            WriteAll(carriers, version, code, iosNumber, result);

            // Проверка перечтением: Unity может пересериализовать профиль из активной копии.
            var check = Carriers();
            if (!Matches(check, version, code, iosNumber))
            {
                WriteAll(check, version, code, iosNumber, null);
                check = Carriers();
            }

            result.InSync = Matches(check, version, code, iosNumber);
            if (!result.InSync)
                foreach (var d in Differences(check)) result.Warnings.Add("не сошлось после записи — " + d);
            return result;
        }

        private static void WriteAll(List<VersionCarrier> carriers, string version, int? android, string ios, VersionWriteResult result)
        {
            // Активные настройки (глобальные или активного профиля) — их читает сборка и статический API.
            PlayerSettings.bundleVersion = version;
            if (android.HasValue) PlayerSettings.Android.bundleVersionCode = android.Value;
            if (ios != null)      PlayerSettings.iOS.buildNumber           = ios;

            foreach (var c in carriers)
            {
                try
                {
                    if (c.Settings != null) WriteSerialized(c.Settings, version, android, ios);
                    if (c.Profile != null) SaveProfile(c, version, result);
                    if (result != null) result.Written++;
                }
                catch (Exception ex)
                {
                    Debug.LogException(ex);
                    result?.Warnings.Add($"{c.Label}: {ex.Message}");
                }
            }

            AssetDatabase.SaveAssets();   // глобальные Player Settings → ProjectSettings.asset
        }

        private static bool Matches(List<VersionCarrier> carriers, string version, int? android, string ios)
        {
            foreach (var c in carriers)
            {
                if (c.Version != version) return false;
                if (android.HasValue && c.AndroidCode != android.Value) return false;
                if (ios != null && (c.IosBuild ?? "") != ios) return false;
            }
            return true;
        }

        private static void WriteSerialized(PlayerSettings settings, string version, int? androidCode, string iosBuild)
        {
            var so = new SerializedObject(settings);
            so.Update();

            var v = so.FindProperty(PropVersion);
            if (IsString(v)) v.stringValue = version;

            if (androidCode.HasValue)
            {
                var a = so.FindProperty(PropAndroidCode);
                if (a != null && a.propertyType == SerializedPropertyType.Integer) a.intValue = androidCode.Value;
            }

            if (iosBuild != null) SetMapValue(so.FindProperty(PropBuildNumber), IosKey, iosBuild);

            so.ApplyModifiedPropertiesWithoutUndo();
            EditorUtility.SetDirty(settings);
        }

        /// <summary>
        /// Профиль хранит свои Player Settings сериализованными внутри ассета. Unity сама
        /// пересериализует их при OnDisable, но это поздно (и не до билда) — зовём её
        /// внутренний SerializePlayerSettings, если он есть в этой версии Unity, и сохраняем.
        /// </summary>
        private static void SaveProfile(VersionCarrier c, string version, VersionWriteResult result)
        {
            SaveProfileAsset(c.Profile);

            if (result == null) return;
            // Проверка на диске: версия действительно попала в ассет профиля.
            try
            {
                var text = File.ReadAllText(c.AssetPath);
                if (!text.Contains("bundleVersion: " + version))
                    result.Warnings.Add($"{c.Label}: версия не подтвердилась в ассете — откройте профиль и проверьте Player Settings.");
            }
            catch (Exception)
            {
                // ассет мог быть не на диске (пакет только для чтения) — проверка перечтением ниже всё равно есть
            }
        }

        /// <summary>Записать на диск активные Player Settings, изменённые статическим API: глобальные и, если есть, активного профиля.</summary>
        internal static void SaveActiveSettings()
        {
            var profile = BuildProfile.GetActiveBuildProfile();
            if (profile != null) SaveProfileAsset(profile);
            AssetDatabase.SaveAssets();
        }

        private static void SaveProfileAsset(BuildProfile profile)
        {
            var method = typeof(BuildProfile).GetMethod("SerializePlayerSettings",
                BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, null, Type.EmptyTypes, null);
            if (method != null) method.Invoke(profile, null);

            EditorUtility.SetDirty(profile);
            AssetDatabase.SaveAssetIfDirty(profile);
        }

        // ============================================================ чтение

        private static PlayerSettings GlobalSettings()
        {
            try
            {
                foreach (var o in AssetDatabase.LoadAllAssetsAtPath(GlobalSettingsPath))
                    if (o is PlayerSettings ps) return ps;
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[Build] {GlobalSettingsPath} не загружен: {ex.Message}");
            }
            return null;
        }

        private static VersionCarrier Read(PlayerSettings settings, BuildProfile profile, string label, string path)
        {
            var so      = new SerializedObject(settings);
            var version = so.FindProperty(PropVersion);
            var code    = so.FindProperty(PropAndroidCode);
            return new VersionCarrier
            {
                Label       = label,
                AssetPath   = path,
                Profile     = profile,
                Settings    = settings,
                Version     = IsString(version) ? version.stringValue : "",
                AndroidCode = code != null && code.propertyType == SerializedPropertyType.Integer ? code.intValue : 0,
                IosBuild    = GetMapValue(so.FindProperty(PropBuildNumber), IosKey) ?? "",
            };
        }

        // map<string,string> сериализуется массивом пар first/second.
        private static string GetMapValue(SerializedProperty map, string key)
        {
            if (map == null || !map.isArray) return null;
            for (var i = 0; i < map.arraySize; i++)
            {
                var el = map.GetArrayElementAtIndex(i);
                var k  = el.FindPropertyRelative("first");
                if (!IsString(k) || k.stringValue != key) continue;
                var v = el.FindPropertyRelative("second");
                return IsString(v) ? v.stringValue : null;
            }
            return null;
        }

        /// <summary>
        /// Пары нет — добавляется. Раньше отсутствующий ключ (профиль без iOS-номера) молча пропускался:
        /// носитель навсегда оставался «несогласованным», и выравнивание приходилось жать снова и снова.
        /// </summary>
        private static void SetMapValue(SerializedProperty map, string key, string value)
        {
            if (map == null || !map.isArray) return;
            for (var i = 0; i < map.arraySize; i++)
            {
                var el = map.GetArrayElementAtIndex(i);
                var k  = el.FindPropertyRelative("first");
                if (!IsString(k) || k.stringValue != key) continue;
                var v = el.FindPropertyRelative("second");
                if (IsString(v)) v.stringValue = value;
                return;
            }

            map.InsertArrayElementAtIndex(map.arraySize);
            var added  = map.GetArrayElementAtIndex(map.arraySize - 1);
            var first  = added.FindPropertyRelative("first");
            var second = added.FindPropertyRelative("second");
            if (IsString(first) && IsString(second))
            {
                first.stringValue  = key;
                second.stringValue = value;
            }
            else map.DeleteArrayElementAtIndex(map.arraySize - 1);   // не та структура — не портим ассет
        }

        private static bool IsString(SerializedProperty p)
            => p != null && p.propertyType == SerializedPropertyType.String;

        private static bool TryLeadingInt(string s, out int value)
        {
            value = 0;
            if (string.IsNullOrEmpty(s)) return false;
            var len = 0;
            while (len < s.Length && len < 9 && char.IsDigit(s[len])) len++;
            return len > 0 && int.TryParse(s.Substring(0, len), out value);
        }
    }
}
