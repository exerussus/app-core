using UnityEngine.UIElements;
using Exerussus.AppCore.Views;

namespace Exerussus.AppCore.Services
{
    /// <summary>
    /// Сервис, достраивающий поведение вёрстки при монтировании вью: кнопки, манипуляторы, подписки. Вызывается
    /// один раз на монтирование вью (у фрагмента с <c>unmountOnHide</c> — на каждый показ).
    /// </summary>
    public interface IAppManipulatorBuilder
    {
        public virtual void OnBuildButtonManipulator(in AppViewInfo view, Button button) { }
        public virtual void OnBuildManipulators(in AppViewInfo view) { }
    }
}
