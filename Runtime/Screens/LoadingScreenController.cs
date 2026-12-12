using Cysharp.Threading.Tasks;

namespace Exerussus.AppCore.Screens
{
    /// <summary>Контроллер экрана загрузки. Без контроллера экран затухает за время из реестра.</summary>
    public abstract class LoadingScreenController : AppScreenController
    {
        /// <summary>Показ. <paramref name="instant"/> — первый показ на буте, без анимации.</summary>
        public abstract UniTask OnShow(bool instant);

        public abstract UniTask OnHide();

        /// <summary>
        /// Прогресс загрузки: 0..1, меньше нуля — неизвестен. Статус — строка или ключ «^», может быть пустым.
        /// Элементы <c>progress</c> и <c>status</c> вёрстки хост заполняет сам; это — для своего отображения.
        /// </summary>
        public virtual void OnProgress(float progress, string status) { }
    }
}
