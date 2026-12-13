using UnityEngine;

namespace Exerussus.AppCore
{
    /// <summary>
    /// Инструменты разработчика AppCore: пробы, отчёт об утечках после перезапуска, контроль потока, предупреждения.
    /// Свой символ <c>APPCORE_DEV</c>, а не символы Unity (<c>DEVELOPMENT_BUILD</c> в Unity 7000 убран, варианты кода
    /// меняются от версии к версии). В редакторе инструменты есть всегда; в сборку символ добавляет вкладка «Сборка»
    /// страницы App (по галочке Development или настройке профиля), при сборке мимо неё — Scripting Defines профиля.
    /// </summary>
    public static class AppCoreDev
    {
        /// <summary>Символ инструментов разработчика.</summary>
        public const string Symbol = "APPCORE_DEV";

        /// <summary>Инструменты вкомпилированы: редактор или сборка с <c>APPCORE_DEV</c>.</summary>
        public const bool Compiled =
#if UNITY_EDITOR || APPCORE_DEV
            true;
#else
            false;
#endif

        /// <summary>
        /// Отладочная сборка для AppCore: инструменты вкомпилированы или плеер собран с галочкой Development. По нему
        /// работают режимы «в отладочных сборках» (AppDeck, строка версии, трассировка локализации, подробности крита).
        /// </summary>
        public static bool IsDevBuild => Compiled || Debug.isDebugBuild;
    }
}
