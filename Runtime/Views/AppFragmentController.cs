using Cysharp.Threading.Tasks;
using Exerussus.AppCore.Navigation;

namespace Exerussus.AppCore.Views
{
    /// <summary>
    /// Контроллер фрагмента: <c>public sealed partial class &lt;Type&gt;FragmentController</c>.
    /// </summary>
    /// <remarks>
    /// У фрагмента с <c>unmountOnHide</c> монтирование идёт на каждый показ: привязка элементов и
    /// <see cref="AppViewController.Initialize"/> повторяются, прежние ссылки на элементы после сноса недействительны.
    /// </remarks>
    public abstract class AppFragmentController : AppViewController
    {
        public sealed override ViewKind Kind => ViewKind.Fragment;

        /// <summary>Id своего фрагмента.</summary>
        public FragmentId Id { get; internal set; }

        /// <summary>Фрагмент показан в хосте.</summary>
        public virtual UniTask OnActivate() => UniTask.CompletedTask;

        /// <summary>Фрагмент скрыт (или вот-вот будет снесён).</summary>
        public virtual UniTask OnDeactivate() => UniTask.CompletedTask;
    }
}
