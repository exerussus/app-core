using Unity.Scripting.LifecycleManagement;
using UnityEngine;

namespace Exerussus.AppCore.Internal
{
    /// <summary>
    /// Курсор, которого хочет приложение. Пока его держит консоль разработчика, записи ядра (страница, крит, перезапуск)
    /// запоминаются и применяются, когда она закроется: иначе она вернула бы состояние на момент открытия — захваченный
    /// курсор на странице меню.
    /// </summary>
    [NoAutoStaticsCleanup]
    internal static class AppCursor
    {
        private static bool _held;
        private static CursorLockMode _lock;
        private static bool _visible;

        public static bool IsHeld => _held;
        public static CursorLockMode Lock => _held ? _lock : Cursor.lockState;
        public static bool Visible => _held ? _visible : Cursor.visible;

        public static void Set(CursorLockMode lockState, bool visible)
        {
            _lock = lockState;
            _visible = visible;
            if (_held) return;

            Cursor.lockState = lockState;
            Cursor.visible = visible;
        }

        /// <summary>Забрать курсор: текущее состояние запомнено, дальше <see cref="Set"/> только запоминает.</summary>
        public static void Hold()
        {
            if (_held) return;
            _lock = Cursor.lockState;
            _visible = Cursor.visible;
            _held = true;
        }

        /// <summary>Вернуть курсор в то состояние, которого приложение хочет сейчас.</summary>
        public static void Release()
        {
            if (!_held) return;
            _held = false;
            Cursor.lockState = _lock;
            Cursor.visible = _visible;
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics() => _held = false;
    }
}
