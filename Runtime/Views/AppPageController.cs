using Cysharp.Threading.Tasks;
using Exerussus.AppCore.Navigation;

namespace Exerussus.AppCore.Views
{
    /// <summary>
    /// Контроллер страницы. Генератор создаёт его как <c>public sealed partial class &lt;Type&gt;PageController</c>
    /// рядом с uxml страницы; вторая половина, <c>.Elements.cs</c>, держит поля именованных элементов.
    /// </summary>
    /// <remarks>
    /// Вход на страницу: <see cref="OnActivate"/> → <see cref="OnShow"/>. Уход: <see cref="OnHide"/> → [экран загрузки]
    /// → <see cref="OnDeactivate"/>. Уход вёрстку не сносит — она прячется.
    /// </remarks>
    public abstract class AppPageController : AppViewController
    {
        public sealed override ViewKind Kind => ViewKind.Page;

        /// <summary>Id своей страницы.</summary>
        public PageId Id { get; internal set; }

        public virtual UniTask OnActivate() => UniTask.CompletedTask;
        public virtual UniTask OnDeactivate() => UniTask.CompletedTask;
        public virtual UniTask OnShow() => UniTask.CompletedTask;
        public virtual UniTask OnHide() => UniTask.CompletedTask;
    }
}
