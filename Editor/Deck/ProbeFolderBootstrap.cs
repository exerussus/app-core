using UnityEditor;

namespace Exerussus.AppCore.Deck.Editor
{
    /// <summary>
    /// В проекте появились пробы — создать в корне проекта папку <c>Probes</c> с <c>.gitignore</c> «*»,
    /// чтобы записи проб никогда не попали в git. Проверка после каждой загрузки домена.
    /// </summary>
    [InitializeOnLoad]
    internal static class ProbeFolderBootstrap
    {
        static ProbeFolderBootstrap()
        {
            if (TypeCache.GetTypesWithAttribute<ProbeAttribute>().Count == 0) return;

            try
            {
                ProbePaths.EnsureEditorFolder();
            }
            catch (System.Exception e)
            {
                UnityEngine.Debug.LogWarning($"[Probes] Папка проб не создана: {e.Message}");
            }
        }
    }
}
