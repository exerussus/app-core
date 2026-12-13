using Cysharp.Threading.Tasks;
using Exerussus.AppCore.Navigation;

namespace Exerussus.AppCore.Views
{
    /// <summary>
    /// Контроллер попапа: <c>public sealed partial class &lt;Type&gt;PopupController</c>.
    /// </summary>
    /// <remarks>
    /// Открытие: <see cref="OnActivate"/> → <see cref="OnShow"/>, затем <see cref="OnFocus"/>. Попап, накрытый другим,
    /// получает <see cref="OnUnfocus"/>; закрытие — <see cref="OnHide"/> → <see cref="OnDeactivate"/>.
    /// </remarks>
    public abstract class AppPopupController : AppViewController
    {
        public sealed override ViewKind Kind => ViewKind.Popup;

        /// <summary>Id своего попапа.</summary>
        public PopupId Id { get; internal set; }

        public virtual UniTask OnActivate() => UniTask.CompletedTask;
        public virtual UniTask OnDeactivate() => UniTask.CompletedTask;
        public virtual UniTask OnShow() => UniTask.CompletedTask;
        public virtual UniTask OnHide() => UniTask.CompletedTask;
        public virtual UniTask OnFocus() => UniTask.CompletedTask;
        public virtual UniTask OnUnfocus() => UniTask.CompletedTask;
    }
}
