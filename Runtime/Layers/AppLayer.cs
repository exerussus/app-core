using Exerussus.AppCore.Layout;
using Exerussus.AppCore.Views;
using UnityEngine.UIElements;

namespace Exerussus.AppCore.Layers
{
    /// <summary>
    /// Стандартный порядок слоёв приложения. Чем больше число, тем выше слой.
    /// Промежутки оставлены под слои проекта: свой слой между тостами и тултипами — порядок 650.
    /// </summary>
    public static class AppLayerOrder
    {
        /// <summary>Метки и тексты, следующие за объектами мира.</summary>
        public const int World = 100;

        /// <summary>Постоянный интерфейс игры поверх мира.</summary>
        public const int Hud = 200;

        /// <summary>Страницы AppCore.</summary>
        public const int Pages = 300;

        /// <summary>Попапы AppCore.</summary>
        public const int Popups = 400;

        /// <summary>Модальные окна поверх попапов: подтверждения.</summary>
        public const int Modal = 500;

        /// <summary>Уведомления: тосты.</summary>
        public const int Notices = 600;

        /// <summary>Тултипы: поверх всего интерактивного, сами указатель не ловят.</summary>
        public const int Tooltip = 700;

        /// <summary>То, что сейчас тащат.</summary>
        public const int Drag = 800;

        /// <summary>Экраны загрузки, ошибки и критического сбоя AppCore.</summary>
        public const int Screens = 900;

        /// <summary>Отладка: консоль, версия сборки.</summary>
        public const int Debug = 1000;
    }

    /// <summary>
    /// Слой приложения: пара «полная зона + безопасная зона» с фиксированным местом в стеке.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <see cref="Full"/> растянут на всю полосу кадра — фоны, затемнения, декор, следование за миром.
    /// <see cref="Safe"/> получает отступы выреза — всё, что читают и нажимают. Правило одно для вью,
    /// оверлеев и HUD: фон не обрезается безопасной зоной, контент не уезжает под вырез.
    /// </para>
    /// <para>
    /// Порядок слоёв держит раннер, порядок внутри слоя — только сервис, которому слой принадлежит.
    /// Оба слоя-зоны указатель не ловят; ловят их дети.
    /// </para>
    /// </remarks>
    public sealed class AppLayer
    {
        public readonly string Name;
        public readonly int Order;

        /// <summary>Корень слоя в дереве панели. Вью AppCore монтируются прямо сюда: у них свои Full и Safe.</summary>
        public readonly VisualElement Root;

        /// <summary>Полная зона: фоны и затемнения.</summary>
        public readonly FullLayer Full;

        /// <summary>Безопасная зона: контент.</summary>
        public readonly SafeLayer Safe;

        internal AppLayer(string name, int order)
        {
            Name = name;
            Order = order;

            Root = new VisualElement { name = name };
            ViewLayerStyle.Stretch(Root);

            Full = new FullLayer { name = name + "__full" };
            Safe = new SafeLayer { name = name + "__safe" };
            Root.Add(Full);
            Root.Add(Safe);
        }

        /// <summary>
        /// Поднимает элемент наверх его части слоя. Для сервиса, которому слой принадлежит:
        /// стек попапов, очередь тостов. Остальным порядок внутри чужого слоя менять нельзя.
        /// </summary>
        public void Raise(VisualElement element)
        {
            if (element == null) return;

            // В корне Safe остаётся последним: иначе поднятое вью перекрыло бы контент слоя.
            if (element.parent == Root) element.PlaceBehind(Safe);
            else element.BringToFront();
        }

        internal void ApplyInsets(in SafeAreaInsets insets)
        {
            var style = Safe.style;
            style.left = insets.Left;
            style.right = insets.Right;
            style.top = insets.Top;
            style.bottom = insets.Bottom;
        }
    }
}
