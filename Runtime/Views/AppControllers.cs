using Exerussus.AppCore.Screens;
using Unity.Scripting.LifecycleManagement;

namespace Exerussus.AppCore.Views
{
    /// <summary>
    /// Фабрика контроллеров проекта. Реализует её сгенерированный <c>Assets/App/Generated/AppControllers.cs</c>:
    /// <c>switch</c> по id вью и типу контроллера скрина, без рефлексии.
    /// </summary>
    public interface IAppControllerFactory
    {
        /// <summary>Контроллер вью по id. <c>null</c> — у вью нет контроллера.</summary>
        AppViewController CreateView(ViewKind kind, string id);

        /// <summary>Контроллер скрина по полному имени типа. <c>null</c> — тип не найден.</summary>
        AppScreenController CreateScreen(ScreenKind kind, string controllerType);
    }

    /// <summary>
    /// Точка регистрации фабрик. Сгенерированный код регистрирует их при <c>SubsystemRegistration</c>: главную
    /// (<see cref="Register"/>) и по одной на каждую другую сборку с контроллерами (<see cref="Add"/>).
    /// Держит только ссылки на фабрики: таблица функций, а не менеджер.
    /// </summary>
    /// <remarks>
    /// Фабрики сборок не сбрасываются: они без состояния, а сброс в той же фазе <c>SubsystemRegistration</c>
    /// мог бы пройти после их регистрации. Повторная регистрация того же типа (новый Play без перезагрузки
    /// домена) заменяет запись, а не добавляет.
    /// </remarks>
    [NoAutoStaticsCleanup]
    public static class AppControllers
    {
        private static IAppControllerFactory _factory;
        private static IAppControllerFactory[] _added = new IAppControllerFactory[4];
        private static int _addedCount;

        /// <summary>Главная фабрика (сборка <c>Assets/App/Generated</c>). Заменяет прежнюю.</summary>
        public static void Register(IAppControllerFactory factory) => _factory = factory;

        /// <summary>
        /// Фабрика другой сборки: контроллеры из сборок, которые сами ссылаются на сборку <c>Generated</c>
        /// (asmref под define). Опрашивается после главной.
        /// </summary>
        public static void Add(IAppControllerFactory factory)
        {
            if (factory == null) return;

            var type = factory.GetType();
            for (var i = 0; i < _addedCount; i++)
            {
                if (_added[i].GetType() != type) continue;
                _added[i] = factory;
                return;
            }

            if (_addedCount == _added.Length) System.Array.Resize(ref _added, _addedCount * 2);
            _added[_addedCount++] = factory;
        }

        internal static IAppControllerFactory Factory => _factory;

        /// <summary>Есть хоть одна фабрика.</summary>
        internal static bool Any => _factory != null || _addedCount > 0;

        internal static int AddedCount => _addedCount;

        /// <summary>Контроллер вью: главная фабрика, затем фабрики сборок; <c>null</c> — нет ни в одной.</summary>
        internal static AppViewController CreateView(ViewKind kind, string id)
        {
            var controller = _factory?.CreateView(kind, id);
            for (var i = 0; controller == null && i < _addedCount; i++) controller = _added[i].CreateView(kind, id);
            return controller;
        }

        /// <summary>Контроллер скрина: главная фабрика, затем фабрики сборок.</summary>
        internal static AppScreenController CreateScreen(ScreenKind kind, string controllerType)
        {
            var controller = _factory?.CreateScreen(kind, controllerType);
            for (var i = 0; controller == null && i < _addedCount; i++) controller = _added[i].CreateScreen(kind, controllerType);
            return controller;
        }

        /// <summary>Убрать фабрику сборки (тесты).</summary>
        internal static void Remove(IAppControllerFactory factory)
        {
            for (var i = 0; i < _addedCount; i++)
            {
                if (!ReferenceEquals(_added[i], factory)) continue;
                for (var j = i + 1; j < _addedCount; j++) _added[j - 1] = _added[j];
                _added[--_addedCount] = null;
                return;
            }
        }
    }
}
