using Exerussus.AppCore.Views;
using Unity.Scripting.LifecycleManagement;

namespace Exerussus.AppCore.Navigation
{
    /// <summary>
    /// Имена вью для <c>ToString</c> идентификаторов: смотрит в реестр, который раннер развернул на старте.
    /// </summary>
    /// <remarks>
    /// Не хранит своего состояния: только ссылка на таблицу живого раннера, снимается при его уничтожении.
    /// Без раннера (редактор, тесты) id печатается номером.
    /// </remarks>
    [NoAutoStaticsCleanup]
    internal static class ViewNames
    {
        private static ViewTable _table;

        public static void Attach(ViewTable table) => _table = table;

        public static void Detach(ViewTable table)
        {
            if (ReferenceEquals(_table, table)) _table = null;
        }

        [UnityEngine.RuntimeInitializeOnLoadMethod(UnityEngine.RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics() => _table = null;

        public static string Get(ViewKind kind, int position)
        {
            var table = _table;
            if (table == null || position < 0) return null;

            return kind switch
            {
                ViewKind.Page => position < table.PageCount ? table.Ids[table.PageSlot(position)] : null,
                ViewKind.Popup => position < table.PopupCount ? table.Ids[table.PopupSlot(position)] : null,
                ViewKind.Fragment => position < table.FragmentCount ? table.Ids[table.FragmentSlot(position)] : null,
                _ => null,
            };
        }
    }
}
