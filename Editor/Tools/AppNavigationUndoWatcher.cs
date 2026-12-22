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

        private static void OnUndoRedo()
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode) return;

            var settings = AppCoreAssets.FindNavigationSettings();
            if (settings == null || AppNavigation.IsGeneratedUpToDate(settings, out _)) return;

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
            AppNavigation.WriteNavTargets(s, out _);
        }
    }
}
