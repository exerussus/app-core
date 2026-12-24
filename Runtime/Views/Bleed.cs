using System;
using Exerussus.AppCore.Layout;
using UnityEngine.UIElements;

namespace Exerussus.AppCore.Views
{
    /// <summary>Стороны, по которым фон выходит из безопасной зоны до края экрана.</summary>
    [Flags]
    public enum BleedSides
    {
        None = 0,
        Left = 1,
        Right = 2,
        Top = 4,
        Bottom = 8,
        Horizontal = Left | Right,
        Vertical = Top | Bottom,
        All = Left | Right | Top | Bottom,
    }

    /// <summary>
    /// Фон до края экрана, содержимое — в безопасной зоне. Шапки, нижние и боковые панели.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Элемент лежит в <see cref="SafeLayer"/> и раскладывается по безопасной зоне. По выбранным
    /// сторонам он расширяется наружу на величину выреза (отрицательный margin), а содержимое
    /// возвращается на место таким же padding. Так фон доходит до края, а текст и кнопки — нет.
    /// </para>
    /// <para>
    /// Сторона имеет смысл, только если элемент прижат к этой стороне безопасной зоны.
    /// Растягивать элемент надо через stretch, а не <c>width: 100%</c>: процентная ширина
    /// не растёт вместе с отрицательным margin.
    /// </para>
    /// <para>
    /// Базовые margin и padding снимаются с первой раскладки — из USS — и пишутся инлайном вместе с вырезом,
    /// поэтому USS-модификатор этих свойств после этого не действует. Поменяли классы, влияющие на отступы
    /// выбранных сторон, — вызовите <see cref="Refresh"/>: база снимется заново кадром позже.
    /// </para>
    /// </remarks>
    public sealed class BleedManipulator : Manipulator
    {
        private BleedSides _sides;
        private VisualElement _safe;

        private bool _captured;
        private float _marginLeft, _marginRight, _marginTop, _marginBottom;
        private float _paddingLeft, _paddingRight, _paddingTop, _paddingBottom;

        private bool _applied;
        private SafeAreaInsets _appliedInsets;

        public BleedManipulator(BleedSides sides) => _sides = sides;

        public BleedSides Sides
        {
            get => _sides;
            set
            {
                if (_sides == value) return;
                Restore();
                _sides = value;
                Recapture();
            }
        }

        /// <summary>Снять базовые отступы заново (стиль элемента поменялся) и применить вырез.</summary>
        public void Refresh()
        {
            Restore();
            Recapture();
        }

        // После снятия инлайна resolvedStyle ещё старый, с вырезом: база снимается только после раскладки. Планировщик панели
        // работает ДО неё, поэтому кадр снятия и следующий пропускаются — иначе вырез накапливался бы с каждым вызовом.
        private int _restoredFrame = -1;
        private bool _pending;

        private void Recapture()
        {
            _captured = false;
            _applied = false;
            _restoredFrame = UnityEngine.Time.frameCount;
            if (target?.panel == null || _pending) return;
            _pending = true;   // одна задача на элемент: Refresh могут звать каждый кадр
            target.schedule.Execute(ApplyLater);
        }

        private void ApplyLater()
        {
            if (target?.panel == null || _captured)
            {
                _pending = false;
                return;
            }

            if (UnityEngine.Time.frameCount <= _restoredFrame + 1)
            {
                target.schedule.Execute(ApplyLater);
                return;
            }

            _pending = false;
            Apply();
        }

        protected override void RegisterCallbacksOnTarget()
        {
            target.RegisterCallback<AttachToPanelEvent>(OnAttach);
            target.RegisterCallback<DetachFromPanelEvent>(OnDetach);
            target.RegisterCallback<GeometryChangedEvent>(OnGeometry);
            if (target.panel != null) HookSafe();
        }

        protected override void UnregisterCallbacksFromTarget()
        {
            target.UnregisterCallback<AttachToPanelEvent>(OnAttach);
            target.UnregisterCallback<DetachFromPanelEvent>(OnDetach);
            target.UnregisterCallback<GeometryChangedEvent>(OnGeometry);
            UnhookSafe();
            Restore();
            _captured = false;
        }

        private void OnAttach(AttachToPanelEvent _) => HookSafe();

        private void OnDetach(DetachFromPanelEvent _) => UnhookSafe();

        // Первая раскладка — стиль уже разрешён, снимаем базу. Дальше событие приходит и от наших же
        // записей: Apply сравнит отступы выреза и выйдет без записи.
        private void OnGeometry(GeometryChangedEvent _) => Apply();

        // Безопасная зона сдвинулась (вырез, поворот): сам элемент мог не поменять локальный прямоугольник.
        // Событие чужое: стиль элемента после Refresh мог ещё не пересчитаться.
        private void OnSafeGeometry(GeometryChangedEvent _)
        {
            if (_captured || UnityEngine.Time.frameCount > _restoredFrame + 1) Apply();
        }

        private void HookSafe()
        {
            UnhookSafe();
            for (var e = target.parent; e != null; e = e.parent)
            {
                if (e is not SafeLayer) continue;
                _safe = e;
                _safe.RegisterCallback<GeometryChangedEvent>(OnSafeGeometry);
                break;
            }
        }

        private void UnhookSafe()
        {
            if (_safe == null) return;
            _safe.UnregisterCallback<GeometryChangedEvent>(OnSafeGeometry);
            _safe = null;
        }

        private void Apply()
        {
            if (target == null || target.panel == null || _sides == BleedSides.None) return;

            if (!_captured)
            {
                // Раскладки ещё не было — стиль не разрешён, база была бы нулевой. Дождёмся GeometryChanged.
                if (float.IsNaN(target.layout.width)) return;

                var r = target.resolvedStyle;
                _marginLeft = r.marginLeft;
                _marginRight = r.marginRight;
                _marginTop = r.marginTop;
                _marginBottom = r.marginBottom;
                _paddingLeft = r.paddingLeft;
                _paddingRight = r.paddingRight;
                _paddingTop = r.paddingTop;
                _paddingBottom = r.paddingBottom;
                _captured = true;
            }

            // Вне безопасной зоны выходить некуда: элемент и так во всю ширину.
            var insets = _safe != null && ScreenMetrics.HasValue ? ScreenMetrics.Insets : default;
            if (_applied && Same(insets, _appliedInsets)) return;
            _applied = true;
            _appliedInsets = insets;

            var style = target.style;
            if ((_sides & BleedSides.Left) != 0) { style.marginLeft = _marginLeft - insets.Left; style.paddingLeft = _paddingLeft + insets.Left; }
            if ((_sides & BleedSides.Right) != 0) { style.marginRight = _marginRight - insets.Right; style.paddingRight = _paddingRight + insets.Right; }
            if ((_sides & BleedSides.Top) != 0) { style.marginTop = _marginTop - insets.Top; style.paddingTop = _paddingTop + insets.Top; }
            if ((_sides & BleedSides.Bottom) != 0) { style.marginBottom = _marginBottom - insets.Bottom; style.paddingBottom = _paddingBottom + insets.Bottom; }
        }

        private void Restore()
        {
            if (target == null || !_applied) return;
            _applied = false;

            var style = target.style;
            if ((_sides & BleedSides.Left) != 0) { style.marginLeft = StyleKeyword.Null; style.paddingLeft = StyleKeyword.Null; }
            if ((_sides & BleedSides.Right) != 0) { style.marginRight = StyleKeyword.Null; style.paddingRight = StyleKeyword.Null; }
            if ((_sides & BleedSides.Top) != 0) { style.marginTop = StyleKeyword.Null; style.paddingTop = StyleKeyword.Null; }
            if ((_sides & BleedSides.Bottom) != 0) { style.marginBottom = StyleKeyword.Null; style.paddingBottom = StyleKeyword.Null; }
        }

        private static bool Same(in SafeAreaInsets a, in SafeAreaInsets b) =>
            a.Left == b.Left && a.Right == b.Right && a.Top == b.Top && a.Bottom == b.Bottom;
    }

    /// <summary>
    /// Контейнер с фоном до края экрана: <c>&lt;ac:Bleed sides="Top, Horizontal"&gt;</c> внутри <see cref="SafeLayer"/>.
    /// Фон и рамку задают классы самого элемента, содержимое остаётся в безопасной зоне.
    /// </summary>
    [UxmlElement]
    public partial class Bleed : VisualElement
    {
        private readonly BleedManipulator _manipulator = new(BleedSides.None);

        public Bleed() => this.AddManipulator(_manipulator);

        [UxmlAttribute]
        public BleedSides sides
        {
            get => _manipulator.Sides;
            set => _manipulator.Sides = value;
        }

        /// <summary>Снять базовые отступы заново после смены классов (см. <see cref="BleedManipulator.Refresh"/>).</summary>
        public void Refresh() => _manipulator.Refresh();
    }
}
