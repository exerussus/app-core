using UnityEngine.UIElements;
using Exerussus.AppCore.Navigation;

namespace Exerussus.AppCore.Views
{
    /// <summary>Сведения о смонтированном вью для <c>IAppManipulatorBuilder</c>.</summary>
    public readonly struct AppViewInfo
    {
        public readonly ViewKind Kind;
        public readonly string ViewId;
        public readonly VisualElement Root;

        /// <summary>Id страницы; пусто, если вью — не страница.</summary>
        public readonly PageId PageId;

        /// <summary>Id попапа; пусто, если вью — не попап.</summary>
        public readonly PopupId PopupId;

        /// <summary>Id фрагмента; пусто, если вью — не фрагмент.</summary>
        public readonly FragmentId FragmentId;

        internal AppViewInfo(ViewKind kind, string viewId, VisualElement root, PageId page, PopupId popup, FragmentId fragment)
        {
            Kind = kind;
            ViewId = viewId;
            Root = root;
            PageId = page;
            PopupId = popup;
            FragmentId = fragment;
        }
    }
}
