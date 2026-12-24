using System;
using System.Threading;
using Cysharp.Threading.Tasks;
using UnityEngine;
using UnityEngine.UIElements;
using Exerussus.AppCore.Localization;
using Exerussus.AppCore.Navigation;

namespace Exerussus.AppCore.Views
{
    /// <summary>
    /// Общая основа контроллеров вью: страниц, попапов, фрагментов. Обычный класс, не MonoBehaviour.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Контроллер создаётся сгенерированной фабрикой (<see cref="AppControllers"/>) на шаге бута InitializingCore и там
    /// же получает инъекции <c>[Inject]</c>. Вёрстки у него ещё нет: она появляется при первом монтировании, тогда же
    /// вызываются <see cref="BindElements"/> и <see cref="Initialize"/>.
    /// </para>
    /// <para>
    /// Сериализуемого состояния у контроллера нет. Настройки и ссылки на ассеты — <c>ScriptableObject</c> в
    /// <c>AppRunner.sharedObjects</c>, получаемый через <c>[Inject]</c>. Кадр — через <see cref="IViewTick"/>.
    /// </para>
    /// </remarks>
    public abstract class AppViewController
    {
        private readonly MountScope _mountScope = new();
        private LocBinder _text;
        private VisualElement _root;
        private VisualElement _full;
        private VisualElement _safe;

        /// <summary>Раннер приложения. Проставляется до инъекций.</summary>
        public AppRunner Runner { get; internal set; }

        /// <summary>Слот вью в таблице раннера.</summary>
        internal int Slot { get; set; }

        /// <summary>Вид вью.</summary>
        public abstract ViewKind Kind { get; }

        /// <summary>Строковый id вью из реестра.</summary>
        public string ViewId => Runner != null ? Runner.IdOfSlot(Slot) : null;

        /// <summary>Корень вью. <c>null</c>, пока вёрстка не смонтирована.</summary>
        public VisualElement Root => _root;

        /// <summary>Слой полноэкранной вёрстки. <c>null</c>, если его нет.</summary>
        public VisualElement FullRoot => _full;

        /// <summary>Слой безопасной зоны. <c>null</c>, если его нет.</summary>
        public VisualElement SafeRoot => _safe;

        /// <summary>
        /// Тексты вью: ключи «^» вёрстки уже переведены и сменятся вместе с языком. Строки из кода —
        /// <c>Text.Set(label, "^KEY", args)</c>. При выключенной локализации ставит текст как есть, а повторный вызов с
        /// теми же аргументами по-прежнему ничего не стоит.
        /// </summary>
        protected LocBinder Text
        {
            get
            {
                if (_text != null) return _text;
                if (_ownText != null) return _ownText;

                // Локализация выключена, раннер биндера не завёл. Свой — на время вёрстки: общая пустышка не помнит
                // прошлых аргументов и собирала бы строку на каждый вызов из Tick.
                return _root != null ? _ownText = new LocBinder(Runner) : LocBinder.Passthrough;
            }
        }

        private LocBinder _ownText;

        /// <summary>Привязанные элементы вью. Переопределяется сгенерированным <c>.Elements.cs</c>.</summary>
        protected internal virtual string[] ElementNames => null;

        /// <summary>Привязка именованных элементов. Переопределяется сгенерированным <c>.Elements.cs</c>.</summary>
        protected virtual void BindElements(in ViewElements elements) { }

        /// <summary>При монтировании вёрстки, после инъекций и привязки элементов.</summary>
        public virtual void Initialize() { }

        /// <summary>
        /// Язык сменился, тексты вёрстки и заданные через <see cref="Text"/> уже пересобраны. Переопределяется,
        /// если контроллер собирает строки сам (списки, форматирование).
        /// </summary>
        protected virtual void OnLanguageChanged() { }

        /// <summary>Вёрстка сносится. Вызывается до освобождения подписок из <see cref="Track"/>, элементы ещё доступны.</summary>
        protected virtual void OnUnmount() { }

        /// <summary>
        /// Закрепляет подписку за вёрсткой: она освободится, когда вёрстка будет снесена (сразу после
        /// <see cref="OnUnmount"/>). Подписки из <see cref="Initialize"/> отдаются сюда — тогда повторное
        /// монтирование не копит их.
        /// </summary>
        protected void Track(IDisposable subscription) => _mountScope.Track(subscription);

        /// <summary>Токен, отменяемый при сносе вёрстки.</summary>
        protected CancellationToken MountToken => _mountScope.Token;

        // ------------------------------------------------------------------ фрагменты своего вью

        /// <summary>
        /// Разворачивает фрагмент этого вью в хосте. Хост — из аргумента, иначе из реестра, иначе единственный хост вью.
        /// </summary>
        public UniTask ShowFragment(FragmentId fragment, string hostId = null) =>
            Runner != null ? Runner.ShowFragmentIn(Slot, fragment, hostId) : UniTask.CompletedTask;

        /// <inheritdoc cref="ShowFragment(FragmentId,string)"/>
        public UniTask ShowFragment(string fragmentId, string hostId = null)
        {
            if (Runner == null) return UniTask.CompletedTask;
            if (Runner.TryFindFragment(fragmentId, out var id)) return Runner.ShowFragmentIn(Slot, id, hostId);

            Debug.LogError($"[AppCore] Фрагмент \"{fragmentId}\" не найден в реестре.");
            return UniTask.CompletedTask;
        }

        /// <summary>Скрывает то, что показано в хосте этого вью.</summary>
        public UniTask HideFragment(string hostId = null) =>
            Runner != null ? Runner.HideFragmentIn(Slot, hostId) : UniTask.CompletedTask;

        /// <summary>Что сейчас показано в хосте этого вью. <see cref="FragmentId.None"/> — ничего.</summary>
        public FragmentId GetShownFragment(string hostId = null) =>
            Runner != null ? Runner.GetShownFragmentIn(Slot, hostId) : FragmentId.None;

        // ------------------------------------------------------------------ для раннера

        internal void AttachMount(ViewRoot view, LocBinder text)
        {
            _root = view.Root;
            _full = view.Full;
            _safe = view.Safe;
            _text = text;
        }

        internal void Setup(in ViewElements elements)
        {
            _mountScope.Begin();
            BindElements(elements);
            Initialize();
        }

        internal void NotifyLanguageChanged()
        {
            try { OnLanguageChanged(); }
            catch (Exception e) { Debug.LogException(e); }
        }

        /// <summary>Снос вёрстки: <see cref="OnUnmount"/>, затем отмена токена и подписок. Идемпотентно.</summary>
        internal void ReleaseMount()
        {
            if (!_mountScope.IsMounted) return;

            try { OnUnmount(); }
            catch (Exception e) { Debug.LogException(e); }

            _mountScope.Release(Runner);

            _root = null;
            _full = null;
            _safe = null;
            _text = null;
            _ownText?.Dispose();
            _ownText = null;
        }

        /// <summary>Разборка раннера: вью так и не смонтировали, но подписки и токен оно уже взять могло.</summary>
        internal void ReleaseUnmounted()
        {
            if (!_mountScope.IsMounted) _mountScope.Release(Runner);
        }
    }
}
