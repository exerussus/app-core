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
    /// Точка регистрации фабрики. Сгенерированный код регистрирует её при <c>SubsystemRegistration</c>.
    /// Держит только ссылку на фабрику без своего состояния: таблица функций, а не менеджер.
    /// </summary>
    [NoAutoStaticsCleanup]
    public static class AppControllers
    {
        private static IAppControllerFactory _factory;

        public static void Register(IAppControllerFactory factory) => _factory = factory;

        internal static IAppControllerFactory Factory => _factory;
    }
}
