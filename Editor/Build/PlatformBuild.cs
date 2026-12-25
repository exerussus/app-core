using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Exerussus.AppCore.Navigation;

namespace Exerussus.AppCore.Editor.Build
{
    /// <summary>
    /// Вью чужих платформ не попадают в билд: на время сборки у них снимается вёрстка в реестре, а с ней уходят и её
    /// стили и картинки. Строки остаются — id это позиции. После сборки ассет возвращается байт в байт.
    /// </summary>
    /// <remarks>
    /// Копия лежит в <c>Library</c>, пока ассет урезан: упавшая сборка возвращается первым тиком редактора или при его
    /// выходе, упавший редактор — при следующей загрузке. Копия ложится обратно, только если ассет на диске — тот самый
    /// урезанный: правки и переключение ветки за это время не затираются.
    /// </remarks>
    public static class PlatformBuild
    {
        private const string Dir = "Library/AppCore";
        private const string BackupPath = Dir + "/NavigationSettings.full";
        private const string HashPath = Dir + "/NavigationSettings.stripped";
        private const string TempPath = Dir + "/NavigationSettings.tmp";
        private const string UnusedPath = Dir + "/NavigationSettings.unused";
        private const double RetrySeconds = 2;

        private static double _retryAt;
        private static bool _failed;
        private static bool _restored;

        /// <summary>Реестр сейчас урезан под билд: синхронизация с файлами вернула бы чужую вёрстку.</summary>
        public static bool IsStripped => !_restored && File.Exists(BackupPath);

        /// <summary>Проверяет разделение и урезает реестр под собираемую платформу. Нарушение — сборка останавливается.</summary>
        public static void Strip() => Strip(null);

        /// <param name="scenes">Сцены билда: их раннеры и файлы проверяются до сборки. <c>null</c> — не проверять.</param>
        internal static void Strip(IReadOnlyList<string> scenes)
        {
            Restore();
            var s = AppCoreAssets.FindNavigationSettings();
            if (s == null) return;

            var issues = AppPlatforms.Collect(s);
            if (s.Platforms.Count > 0) issues.AddRange(AppPlatforms.CheckRegistry(s));
            // Id — позиции в реестре: разошедшийся NavTargets молча открывал бы в билде чужие вью. Без платформ — тоже.
            else if (s.Pages.Count + s.Popups.Count + s.Fragments.Count > 0 && !AppNavigation.IsGeneratedUpToDate(s, out var stale))
                throw new BuildFailedException($"[AppCore] {stale} не совпадает с реестром вью (Undo, слияние веток). Перегенерируйте — app.generate — и соберите снова.");
            if (issues.Count > 0) throw new BuildFailedException("[AppCore] Платформы интерфейса разделены не полностью:\n" + string.Join("\n", issues));
            if (s.Platforms.Count == 0)
            {
                // Платформы убрали, а у раннера осталась: на устройстве он не запустился бы. Сцены без неё не открываем.
                if (scenes != null) CheckScenes(scenes.Where(MentionsPlatform).ToArray());
                return;
            }

            var active = AppPlatforms.ActiveInBuild(s);
            if (s.RequirePlatform && active.Count != 1)
                throw new BuildFailedException(active.Count == 0
                    ? "[AppCore] В билде нет сборки ни одной платформы интерфейса — проверьте Scripting Defines профиля: " + string.Join(", ", s.Platforms.Select(p => $"{p.Id} → {p.Assembly}")) + "."
                    : "[AppCore] В билд попали сборки нескольких платформ интерфейса: " + string.Join(", ", active) + ". Проверьте Scripting Defines профиля.");

            // Здесь, а не только в обработке сцены: неизменённую сцену инкрементальная сборка берёт из кэша и не обрабатывает.
            if (scenes != null) CheckScenes(scenes);

            var stripped = 0;
            bool Foreign(string platform)
            {
                if (string.IsNullOrEmpty(platform) || active.Contains(platform)) return false;
                stripped++;
                return true;
            }

            var pages = AppRegistry.Pages(s).Select(r => { if (Foreign(r.Platform)) r.Tree = null; return r; }).ToList();
            var popups = AppRegistry.Popups(s).Select(r => { if (Foreign(r.Platform)) r.Tree = null; return r; }).ToList();
            var fragments = AppRegistry.Fragments(s).Select(r => { if (Foreign(r.Platform)) r.Tree = null; return r; }).ToList();
            if (active.Count > 1) Debug.LogWarning($"[AppCore] В билде сборки нескольких платформ интерфейса: {string.Join(", ", active)} — вёрстка их всех войдёт. Ровно одну требует app.platform.require on.");
            Debug.Log($"[AppCore] Билд для платформы интерфейса: {(active.Count > 0 ? string.Join(", ", active) : "нет")}; вёрстка чужих вью снята — {stripped}.");
            if (stripped == 0) return;

            // Копия — с диска, поэтому сначала несохранённое.
            AssetDatabase.SaveAssetIfDirty(s);
            Directory.CreateDirectory(Dir);
            if (File.Exists(HashPath)) File.Delete(HashPath);
            WatchRestore();
            File.Copy(AppCorePaths.NavigationSettingsPath, TempPath, true);
            File.Move(TempPath, BackupPath);   // копия либо целая, либо её нет

            s.EditorSetPages(pages);
            s.EditorSetPopups(popups);
            s.EditorSetFragments(fragments);
            EditorUtility.SetDirty(s);
            AssetDatabase.SaveAssetIfDirty(s);
            File.WriteAllText(HashPath, Hash(AppCorePaths.NavigationSettingsPath));
        }

        /// <summary>Вернуть полный реестр. Нечего возвращать — ничего не делает.</summary>
        public static void Restore()
        {
            if (!File.Exists(BackupPath)) return;

            var same = RestoreFile();
            if (File.Exists(AppCorePaths.NavigationSettingsPath)) AssetDatabase.ImportAsset(AppCorePaths.NavigationSettingsPath, ImportAssetOptions.ForceUpdate);

            // Uxml, импортированные, пока реестр был урезан, в него не попали. Ассет меняли — снятая вёрстка ставится по
            // файлам. Копия уходит последней: сбой до неё повторится целиком.
            _restored = true;
            try
            {
                AppRegistry.SyncAll();
                if (!same) File.Copy(BackupPath, UnusedPath, true);
                Forget();
            }
            finally { _restored = false; }

            if (!same) Debug.LogWarning("[AppCore] Реестр вью изменился, пока был урезан под билд: вёрстка проставлена заново по файлам, проверьте app.validate. Реестр до билда — " + UnusedPath + ".");
        }

        /// <summary>
        /// Копию — на место, если ассет — тот самый урезанный. Хэша нет — редактор упал между копией и хэшем, правок
        /// после этого быть не могло. <c>false</c> — ассет меняли, копия не легла.
        /// </summary>
        private static bool RestoreFile()
        {
            var path = AppCorePaths.NavigationSettingsPath;
            if (!File.Exists(path)) return false;
            var current = Hash(path);
            if (current == Hash(BackupPath)) return true;   // уже вернули, упал шаг после
            if (File.Exists(HashPath) && File.ReadAllText(HashPath) != current) return false;

            // Подмена, а не запись поверх: недописанный ассет повтор принял бы за чужую правку.
            // Файл рядом с ассетом: Library бывает на другом диске. С точки в имени Unity его не видит.
            var temp = Path.GetDirectoryName(path) + "/.NavigationSettings.tmp";
            File.Copy(BackupPath, temp, true);
            try { File.Replace(temp, path, null); }
            finally { if (File.Exists(temp)) File.Delete(temp); }
            return true;
        }

        private static void Forget()
        {
            // Копия — первой: без хэша она значила бы «ассет не правили».
            File.Delete(BackupPath);
            if (File.Exists(HashPath)) File.Delete(HashPath);
        }

        private static void WatchRestore()
        {
            _failed = false;
            _retryAt = 0;
            EditorApplication.update -= WaitBuildEnd;
            EditorApplication.update += WaitBuildEnd;
            EditorApplication.quitting -= RestoreOnQuit;
            EditorApplication.quitting += RestoreOnQuit;
        }

        private static void WaitBuildEnd()
        {
            if (BuildPipeline.isBuildingPlayer || EditorApplication.isUpdating || EditorApplication.timeSinceStartup < _retryAt) return;
            try
            {
                Restore();
                EditorApplication.update -= WaitBuildEnd;
                EditorApplication.quitting -= RestoreOnQuit;
            }
            catch (Exception e)
            {
                // Файл занят (антивирус, git) — повторяем, пока не вернём; в лог — один раз.
                _retryAt = EditorApplication.timeSinceStartup + RetrySeconds;
                if (_failed) return;
                _failed = true;
                Debug.LogError("[AppCore] Реестр вью пока не вернулся после билда, повторяю: " + e.Message);
            }
        }

        /// <summary>
        /// Пакетный режим выходит сразу после упавшей сборки, без тиков: возвращаем файл, иначе урезанный ассет ушёл бы в git.
        /// Импортирует его следующий запуск.
        /// </summary>
        private static void RestoreOnQuit()
        {
            if (!IsStripped) return;
            try { if (RestoreFile()) Forget(); }
            catch (Exception e) { Debug.LogError("[AppCore] Реестр вью остался урезанным под билд, вернётся при следующем запуске: " + e.Message); }
        }

        [InitializeOnLoadMethod]
        private static void RestoreOnLoad()
        {
            // Воркер импорта — тоже пакетный режим: он вернул бы реестр посреди сборки основного редактора.
            if (AssetDatabase.IsAssetImportWorkerProcess() || !IsStripped) return;
            WatchRestore();
            // В пакетном режиме тика может не быть: метод запуска увидел бы урезанный реестр.
            if (Application.isBatchMode) WaitBuildEnd();
        }

        private static string Hash(string path)
        {
            using var sha = SHA256.Create();
            return Convert.ToBase64String(sha.ComputeHash(File.ReadAllBytes(path)));
        }

        // ============================================================ сцены

        private static void CheckScenes(IReadOnlyList<string> scenes)
        {
            foreach (var path in scenes.Distinct())
            {
                if (string.IsNullOrEmpty(path) || !File.Exists(path)) continue;
                var scene = EditorSceneManager.OpenPreviewScene(path);
                try { CheckScene(scene, path); }
                finally { EditorSceneManager.ClosePreviewScene(scene); }
            }
        }

        /// <summary>В сцене или её префабах задано поле «platform»: по тексту, без открытия сцены.</summary>
        private static bool MentionsPlatform(string scenePath) =>
            File.Exists(scenePath) && AssetDatabase.GetDependencies(scenePath, true)
                .Where(p => (p == scenePath || p.EndsWith(".prefab", StringComparison.OrdinalIgnoreCase)) && File.Exists(p))
                .Any(p => Regex.IsMatch(File.ReadAllText(p), @"^\s*(platform: *\S|propertyPath: platform\s*$)", RegexOptions.Multiline));

        /// <summary>Сцена билда: платформа раннера входит в билд, и сама сцена не держит файлов чужих платформ.</summary>
        internal static void CheckScene(Scene scene, string scenePath)
        {
            var s = AppCoreAssets.FindNavigationSettings();
            if (s == null) return;

            var name = Path.GetFileNameWithoutExtension(scenePath);
            var active = AppPlatforms.ActiveInBuild(s);
            var inBuild = active.Count > 0 ? string.Join(", ", active) : "сборок платформ нет";
            foreach (var root in scene.GetRootGameObjects())
            foreach (var runner in root.GetComponentsInChildren<AppRunner>(true))
            {
                if (runner.Platform.Length == 0)
                {
                    // Такой раннер видит все вью, а вёрстка чужих снята: стартовой могла бы стать пустая страница.
                    if (s.Platforms.Count > 0 && (s.RequirePlatform || AppPlatforms.AnyPlatformView(s)))
                        throw new BuildFailedException($"[AppCore] Сцена «{name}»: у раннера не задана платформа интерфейса (app.runner.platform), в билде — {inBuild}.");
                    continue;
                }

                if (!active.Contains(runner.Platform))
                    throw new BuildFailedException($"[AppCore] Сцена «{name}»: платформа раннера «{runner.Platform}» не входит в билд ({inBuild}).");
            }

            if (s.Platforms.Count == 0) return;
            var map = AsmdefMap.Read();
            foreach (var (path, owner) in AppPlatforms.ForeignFiles(s, map, SceneFiles(scenePath), string.Empty))
                if (!active.Contains(owner))
                    throw new BuildFailedException($"[AppCore] Сцена «{name}» держит файл платформы «{owner}»: {path}.");
        }

        /// <summary>
        /// Файлы сцены, кроме взятых через реестр вью: он свою вёрстку снимает сам. Обход вручную — раннер бывает и в
        /// префабе, а <c>GetDependencies</c> с рекурсией прошла бы сквозь реестр.
        /// </summary>
        private static IEnumerable<string> SceneFiles(string scenePath)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal) { scenePath, AppCorePaths.NavigationSettingsPath };
            var queue = new Queue<string>();
            queue.Enqueue(scenePath);
            while (queue.Count > 0)
                foreach (var path in AssetDatabase.GetDependencies(queue.Dequeue(), false))
                {
                    if (!seen.Add(path)) continue;
                    queue.Enqueue(path);
                    yield return path;
                }
        }
    }

    /// <summary>Список сцен билда: в отчёте препроцессора его нет.</summary>
    internal sealed class PlatformBuildScenes : BuildPlayerProcessor
    {
        internal static string[] Scenes;

        public override void PrepareForBuild(BuildPlayerContext context) => Scenes = context.BuildPlayerOptions.scenes;
    }

    /// <summary>Хуки сборки Unity.</summary>
    [BuildCallbackVersion(2)]
    internal sealed class PlatformBuildHooks : IPreprocessBuildWithReport, IPostprocessBuildWithReport, IProcessSceneWithReport
    {
        // Поздно: другие препроцессоры могли перегенерировать реестр.
        public int callbackOrder => 1000;

        public void OnPreprocessBuild(BuildReport report)
        {
            var scenes = PlatformBuildScenes.Scenes ?? EditorBuildSettings.scenes.Where(x => x.enabled).Select(x => x.path).ToArray();
            PlatformBuildScenes.Scenes = null;
            try { PlatformBuild.Strip(scenes); }
            catch (Exception e)
            {
                try { PlatformBuild.Restore(); }
                catch (Exception restore) { Debug.LogException(restore); }   // вернёт тик редактора

                // Любое другое исключение Unity только запишет в лог и продолжит сборку — с чужой вёрсткой.
                if (e is BuildFailedException) throw;
                throw new BuildFailedException(e);
            }
        }

        public void OnPostprocessBuild(BuildReport report) => PlatformBuild.Restore();

        // Вход в Play тоже обрабатывает сцену, но без отчёта: там проверяет раннер.
        public void OnProcessScene(Scene scene, BuildReport report)
        {
            if (report != null) PlatformBuild.CheckScene(scene, scene.path);
        }
    }
}
