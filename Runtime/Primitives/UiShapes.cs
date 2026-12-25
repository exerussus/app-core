using System;
using UnityEngine;
using UnityEngine.UIElements;

namespace Exerussus.AppCore.UI
{
    /// <summary>
    /// Фигуры для <c>generateVisualContent</c>: кольцо, сектор, плашка со скруглением или фаской, пунктир, полилиния.
    /// </summary>
    /// <remarks>
    /// Без состояния и аллокаций. Перерисовка стоит тесселяции, поэтому элемент, который их использует,
    /// зовёт <c>MarkDirtyRepaint</c> только при изменении значения. Статичные иконки лучше один раз
    /// запечь в <c>VectorImage</c> и рисовать как готовую геометрию.
    /// </remarks>
    public static class UiShapes
    {
        /// <summary>Дуга кольца от <paramref name="fromDegrees"/> до <paramref name="toDegrees"/> (0 — вправо, по часовой).</summary>
        public static void Ring(Painter2D painter, Vector2 center, float radius, float thickness, float fromDegrees, float toDegrees,
                                Color color, LineCap cap = LineCap.Butt)
        {
            if (thickness <= 0f || color.a <= 0f) return;
            var sweep = toDegrees - fromDegrees;
            if (sweep <= 0.01f) return;

            painter.strokeColor = color;
            painter.lineWidth = thickness;
            painter.lineCap = cap;
            painter.BeginPath();

            var r = Mathf.Max(0f, radius - thickness * 0.5f);
            if (sweep >= 359.99f)
            {
                // Полный круг одной дугой не замыкается без шва: две половины.
                painter.Arc(center, r, Angle.Degrees(fromDegrees), Angle.Degrees(fromDegrees + 180f));
                painter.Arc(center, r, Angle.Degrees(fromDegrees + 180f), Angle.Degrees(fromDegrees + 360f));
                painter.ClosePath();
            }
            else
            {
                painter.Arc(center, r, Angle.Degrees(fromDegrees), Angle.Degrees(toDegrees));
            }

            painter.Stroke();
        }

        /// <summary>Залитый сектор: «пирог» перезарядки, радар.</summary>
        public static void Sector(Painter2D painter, Vector2 center, float radius, float fromDegrees, float toDegrees, Color color)
        {
            if (color.a <= 0f || toDegrees - fromDegrees <= 0.01f) return;

            painter.fillColor = color;
            painter.BeginPath();
            painter.MoveTo(center);
            painter.Arc(center, radius, Angle.Degrees(fromDegrees), Angle.Degrees(toDegrees));
            painter.ClosePath();
            painter.Fill();
        }

        /// <summary>
        /// Плашка: скругление <paramref name="radius"/> или фаска <paramref name="chamfer"/> (фаска важнее).
        /// Заливка и обводка — по прозрачности цвета: нулевая альфа — не рисуется.
        /// </summary>
        public static void Plate(Painter2D painter, Rect rect, float radius, float chamfer, Color fill, Color stroke, float strokeWidth)
        {
            if (rect.width <= 0f || rect.height <= 0f) return;

            // Обводка рисуется по центру линии — сжимаем контур на половину толщины, чтобы она не вылезала.
            if (strokeWidth > 0f && stroke.a > 0f)
            {
                var h = strokeWidth * 0.5f;
                rect = new Rect(rect.x + h, rect.y + h, rect.width - strokeWidth, rect.height - strokeWidth);
            }

            painter.BeginPath();
            PlatePath(painter, rect, radius, chamfer);
            painter.ClosePath();

            if (fill.a > 0f)
            {
                painter.fillColor = fill;
                painter.Fill();
            }

            if (strokeWidth > 0f && stroke.a > 0f)
            {
                painter.strokeColor = stroke;
                painter.lineWidth = strokeWidth;
                painter.lineJoin = chamfer > 0f ? LineJoin.Miter : LineJoin.Round;
                painter.Stroke();
            }
        }

        private const int MaxDashes = 4096;

        /// <summary>Пунктир от <paramref name="a"/> до <paramref name="b"/>.</summary>
        public static void Dashed(Painter2D painter, Vector2 a, Vector2 b, float dash, float gap, Color color, float width)
        {
            var length = Vector2.Distance(a, b);
            if (length <= 0f || dash <= 0f || color.a <= 0f) return;

            // Неверный зазор не должен зациклить отрисовку: шаг не короче штриха, штрихов — не больше предела.
            gap = Mathf.Max(0f, gap);
            var count = Mathf.Min(Mathf.CeilToInt(length / (dash + gap)), MaxDashes);

            var dir = (b - a) / length;
            painter.strokeColor = color;
            painter.lineWidth = width;
            painter.lineCap = LineCap.Butt;
            painter.BeginPath();

            for (var i = 0; i < count; i++)
            {
                var d = i * (dash + gap);
                painter.MoveTo(a + dir * d);
                painter.LineTo(a + dir * Mathf.Min(d + dash, length));
            }

            painter.Stroke();
        }

        /// <summary>Ломаная по точкам; <paramref name="closed"/> — замкнуть контур.</summary>
        public static void Polyline(Painter2D painter, ReadOnlySpan<Vector2> points, Color color, float width, bool closed = false,
                                    LineJoin join = LineJoin.Round)
        {
            if (points.Length < 2 || color.a <= 0f) return;

            painter.strokeColor = color;
            painter.lineWidth = width;
            painter.lineJoin = join;
            painter.BeginPath();
            painter.MoveTo(points[0]);
            for (var i = 1; i < points.Length; i++) painter.LineTo(points[i]);
            if (closed) painter.ClosePath();
            painter.Stroke();
        }

        private static void PlatePath(Painter2D painter, Rect r, float radius, float chamfer)
        {
            var maxCorner = Mathf.Min(r.width, r.height) * 0.5f;

            if (chamfer > 0f)
            {
                var c = Mathf.Min(chamfer, maxCorner);
                painter.MoveTo(new Vector2(r.xMin + c, r.yMin));
                painter.LineTo(new Vector2(r.xMax - c, r.yMin));
                painter.LineTo(new Vector2(r.xMax, r.yMin + c));
                painter.LineTo(new Vector2(r.xMax, r.yMax - c));
                painter.LineTo(new Vector2(r.xMax - c, r.yMax));
                painter.LineTo(new Vector2(r.xMin + c, r.yMax));
                painter.LineTo(new Vector2(r.xMin, r.yMax - c));
                painter.LineTo(new Vector2(r.xMin, r.yMin + c));
                return;
            }

            var k = Mathf.Min(Mathf.Max(0f, radius), maxCorner);
            if (k <= 0f)
            {
                painter.MoveTo(new Vector2(r.xMin, r.yMin));
                painter.LineTo(new Vector2(r.xMax, r.yMin));
                painter.LineTo(new Vector2(r.xMax, r.yMax));
                painter.LineTo(new Vector2(r.xMin, r.yMax));
                return;
            }

            painter.MoveTo(new Vector2(r.xMin + k, r.yMin));
            painter.ArcTo(new Vector2(r.xMax, r.yMin), new Vector2(r.xMax, r.yMax), k);
            painter.ArcTo(new Vector2(r.xMax, r.yMax), new Vector2(r.xMin, r.yMax), k);
            painter.ArcTo(new Vector2(r.xMin, r.yMax), new Vector2(r.xMin, r.yMin), k);
            painter.ArcTo(new Vector2(r.xMin, r.yMin), new Vector2(r.xMax, r.yMin), k);
        }
    }
}
