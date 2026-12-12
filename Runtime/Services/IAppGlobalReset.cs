namespace Exerussus.AppCore.Services
{
    /// <summary>
    /// Сервис возвращает глобальное состояние, которое меняет сам и которое переживает перезагрузку сцены
    /// (свои статики, настройки движка). Зовётся при перезапуске после <c>Destroy</c> всех сервисов.
    /// </summary>
    /// <remarks>
    /// Время, курсор и паузу звука ядро сбрасывает само. Объекты и подписки освобождаются в <c>Destroy</c>, а не здесь.
    /// </remarks>
    public interface IAppGlobalReset : IAppService
    {
        void ResetGlobals();
    }
}
