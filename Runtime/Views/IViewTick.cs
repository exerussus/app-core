namespace Exerussus.AppCore.Views
{
    /// <summary>
    /// Контроллер вью, которому нужен кадр. Раннер тикает только видимые вью: текущую страницу, попапы в стеке,
    /// показанные фрагменты.
    /// </summary>
    public interface IViewTick
    {
        void Tick(float deltaTime);
    }
}
