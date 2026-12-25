using UnityEngine;
using UnityEngine.UIElements;

namespace Exerussus.AppCore.UI
{
    /// <summary>
    /// Кольцо прогресса: загрузка, перезарядка, таймер. Облик — USS-переменными, значение — свойством.
    /// </summary>
    /// <remarks>
    /// Переменные: <c>--ring-color</c>, <c>--ring-track-color</c> (дорожка, прозрачная — нет), <c>--ring-thickness</c>,
    /// <c>--ring-round</c> (1 — скруглённые концы). Перерисовка — только при изменении значения больше чем на
    /// <see cref="Epsilon"/> или стиля: кольцо, которое не меняется, кадр не стоит.
    /// </remarks>
    [UxmlElement]
    public partial class UiRing : VisualElement
    {
        public const string UssClass = "ui-ring";
        private const float Epsilon = 0.001f;

        private static readonly CustomStyleProperty<Color> ColorProperty = new("--ring-color");
        private static readonly CustomStyleProperty<Color> TrackProperty = new("--ring-track-color");
        private static readonly CustomStyleProperty<float> ThicknessProperty = new("--ring-thickness");
        private static readonly CustomStyleProperty<float> RoundProperty = new("--ring-round");

        private float _value;
        private static readonly Color DefaultColor = Color.white;
        private static readonly Color DefaultTrack = new(1f, 1f, 1f, 0.15f);
        private const float DefaultThickness = 6f;

        private Color _color = DefaultColor;
        private Color _track = DefaultTrack;
        private float _thickness = DefaultThickness;
        private bool _round;

        public UiRing()
        {
            AddToClassList(UssClass);
            pickingMode = PickingMode.Ignore;
            generateVisualContent += Generate;
            RegisterCallback<CustomStyleResolvedEvent>(OnStyle);
        }

        /// <summary>Заполнение 0…1.</summary>
        [UxmlAttribute]
        public float value
        {
            get => _value;
            set
            {
                var v = Mathf.Clamp01(value);
                if (Mathf.Abs(v - _value) < Epsilon && !(v == 0f || v == 1f)) return;
                if (v == _value) return;
                _value = v;
                MarkDirtyRepaint();
            }
        }

        /// <summary>Откуда начинается заполнение, градусы: -90 — сверху.</summary>
        [UxmlAttribute]
        public float startAngle
        {
            get => _startAngle;
            set
            {
                if (_startAngle == value) return;
                _startAngle = value;
                MarkDirtyRepaint();
            }
        }

        /// <summary>Заполнение по часовой стрелке.</summary>
        [UxmlAttribute]
        public bool clockwise
        {
            get => _clockwise;
            set
            {
                if (_clockwise == value) return;
                _clockwise = value;
                MarkDirtyRepaint();
            }
        }

        private float _startAngle = -90f;
        private bool _clockwise = true;

        private void OnStyle(CustomStyleResolvedEvent e)
        {
            var style = e.customStyle;
            // Переменная перестала действовать (сняли класс) — снова значение по умолчанию.
            _color = style.TryGetValue(ColorProperty, out var color) ? color : DefaultColor;
            _track = style.TryGetValue(TrackProperty, out var track) ? track : DefaultTrack;
            _thickness = style.TryGetValue(ThicknessProperty, out var thickness) ? thickness : DefaultThickness;
            _round = style.TryGetValue(RoundProperty, out var round) && round > 0.5f;
            MarkDirtyRepaint();
        }

        private void Generate(MeshGenerationContext context)
        {
            var rect = contentRect;
            if (rect.width <= 0f || rect.height <= 0f) return;

            var painter = context.painter2D;
            var center = rect.center;
            var radius = Mathf.Min(rect.width, rect.height) * 0.5f;

            UiShapes.Ring(painter, center, radius, _thickness, 0f, 360f, _track);

            if (_value <= 0f) return;
            var sweep = 360f * _value;
            var from = clockwise ? startAngle : startAngle - sweep;
            UiShapes.Ring(painter, center, radius, _thickness, from, from + sweep, _color, _round && _value < 1f ? LineCap.Round : LineCap.Butt);
        }
    }
}
