using LitMotion;
using LitMotion.Extensions;
using UnityEngine;
using UnityEngine.UIElements;

namespace Exerussus.AppCore.UI
{
    /// <summary>
    /// Готовые эффекты для кода проекта поверх LitMotion: «поп», толчок, тряска, пульс, появление, выезд.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Анимируют только масштаб, сдвиг и прозрачность — раскладка не пересчитывается. Замыканий нет: состояние —
    /// сам элемент. Время — без учёта <c>Time.timeScale</c>: интерфейс не замирает на паузе игры.
    /// Возвращают <see cref="MotionHandle"/>: эффект можно отменить (<c>handle.TryCancel()</c>), бесконечный
    /// пульс — обязательно.
    /// </para>
    /// <para>
    /// LitMotion после прогрева не аллоцирует, но первый запуск каждого вида движения создаёт хранилище, а
    /// одновременный запуск сверх ёмкости — растит буфер. <see cref="Warm"/> делает это на старте:
    /// <see cref="AppUiService"/> зовёт его сам.
    /// </para>
    /// </remarks>
    public static class UiFx
    {
        private static IMotionScheduler Scheduler => MotionScheduler.UpdateIgnoreTimeScale;

        public static MotionHandle Pop(VisualElement element, float from = 0.85f, float duration = 0.25f) =>
            LMotion.Create(from, 1f, duration).WithEase(Ease.OutBack).WithScheduler(Scheduler).Bind(element, static (v, e) => SetScale(e, v));

        public static MotionHandle Punch(VisualElement element, float strength = 0.15f, float duration = 0.3f) =>
            LMotion.Punch.Create(1f, strength, duration).WithScheduler(Scheduler).Bind(element, static (v, e) => SetScale(e, v));

        public static MotionHandle Shake(VisualElement element, float amplitude = 6f, float duration = 0.3f) =>
            LMotion.Shake.Create(Vector2.zero, new Vector2(amplitude, 0f), duration).WithScheduler(Scheduler).BindToStyleTranslate(element);

        public static MotionHandle Pulse(VisualElement element, float to = 1.08f, float period = 0.8f) =>
            LMotion.Create(1f, to, period * 0.5f).WithEase(Ease.InOutSine).WithLoops(-1, LoopType.Yoyo).WithScheduler(Scheduler)
                .Bind(element, static (v, e) => SetScale(e, v));

        public static MotionHandle FadeIn(VisualElement element, float duration = 0.2f) =>
            LMotion.Create(0f, 1f, duration).WithEase(Ease.OutCubic).WithScheduler(Scheduler).BindToStyleOpacity(element);

        public static MotionHandle FadeOut(VisualElement element, float duration = 0.2f) =>
            LMotion.Create(1f, 0f, duration).WithEase(Ease.InCubic).WithScheduler(Scheduler).BindToStyleOpacity(element);

        public static MotionHandle SlideIn(VisualElement element, Vector2 from, float duration = 0.25f) =>
            LMotion.Create(from, Vector2.zero, duration).WithEase(Ease.OutCubic).WithScheduler(Scheduler).BindToStyleTranslate(element);

        /// <summary>
        /// Прогрев: создаёт хранилища всех видов движения, которые используют эффекты (только для своего такта
        /// PlayerLoop, а не для всех восьми), и при <paramref name="capacity"/> &gt; 0 растит их до этой ёмкости.
        /// После прогрева запуск эффекта — 0 Б, пока одновременно идёт не больше <paramref name="capacity"/> эффектов
        /// каждого вида. Аллоцирует сам — вызывать на старте.
        /// </summary>
        public static void Warm(int capacity = 0)
        {
            var count = Mathf.Max(1, capacity);
            var target = new VisualElement();
            var handles = new MotionHandle[count];

            // Виды движения эффектов: float, float-толчок, Vector2-тряска, Vector2. Pop, Pulse, Fade делят первый.
            for (var i = 0; i < count; i++) handles[i] = Pop(target);
            CancelAll(handles);
            for (var i = 0; i < count; i++) handles[i] = Punch(target);
            CancelAll(handles);
            for (var i = 0; i < count; i++) handles[i] = Shake(target);
            CancelAll(handles);
            for (var i = 0; i < count; i++) handles[i] = SlideIn(target, Vector2.zero);
            CancelAll(handles);

            // Хранилище у них общее с Pop, но первый вызов каждого создаёт свои кэши привязки и петли
            // (замер: FadeIn 320 Б, Pulse 128 Б) — запускаем по разу.
            FadeIn(target).TryCancel();
            FadeOut(target).TryCancel();
            Pulse(target).TryCancel();
        }

        private static void CancelAll(MotionHandle[] handles)
        {
            for (var i = 0; i < handles.Length; i++) handles[i].TryCancel();
        }

        private static void SetScale(VisualElement element, float value) =>
            element.style.scale = new Scale(new Vector3(value, value, 1f));
    }
}
