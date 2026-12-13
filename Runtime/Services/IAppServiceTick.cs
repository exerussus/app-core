namespace Exerussus.AppCore.Services
{
    /// <summary>
    /// Сервис, которому нужен кадр с самой регистрации, а не с готовности приложения: UI-оверлеи, которые
    /// показываются на буте (гейты, согласия, тосты), и всё, что должно жить в состояниях отказа бута.
    /// </summary>
    /// <remarks>
    /// <see cref="IAppServiceUpdate.Update"/> зовётся только в <c>Ready</c>; <see cref="Tick"/> — каждый кадр после
    /// <c>RegisteringServices</c>, в том числе в <c>Failed</c> и <c>Halted</c>. Сервис сам решает, есть ли работа:
    /// пустой тик должен стоить наносекунды.
    /// </remarks>
    public interface IAppServiceTick : IAppService
    {
        public void Tick();
    }
}
