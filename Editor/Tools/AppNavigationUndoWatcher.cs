using UnityEditor;

namespace Exerussus.AppCore.Editor
{
    /// <summary>
    /// Undo и Redo правок реестра откатывают ассет, но не сгенерированные файлы: id — позиции в реестре,
    /// и NavTargets молча указал бы на чужие вью. После Undo сверяем и при расхождении перегенерируем.
    /// </summary>
    [InitializeOnLoad]
    internal static class AppNavigationUndoWatcher
    {
        static AppNavigationUndoWatcher()
        {
            Undo.undoRedoPerformed -= OnUndoRedo;
            Undo.undoRedoPerformed += OnUndoRedo;
        }

        private static string _checked;

        private static void OnUndoRedo()
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode) return;

            var settings = AppCoreAssets.FindNavigationSettings();
            if (settings == null) return;

            // Undo приходит на любую правку в редакторе, а полная сверка строит все генерируемые файлы и читает диск:
            // реестр с прошлой сверки не менялся — сверять нечего.
            // Время файла — на случай правки инструментом между двумя Undo: реестр вернулся к прежнему, а файлы уже новые.
            var json = EditorJsonUtility.ToJson(settings) + System.IO.File.GetLastWriteTimeUtc(AppCorePaths.NavTargetsPath).Ticks;
            if (json == _checked) return;
            _checked = json;

            if (AppNavigation.IsGeneratedUpToDate(settings, out _)) return;

            // Ассеты нельзя импортировать прямо из колбэка Undo — откладываем на следующий тик редактора. Именно update:
            // delayCall в редакторе без фокуса не приходит, пока к окну не вернутся.
            EditorApplication.update -= Regenerate;
            EditorApplication.update += Regenerate;
        }

        private static void Regenerate()
        {
            EditorApplication.update -= Regenerate;
            var s = AppCoreAssets.FindNavigationSettings();
            if (s == null || AppNavigation.IsGeneratedUpToDate(s, out _)) return;

            // Откат платформы вью не возвращает её asmref — код и id разошлись бы по разным сборкам.
            var report = new AppViewTools.Report();
            AppPlatforms.PlaceAll(s, report);
            if (report.Lines.Count > 0) UnityEngine.Debug.Log("[AppCore] Undo: " + string.Join("; ", report.Lines));
            foreach (var warning in report.Warnings) UnityEngine.Debug.LogWarning("[AppCore] " + warning);
            if (!AppNavigation.EntriesUpToDate(s)) AppNavigation.Regenerate(s);
            else AppNavigation.WriteNavTargets(s, out _);
        }
    }
}
