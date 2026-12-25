using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Profile;
using UnityEditor.Build.Reporting;
using UnityEngine;
using Exerussus.AppCore.Localization;

namespace Exerussus.AppCore.Editor.Localization
{
    /// <summary>
    /// Редакторская обвязка локализации: ассет настроек, базовая таблица, Preloaded Assets,
    /// константы ключей, горячая перезагрузка.
    /// </summary>
    public static class LocEditor
    {
        /// <summary>Ассет настроек (создаётся, если нет и есть папка AppCore).</summary>
        public static LocSettings EnsureSettings(bool force)
        {
            var settings = AssetDatabase.LoadAssetAtPath<LocSettings>(LocSettings.AssetPath);

            if (settings == null)
            {
                if (!AssetDatabase.IsValidFolder(AppCorePaths.SettingsDir))
                {
                    if (force) Debug.LogWarning($"[Loc] Нет папки {AppCorePaths.SettingsDir} — AppCore не развёрнут в проекте.");
                    return null;
                }

                if (AppCoreAssets.IsUnreadable(LocSettings.AssetPath)) return null;

                settings = ScriptableObject.CreateInstance<LocSettings>();
                AssetDatabase.CreateAsset(settings, LocSettings.AssetPath);
                LocSettings.ResetLookup();
                Debug.Log($"[Loc] Создан ассет настроек: {LocSettings.AssetPath}");
            }

            EnsurePreloaded(settings);
            if (settings.Enabled) EnsureBaseTable(settings);
            LocPackageCatalog.BakeRuntimeList(settings);
            return settings;
        }

        /// <summary>
        /// Включённой локализации нужна таблица: если не назначена — берётся base.loc по
        /// стандартному пути, а нет и его — создаётся с русским и английским.
        /// </summary>
        public static TextAsset EnsureBaseTable(LocSettings settings)
        {
            if (settings.BaseTable != null) return settings.BaseTable;

            var path = AppCorePaths.BaseLocTablePath;
            if (!File.Exists(path))
            {
                AppCoreAssets.EnsureFolder(AppCorePaths.LocalizationDir);

                var table = new LocTable();
                table.AddLanguage("ru", "Русский");
                table.AddLanguage("en", "English");
                File.WriteAllText(path, LocFormat.Write(table), new System.Text.UTF8Encoding(false));
                AssetDatabase.ImportAsset(path);
                Debug.Log($"[Loc] Создана базовая таблица: {path}");
            }

            var asset = AssetDatabase.LoadAssetAtPath<TextAsset>(path);
            if (asset == null) return null;

            var so = new SerializedObject(settings);
            so.FindProperty("baseTable").objectReferenceValue = asset;
            so.ApplyModifiedPropertiesWithoutUndo();
            AssetDatabase.SaveAssetIfDirty(settings);
            return asset;
        }

        /// <summary>Путь базовой таблицы. Пусто — не назначена.</summary>
        public static string BaseTablePath
        {
            get
            {
                var settings = LocSettings.Current;
                return settings != null && settings.BaseTable != null ? AssetDatabase.GetAssetPath(settings.BaseTable) : null;
            }
        }

        /// <summary>
        /// Текст файла строгим UTF-8 (BOM распознаётся). Другая кодировка — <see cref="System.Text.DecoderFallbackException"/>, а не
        /// молчаливая замена знаков на «�».
        /// </summary>
        public static string ReadText(string path)
        {
            using var reader = new StreamReader(path, new System.Text.UTF8Encoding(false, true), true);
            return reader.ReadToEnd();
        }

        /// <summary>
        /// Значения, где у языка есть формы числа, но нет основного: дробь или форма, которой не хватило, показали бы другой язык.
        /// </summary>
        public static List<string> MissingMain(LocTable table)
        {
            var list = new List<string>();
            foreach (var entry in table.Entries)
            foreach (var language in table.Languages)
            {
                if (entry.Find(language.Code) != null) continue;
                foreach (var value in entry.Values)
                    if (value.Text != null && LocSlots.Same(value.Language, language.Code))
                    {
                        list.Add($"{entry.Key} / {language.Code}");
                        break;
                    }
            }

            return list;
        }

        /// <summary>Читает базовую таблицу с диска. <c>null</c> — нет таблицы.</summary>
        public static LocParseResult ReadBaseTable()
        {
            var path = BaseTablePath;
            return string.IsNullOrEmpty(path) || !File.Exists(path) ? null : LocFormat.Parse(ReadText(path));
        }

        /// <summary>
        /// Пишет базовую таблицу (LF, без BOM), импортирует, перегенерирует константы и, если идёт
        /// игра, перечитывает таблицу в рантайме.
        /// </summary>
        public static bool WriteBaseTable(LocTable table)
        {
            var path = BaseTablePath;
            if (string.IsNullOrEmpty(path)) return false;

            var text = LocFormat.Write(table);
            if (File.Exists(path) && File.ReadAllText(path) == text) return false;

            File.WriteAllText(path, text, new System.Text.UTF8Encoding(false));
            AssetDatabase.ImportAsset(path);
            return true;
        }

        /// <summary>
        /// Ассет — в Preloaded Assets текущего контекста Player Settings (глобальных или активного
        /// профиля сборки). true — список изменён.
        /// </summary>
        public static bool EnsurePreloaded(Object asset)
        {
            var current = PlayerSettings.GetPreloadedAssets();

            // Уже на месте — список не переписываем: пустая запись может быть чужим ассетом, чей скрипт сейчас выключен define.
            if (System.Array.IndexOf(current, asset) >= 0) return false;
            var list = new List<Object>(current.Length + 1);
            var present = false;
            var dirty = false;

            foreach (var item in current)
            {
                // пустые записи остаются: чей это ассет и почему он сейчас не грузится, отсюда не видно
                if (item == asset) present = true;
                list.Add(item);
            }

            if (!present)
            {
                list.Add(asset);
                dirty = true;
            }

            if (!dirty) return false;

            PlayerSettings.SetPreloadedAssets(list.ToArray());
            AssetDatabase.SaveAssets();
            return true;
        }

        // ---------------------------------------------------------------- константы ключей

        /// <summary>Встроенные ключи AppCore (кнопки скринов).</summary>
        public static readonly string[] BuiltinKeys = { LocBuiltin.Restart, LocBuiltin.Quit, LocBuiltin.Close, LocBuiltin.CriticalError };

        /// <summary>
        /// Сводная таблица всех файлов каталога (база + пакеты), как её сведёт игра. Ошибки разбора —
        /// в <paramref name="errors"/> с путями файлов.
        /// </summary>
        public static LocTable ReadMerged(List<string> errors = null) => ReadMerged(errors, null);

        /// <param name="warnings">Замечания разбора: на сборку не влияют.</param>
        public static LocTable ReadMerged(List<string> errors, List<string> warnings)
        {
            var workspace = LocWorkspace.Load();
            if (warnings != null)
                foreach (var file in workspace.Files)
                    foreach (var warning in file.Warnings)
                        warnings.Add($"{file.Info.Path}, {warning}");
            if (errors != null)
                foreach (var file in workspace.FilesWithErrors)
                    foreach (var error in file.Errors)
                        errors.Add($"{file.Info.Path}, {error}");
            return workspace.Merged;
        }

        /// <summary>Ключи всех таблиц каталога и встроенные.</summary>
        public static HashSet<string> ReadAllKeys()
        {
            var keys = new HashSet<string>(BuiltinKeys, System.StringComparer.Ordinal);
            foreach (var entry in ReadMerged().Entries) keys.Add(entry.Key);
            return keys;
        }

        /// <summary>Имя константы ключа: всё, кроме букв, цифр и _, — в _ (<c>ui.save.count</c> → <c>ui_save_count</c>).</summary>
        public static string IdentifierOf(string key) => Identifier(key ?? string.Empty);

        /// <summary>
        /// Ключ, чья константа <c>L.X</c> совпадёт с константой <paramref name="to"/> после переименования или добавления
        /// (<paramref name="from"/> пуст), или <c>null</c>. Встроенные ключи учтены.
        /// Константа досталась бы одному из них, и код молча показывал бы чужой текст.
        /// </summary>
        public static string ConstClash(string from, string to, IEnumerable<string> keys)
        {
            var name = IdentifierOf(to);
            foreach (var key in keys)
                if (key != from && key != to && IdentifierOf(key) == name) return key;
            foreach (var key in BuiltinKeys)
                if (key != to && IdentifierOf(key) == name) return key;
            return null;
        }

        /// <summary>
        /// Генерирует <c>L.MENU_PLAY = "^MENU_PLAY"</c> по базовой таблице, пакетам и встроенным ключам.
        /// Пишет файл, только если он изменился. true — записан.
        /// </summary>
        public static bool GenerateKeys()
        {
            var settings = LocSettings.Current;
            if (settings == null || !settings.Enabled || !settings.GenerateKeys) return false;

            var keys = new SortedSet<string>(ReadAllKeys(), System.StringComparer.Ordinal);

            var sb = new System.Text.StringBuilder();
            sb.Append("// <auto-generated>\n");
            sb.Append("// Сгенерировано AppCore из таблицы локализации. Не редактировать руками —\n");
            sb.Append("// файл перезаписывается при каждом изменении таблицы.\n");
            sb.Append("// </auto-generated>\n\n");
            sb.Append("namespace ").Append(settings.KeysNamespace).Append("\n{\n");
            sb.Append("    /// <summary>Ключи локализации: LocKey (индекс ключа), неявно приводится к строке с '^'.</summary>\n");
            sb.Append("    public static class L\n    {\n");

            var used = new HashSet<string>(System.StringComparer.Ordinal);
            foreach (var key in keys)
            {
                var name = Identifier(key);
                if (!used.Add(name))
                {
                    sb.Append("        // ").Append(key).Append(": имя ").Append(name).Append(" занято другим ключом\n");
                    continue;
                }

                sb.Append("        public static readonly global::Exerussus.AppCore.Localization.LocKey ").Append(name)
                  .Append(" = new(\"").Append(key).Append("\");\n");
            }

            sb.Append("    }\n}\n");

            if (!AppCoreAssets.WriteTextIfChanged(AppCorePaths.LocKeysPath, sb.ToString())) return false;

            AssetDatabase.ImportAsset(AppCorePaths.LocKeysPath);
            return true;
        }

        private static string Identifier(string key)
        {
            var sb = new System.Text.StringBuilder(key.Length + 1);
            foreach (var ch in key) sb.Append(char.IsLetterOrDigit(ch) || ch == '_' ? ch : '_');
            if (sb.Length == 0 || char.IsDigit(sb[0])) sb.Insert(0, '_');

            var name = sb.ToString();
            if (name == "L") return "_L";   // имя члена не может совпасть с именем класса
            return System.Array.IndexOf(Keywords, name) >= 0 ? "_" + name : name;   // не «@»: поиск употреблений ждёт обычное имя
        }

        private static readonly string[] Keywords =
        {
            "abstract", "as", "base", "bool", "break", "byte", "case", "catch", "char", "checked", "class", "const", "continue",
            "decimal", "default", "delegate", "do", "double", "else", "enum", "event", "explicit", "extern", "false", "finally",
            "fixed", "float", "for", "foreach", "goto", "if", "implicit", "in", "int", "interface", "internal", "is", "lock", "long",
            "namespace", "new", "null", "object", "operator", "out", "override", "params", "private", "protected", "public",
            "readonly", "ref", "return", "sbyte", "sealed", "short", "sizeof", "stackalloc", "static", "string", "struct", "switch",
            "this", "throw", "true", "try", "typeof", "uint", "ulong", "unchecked", "unsafe", "ushort", "using", "virtual", "void",
            "volatile", "while",
        };
    }

    /// <summary>Настройки появляются сами, меню открывает их.</summary>
    [InitializeOnLoad]
    internal static class LocSettingsBootstrap
    {
        static LocSettingsBootstrap()
        {
            EditorApplication.delayCall += EnsureOnce;
        }

        private static void EnsureOnce()
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode || BuildPipeline.isBuildingPlayer) return;
            if (EditorApplication.isCompiling || EditorApplication.isUpdating)
            {
                EditorApplication.delayCall += EnsureOnce;
                return;
            }

            if (LocEditor.EnsureSettings(false) != null) LocEditor.GenerateKeys();
        }

        [MenuItem("Exerussus/App/Localization Settings")]
        private static void SelectSettings()
        {
            var settings = LocEditor.EnsureSettings(true);
            if (settings != null) Selection.activeObject = settings;
        }
    }

    /// <summary>
    /// Изменился <c>.loc</c> — перегенерировать константы и, если идёт игра, перечитать таблицы.
    /// Изменились настройки — то же самое.
    /// </summary>
    internal sealed class LocAssetWatcher : AssetPostprocessor
    {
        private static void OnPostprocessAllAssets(string[] imported, string[] deleted, string[] moved, string[] movedFrom)
        {
            if (!Touches(imported) && !Touches(deleted) && !Touches(moved) && !Touches(movedFrom)) return;

            LocSettings.ResetLookup();

            // Генерация пишет .cs и импортирует его — не во время текущего импорта.
            EditorApplication.delayCall -= Regenerate;
            EditorApplication.delayCall += Regenerate;
        }

        private static void Regenerate()
        {
            // Ждём конца компиляции, а не пропускаем: новый ключ и код с L.КЛЮЧ приходят вместе, компиляция падает как раз
            // без новой константы, и домен после неё не перезагрузится — генерацию больше никто не позвал бы.
            if (EditorApplication.isCompiling)
            {
                EditorApplication.delayCall += Regenerate;
                return;
            }

            // Каталог пакетов мог измениться: новый, удалённый, перенесённый .loc.
            LocKeyCache.Invalidate();
            LocPackageCatalog.BakeRuntimeList();
            LocEditor.GenerateKeys();

            var settings = LocSettings.Current;
            if (Application.isPlaying && settings != null && settings.Enabled && settings.HotReload) Loc.Reload();
        }

        private static bool Touches(string[] paths)
        {
            foreach (var path in paths)
                if (path.EndsWith(LocFormat.Extension, System.StringComparison.OrdinalIgnoreCase) || path == LocSettings.AssetPath)
                    return true;
            return false;
        }
    }

    /// <summary>
    /// Перед сборкой: настройки — в Preloaded Assets собираемого профиля, ключи кода и вёрстки
    /// сверяются с таблицей (см. <see cref="LocSettings.BuildCheck"/>).
    /// </summary>
    internal sealed class LocBuildProcessor : IPreprocessBuildWithReport
    {
        public int callbackOrder => 0;

        public void OnPreprocessBuild(BuildReport report)
        {
            var settings = AssetDatabase.LoadAssetAtPath<LocSettings>(LocSettings.AssetPath);
            if (settings == null) return;

            if (LocEditor.EnsurePreloaded(settings))
            {
                var profile = BuildProfile.GetActiveBuildProfile();
                var where = profile != null ? $"профиль сборки «{profile.name}»" : "Player Settings";
                Debug.Log($"[Loc] Настройки добавлены в Preloaded Assets ({where}) — закоммитьте изменённый файл.");
            }

            // Обычное исключение препроцессора Unity только пишет в лог, и сборка пошла бы дальше без проверки (BuildCheck = Fail).
            try
            {
                if (LocPackageCatalog.BakeRuntimeList(settings))
                    Debug.Log("[Loc] Список пакетов в LocalizationSettings обновлён — закоммитьте изменённый ассет.");
                LocPackageCatalog.WarnForeign(settings);
            }
            catch (System.Exception e)
            {
                Debug.LogException(e);
                Fail(settings, $"[Loc] Список пакетов не собрался: {e.GetType().Name}: {e.Message}");
            }

            if (!settings.Enabled || settings.BuildCheck == LocBuildCheck.Off) return;

            if (string.IsNullOrEmpty(LocEditor.BaseTablePath))
            {
                Fail(settings, "[Loc] Локализация включена, а базовая таблица не назначена.");
                return;
            }

            var errors = new List<string>();
            LocTable merged;
            LocKeyScanner.Report report2;
            try
            {
                merged = LocEditor.ReadMerged(errors);
                report2 = LocKeyScanner.Check(merged, settings);
            }
            catch (System.Exception e)
            {
                Fail(settings, $"[Loc] Ключи не проверены: {e.GetType().Name}: {e.Message}");
                return;
            }

            if (errors.Count > 0) Fail(settings, "[Loc] Ошибки в таблицах:\n" + string.Join("\n", errors.GetRange(0, System.Math.Min(errors.Count, 30))));

            if (report2.Unknown.Count > 0)
                Fail(settings, "[Loc] В коде и вёрстке есть ключи, которых нет в таблице:\n" + report2.Describe(20));
        }

        private static void Fail(LocSettings settings, string message)
        {
            if (settings.BuildCheck == LocBuildCheck.Fail) throw new BuildFailedException(message);
            Debug.LogWarning(message);
        }
    }
}
