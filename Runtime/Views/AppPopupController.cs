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

        /// <summary>
        /// Закрывает ли попап аппаратная «назад» (кнопки и затемнение с классом «назад» закрывают всегда). По умолчанию —
        /// да, но не до готовности приложения: ответа попапа-гейта ждёт сервис бута, и закрытый без ответа попап
        /// оставил бы бут навсегда. Гейт, который умеет отвечать отказом в <see cref="OnDeactivate"/>, вернёт здесь <c>true</c>.
        /// </summary>
        public virtual bool ClosesOnBack => Runner == null || Runner.IsAppReady;

        public virtual UniTask OnActivate() => UniTask.CompletedTask;
        public virtual UniTask OnDeactivate() => UniTask.CompletedTask;
        public virtual UniTask OnShow() => UniTask.CompletedTask;
        public virtual UniTask OnHide() => UniTask.CompletedTask;
        public virtual UniTask OnFocus() => UniTask.CompletedTask;
        public virtual UniTask OnUnfocus() => UniTask.CompletedTask;
    }
}
