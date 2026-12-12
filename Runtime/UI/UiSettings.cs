using System;
using LitMotion;
using UnityEngine;
using UnityEngine.UIElements;

namespace Exerussus.AppCore.UI
{
    /// <summary>
    /// Настройки UI-сервисов: шаблоны, ёмкости, профили анимаций. Один ассет на проект
    /// (<c>Assets/App/Settings/UiSettings.asset</c>), кладётся в «Shared Objects» раннера.
    /// Создаётся и наполняется командой <c>ui.scaffold</c>.
    /// </summary>
    [CreateAssetMenu(menuName = "Exerussus/App/UI Settings", fileName = "UiSettings")]
    public sealed class UiSettings : ScriptableObject
    {
        public ToastSettings Toast = new();
        public ConfirmSettings Confirm = new();
        public TooltipSettings Tooltip = new();
        public FloatingTextSettings FloatingText = new();

        [Tooltip("Сколько эффектов UiFx одного вида может идти одновременно без роста буфера LitMotion. 0 — только создать хранилища на старте.")]
        [Min(0)] public int EffectsCapacity = 0;
    }

    public enum ToastAnchor
    {
        Top = 0,
        Bottom = 1,
        TopLeft = 2,
        TopRight = 3,
        BottomLeft = 4,
        BottomRight = 5,
    }

    [Serializable]
    public sealed class ToastSettings
    {
        [Tooltip("Шаблон одного тоста. Текст — Label с именем text.")]
        public VisualTreeAsset Template;

        [Tooltip("Сколько тостов на экране одновременно. Новый при полном стеке вытесняет самый старый.")]
        [Min(1)] public int Capacity = 4;

        [Min(0.1f)] public float Seconds = 2.5f;
        public ToastAnchor Anchor = ToastAnchor.Top;
        public bool DismissOnClick = true;
        public UiMotion Enter = UiMotion.Slide(new Vector2(0f, -24f));
        public UiMotion Exit = UiMotion.FadeIn(0.15f);
    }

    [Serializable]
    public sealed class ConfirmSettings
    {
        [Tooltip("Шаблон окна: dimmer (затемнение, необязательно), panel, title, body, ok, cancel.")]
        public VisualTreeAsset Template;

        [Tooltip("Клик по затемнению — отмена.")]
        public bool CancelOnDimmer = true;

        [Tooltip("Сколько запросов ждут очереди, пока открыто окно.")]
        [Min(0)] public int QueueCapacity = 4;

        public UiMotion Enter = UiMotion.Pop(0.92f, 0.2f);
        public UiMotion Exit = UiMotion.FadeIn(0.12f);
    }

    [Serializable]
    public sealed class TooltipSettings
    {
        [Tooltip("Шаблон тултипа. Текст — Label с именем text.")]
        public VisualTreeAsset Template;

        [Tooltip("Задержка наведения до показа, с.")]
        [Min(0f)] public float Delay = 0.45f;

        [Tooltip("Зазор между тултипом и элементом, px.")]
        public float Gap = 8f;

        public UiMotion Enter = UiMotion.FadeIn(0.12f);
        public UiMotion Exit = UiMotion.FadeIn(0.08f);
    }

    [Serializable]
    public sealed class FloatingTextSettings
    {
        [Tooltip("Шаблон всплывающего текста. Текст — Label с именем text; центрирование — translate в USS шаблона.")]
        public VisualTreeAsset Template;

        [Tooltip("Слой (AppLayerOrder): World 100 — над миром, под страницами; Notices 600 — поверх интерфейса.")]
        public int Layer = 100;

        [Min(1)] public int Capacity = 32;
        [Min(0.1f)] public float Lifetime = 1f;

        [Tooltip("Подъём за жизнь, px.")]
        public float Rise = 60f;

        public Ease RiseEase = Ease.OutCubic;

        [Tooltip("Доля жизни, после которой текст начинает гаснуть.")]
        [Range(0f, 1f)] public float FadeStart = 0.6f;

        [Tooltip("Масштаб в момент появления. 1 — без «попа».")]
        public float PopScale = 1.3f;

        [Min(0f)] public float PopTime = 0.12f;

        [Tooltip("Классы вариантов: индекс в Spawn → класс на элементе (урон, лечение, крит).")]
        public string[] Variants = Array.Empty<string>();
    }
}
