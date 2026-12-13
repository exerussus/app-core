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

            // Ассеты нельзя импортировать прямо из колбэка Undo — откладываем на следующий тик редактора.
            EditorApplication.delayCall += () =>
            {
                var s = AppCoreAssets.FindNavigationSettings();
                if (s != null && !AppNavigation.IsGeneratedUpToDate(s, out _)) AppNavigation.WriteNavTargets(s, out _);
            };
        }
    }
}
