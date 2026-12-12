using System;

namespace Exerussus.AppCore.Services
{
    /// <summary>
    /// Реестр сервисов проекта. Обычный класс: поле <c>AppRunner.appServiceRegistry</c> — <c>[SerializeReference]</c>.
    /// Порядок массива — порядок инициализации; уничтожение — в обратном.
    /// </summary>
    [Serializable]
    public abstract class AppServiceRegistry
    {
        public abstract IAppService[] GetAllServices();
    }
}
