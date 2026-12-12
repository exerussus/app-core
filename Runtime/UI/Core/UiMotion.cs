using System;
using LitMotion;
using UnityEngine;
using UnityEngine.UIElements;

namespace Exerussus.AppCore.UI
{
    /// <summary>
    /// Профиль появления или ухода элемента: только прозрачность, сдвиг и масштаб — без пересчёта раскладки.
    /// </summary>
    /// <remarks>
    /// Описывает скрытое состояние; видимое — всегда «прозрачность 1, без сдвига, масштаб 1».
    /// Появление идёт из скрытого в видимое, уход — из видимого в скрытое (у ухода свой профиль).
    /// Нулевой <see cref="Scale"/> — масштаб не трогаем; <see cref="Fade"/> = 1 — прозрачность не трогаем.
    /// </remarks>
    [Serializable]
    public struct UiMotion
    {
        [Tooltip("Длительность, с. 0 — мгновенно.")]
        public float Duration;

        public Ease Ease;

        [Tooltip("Прозрачность в скрытом состоянии. 1 — не анимировать прозрачность.")]
        [Range(0f, 1f)]
        public float Fade;

        [Tooltip("Сдвиг в скрытом состоянии, px.")]
        public Vector2 Offset;

        [Tooltip("Масштаб в скрытом состоянии. 0 — не анимировать масштаб.")]
        public float Scale;

        public UiMotion(float duration, Ease ease, float fade, Vector2 offset, float scale)
        {
            Duration = duration;
            Ease = ease;
            Fade = fade;
            Offset = offset;
            Scale = scale;
        }

        public static UiMotion FadeIn(float duration = 0.18f) => new(duration, Ease.OutCubic, 0f, Vector2.zero, 0f);
        public static UiMotion Slide(Vector2 offset, float duration = 0.22f) => new(duration, Ease.OutCubic, 0f, offset, 0f);
        public static UiMotion Pop(float from = 0.9f, float duration = 0.2f) => new(duration, Ease.OutBack, 0f, Vector2.zero, from);

        /// <summary>
        /// Ставит элемент в состояние <paramref name="shown"/>: 0 — скрыт, 1 — виден. Пишет только
        /// каналы профиля; аллокаций нет.
        /// </summary>
        public readonly void Apply(VisualElement element, float shown)
        {
            var t = shown <= 0f ? 0f : shown >= 1f ? 1f : Ease == Ease.Linear ? shown : EaseUtility.Evaluate(shown, Ease);
            var hidden = 1f - t;
            var style = element.style;

            if (Fade < 1f) style.opacity = Fade + (1f - Fade) * t;
            if (Offset.x != 0f || Offset.y != 0f) style.translate = new Translate(Offset.x * hidden, Offset.y * hidden);
            if (Scale > 0f)
            {
                var s = Scale + (1f - Scale) * t;
                style.scale = new Scale(new Vector3(s, s, 1f));
            }
        }

        /// <summary>
        /// Снимает инлайн-значения каналов этого профиля: элемент возвращается к своему USS. Зовётся перед новым
        /// показом для профиля ухода — канал, который трогает только уход, иначе остался бы в «скрытом» значении.
        /// </summary>
        public readonly void Clear(VisualElement element)
        {
            var style = element.style;
            if (Fade < 1f) style.opacity = StyleKeyword.Null;
            if (Offset.x != 0f || Offset.y != 0f) style.translate = StyleKeyword.Null;
            if (Scale > 0f) style.scale = StyleKeyword.Null;
        }

        /// <summary>
        /// Время ухода, с которого он продолжает текущую видимость: уход, начатый посреди входа, не прыгает в
        /// полностью видимое состояние. <paramref name="shown"/> — сколько элемент уже показан (0…1).
        /// </summary>
        public readonly float TimeFor(float shown) => Duration <= 0f ? Duration : (1f - Mathf.Clamp01(shown)) * Duration;

        /// <summary>Прогресс по времени: 0…1, мгновенно — сразу 1.</summary>
        public readonly float Progress(float time) => Duration <= 0f ? 1f : Mathf.Clamp01(time / Duration);
    }
}
