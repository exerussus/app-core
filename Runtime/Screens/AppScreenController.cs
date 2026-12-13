using UnityEngine.UIElements;
using Exerussus.AppCore.Localization;

namespace Exerussus.AppCore.Screens
{
    /// <summary>
    /// Основа контроллеров скринов. Обычный класс; тип указывается в реестре (<c>nexus app.screen.set</c>).
    /// </summary>
    /// <remarks>
    /// Скрин никогда не касается контейнера зависимостей: инъекций нет, всё нужное приходит аргументами. Поэтому скрин
    /// доступен на любом этапе бута, в том числе когда упала сама регистрация сервисов.
    /// </remarks>
    public abstract class AppScreenController
    {
        private LocBinder _text;

        /// <summary>Раннер приложения.</summary>
        public AppRunner Runner { get; internal set; }

        /// <summary>Корень скрина.</summary>
        public VisualElement Root { get; private set; }

        /// <summary>Слой полноэкранной вёрстки. <c>null</c>, если его нет.</summary>
        public VisualElement FullRoot { get; private set; }

        /// <summary>Слой безопасной зоны. <c>null</c>, если его нет.</summary>
        public VisualElement SafeRoot { get; private set; }

        /// <summary>Тексты скрина: ключи «^» вёрстки переведены и сменятся вместе с языком.</summary>
        protected LocBinder Text => _text ?? LocBinder.Passthrough;

        /// <summary>Вёрстка скрина смонтирована (до старта бут-машины).</summary>
        public virtual void OnMount(VisualElement root) { }

        /// <summary>
        /// Скрин разбирается: перезапуск или уничтожение раннера. Парный к <see cref="OnMount"/> — здесь отписка
        /// от всего, на что подписались там.
        /// </summary>
        public virtual void OnUnmount() { }

        internal void Attach(Views.ViewRoot view, LocBinder text)
        {
            Root = view.Root;
            FullRoot = view.Full;
            SafeRoot = view.Safe;
            _text = text;
        }

        internal void SetText(LocBinder text) => _text = text;
    }
}
