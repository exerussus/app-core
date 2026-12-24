using System;
using System.IO;
using Exerussus.AppCore.Editor;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.UIElements;

namespace Exerussus.AppCore.UI.Editor
{
    /// <summary>
    /// Скаффолд UI-сервисов: шаблон компонента копируется в проект и прописывается в <see cref="UiSettings"/>.
    /// </summary>
    /// <remarks>
    /// После копирования проект владеет файлами целиком: пакет их больше не трогает, обновление пакета
    /// ничего не перезатирает. Существующие файлы не перезаписываются без <c>force</c>. Ассет настроек
    /// создаётся при первом вызове и кладётся в «Shared Objects» раннера открытой сцены.
    /// </remarks>
    public static class UiScaffold
    {
        public static readonly string[] Components = { "toast", "confirm", "tooltip", "floating-text" };

        public static AppViewTools.Report Run(string component, bool force)
        {
            var report = new AppViewTools.Report();
            var templates = TemplatesDir();
            if (templates == null) throw new AppToolException("Не найдены шаблоны пакета (Editor/UI/Templates~).");

            var names = component == "all" ? Components : new[] { component };
            foreach (var name in names)
                if (Array.IndexOf(Components, name) < 0)
                    throw new AppToolException($"Нет компонента «{name}». Есть: {string.Join(", ", Components)}, all.");

            var settings = EnsureSettings(report);

            foreach (var name in names)
            {
                var dir = $"{AppCorePaths.UiDir}/{Pascal(name)}";
                Directory.CreateDirectory(dir);

                CopyTemplate(templates, name + ".uss", dir, force, report);
                var uxmlPath = CopyTemplate(templates, name + ".uxml", dir, force, report);

                AssetDatabase.ImportAsset(dir + "/" + name + ".uss", ImportAssetOptions.ForceSynchronousImport);
                AssetDatabase.ImportAsset(uxmlPath, ImportAssetOptions.ForceSynchronousImport);
                var tree = AssetDatabase.LoadAssetAtPath<VisualTreeAsset>(uxmlPath);
                if (tree == null)
                {
                    report.Warn($"{uxmlPath}: не импортировался как VisualTreeAsset.");
                    continue;
                }

                if (Assign(settings, name, tree, force)) report.Add($"✓ UiSettings.{Field(name)}.Template = {uxmlPath}");
                else report.Add($"= UiSettings.{Field(name)}.Template уже задан — оставлен (--force заменит)");
            }

            EditorUtility.SetDirty(settings);
            AssetDatabase.SaveAssets();

            AddToRunner(settings, report);
            report.Warn("Сервис подключается кодом: new Exerussus.AppCore.UI.AppUiService() в реестре сервисов проекта.");
            return report;
        }

        private static UiSettings EnsureSettings(AppViewTools.Report report)
        {
            var settings = AssetDatabase.LoadAssetAtPath<UiSettings>(AppCorePaths.UiSettingsPath);
            if (settings != null) return settings;
            if (AppCoreAssets.IsUnreadable(AppCorePaths.UiSettingsPath))
                throw new AppToolException($"{AppCorePaths.UiSettingsPath} не читается — почините файл или верните его из git.");

            Directory.CreateDirectory(Path.GetDirectoryName(AppCorePaths.UiSettingsPath)!);
            settings = ScriptableObject.CreateInstance<UiSettings>();
            AssetDatabase.CreateAsset(settings, AppCorePaths.UiSettingsPath);
            report.Add($"✓ создан {AppCorePaths.UiSettingsPath}");
            return settings;
        }

        private static string CopyTemplate(string templates, string file, string dir, bool force, AppViewTools.Report report)
        {
            var target = dir + "/" + file;
            if (File.Exists(target) && !force)
            {
                report.Add($"= {target} уже есть — оставлен");
                return target;
            }

            File.Copy(Path.Combine(templates, file), target, true);
            report.Add($"✓ {target}");
            return target;
        }

        private static bool Assign(UiSettings settings, string name, VisualTreeAsset tree, bool force)
        {
            ref var slot = ref TemplateRef(settings, name);
            if (slot != null && !force) return false;
            slot = tree;
            return true;
        }

        private static ref VisualTreeAsset TemplateRef(UiSettings s, string name)
        {
            switch (name)
            {
                case "toast": return ref s.Toast.Template;
                case "confirm": return ref s.Confirm.Template;
                case "tooltip": return ref s.Tooltip.Template;
                default: return ref s.FloatingText.Template;
            }
        }

        private static void AddToRunner(UiSettings settings, AppViewTools.Report report)
        {
            var runner = AppViewTools.TryFindRunner();
            if (runner == null)
            {
                report.Warn("AppRunner в открытых сценах не найден — добавьте UiSettings в его «Shared Objects» вручную.");
                return;
            }

            var so = new SerializedObject(runner);
            var list = so.FindProperty("sharedObjects");
            for (var i = 0; i < list.arraySize; i++)
                if (list.GetArrayElementAtIndex(i).objectReferenceValue == settings)
                {
                    report.Add("= UiSettings уже в «Shared Objects» раннера");
                    return;
                }

            list.arraySize++;
            list.GetArrayElementAtIndex(list.arraySize - 1).objectReferenceValue = settings;
            so.ApplyModifiedPropertiesWithoutUndo();

            EditorSceneManager.MarkSceneDirty(runner.gameObject.scene);
            report.SceneDirty = true;
            report.ScenePath = runner.gameObject.scene.path;
            report.Add($"✓ UiSettings добавлен в «Shared Objects» раннера {AppViewTools.PathOf(runner)}");
        }

        private static string TemplatesDir()
        {
            var info = UnityEditor.PackageManager.PackageInfo.FindForAssembly(typeof(UiScaffold).Assembly);
            if (info == null) return null;
            var dir = Path.Combine(info.resolvedPath, "Editor", "UI", "Templates~");
            return Directory.Exists(dir) ? dir : null;
        }

        private static string Pascal(string name) => name switch
        {
            "floating-text" => "FloatingText",
            _ => char.ToUpperInvariant(name[0]) + name.Substring(1),
        };

        private static string Field(string name) => name == "floating-text" ? "FloatingText" : Pascal(name);
    }
}
