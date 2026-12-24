using Exerussus.AppCore.Services;
using Exerussus.DI;
using UnityEngine;

namespace Exerussus.AppCore.UI
{
    /// <summary>
    /// Точка подключения UI-сервисов к приложению. Один сервис AppCore владеет тостами, подтверждениями,
    /// тултипами, всплывающим текстом и удержаниями и тикает их одним проходом.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Подключение: экземпляр в реестре сервисов проекта, ассет <see cref="UiSettings"/> — в «Shared Objects»
    /// раннера. Каждый сервис регистрируется в DI под своим типом: контроллер просит ровно то, что использует
    /// (<c>[Inject] ToastService</c>).
    /// </para>
    /// <para>
    /// Замена реализации — наследник с переопределёнными фабриками <c>Create…</c>. Сервисы без шаблона в
    /// настройках не поднимаются: первый вызов пишет в лог, какой командой их создать.
    /// </para>
    /// </remarks>
    public class AppUiService : IAppService, IAppServiceTick
    {
        public AppRunner Runner { get; private set; }
        public UiSettings Settings { get; private set; }

        public ToastService Toasts { get; private set; }
        public ConfirmService Confirms { get; private set; }
        public TooltipService Tooltips { get; private set; }
        public FloatingTextService FloatingTexts { get; private set; }
        public HoldService Holds { get; private set; }
        public UiInputGate InputGate { get; private set; }

        public void OnInject(DependenciesContainer container)
        {
            Runner = container.Get<AppRunner>();

            if (!container.TryGet<UiSettings>(out var settings) || settings == null)
            {
                Debug.LogWarning("[AppCore.UI] Нет UiSettings в «Shared Objects» раннера — сервисы UI без шаблонов. Создайте: nexus ui.scaffold all.");
                settings = ScriptableObject.CreateInstance<UiSettings>();
            }

            Settings = settings;

            Toasts = CreateToasts();
            Confirms = CreateConfirms();
            Tooltips = CreateTooltips();
            FloatingTexts = CreateFloatingTexts();
            Holds = CreateHolds();
            InputGate = CreateInputGate();

            // Раннер уже зарегистрировал сервис по фактическому типу; наследнику нужен ещё и базовый ключ.
            if (GetType() != typeof(AppUiService)) container.Add(typeof(AppUiService), this);
            container.Add(typeof(ToastService), Toasts);
            container.Add(typeof(ConfirmService), Confirms);
            container.Add(typeof(TooltipService), Tooltips);
            container.Add(typeof(FloatingTextService), FloatingTexts);
            container.Add(typeof(HoldService), Holds);
            container.Add(typeof(UiInputGate), InputGate);
        }

        /// <summary>Слои, пулы и хранилища эффектов — до старта: после этого показ не аллоцирует.</summary>
        public void PreInitialize()
        {
            UiFx.Warm(Settings.EffectsCapacity);
            Toasts.Warm();
            Confirms.Warm();
            Tooltips.Warm();
            FloatingTexts.Warm();
        }

        /// <summary>Тик с регистрации сервисов, а не с готовности: окна и тосты бута анимируются и отвечают.</summary>
        public void Tick()
        {
            var dt = Time.unscaledDeltaTime;
            if (Toasts.IsBusy) Toasts.Tick(dt);
            if (Confirms.IsBusy) Confirms.Tick(dt);
            if (Tooltips.IsBusy) Tooltips.Tick(dt);
            if (FloatingTexts.IsBusy) FloatingTexts.Tick(dt);
            if (DragManipulator.AnyDragging) DragManipulator.CancelHidden(Runner);
            if (!Holds.IsBusy) return;

            // Поверх встал скрин, окно подтверждения или попап: удержание того, что под ним, не должно сработать.
            Holds.CancelBlocked(Runner);
            Holds.Tick();
        }

        public void Destroy()
        {
            // Бут мог упасть раньше инъекции этого сервиса: Destroy приходит и такому.
            Toasts?.Release();
            Confirms?.Release();
            Tooltips?.Release();
            FloatingTexts?.Release();
            Holds?.Release();
        }

        protected virtual ToastService CreateToasts() => new(Runner, Settings.Toast);
        protected virtual ConfirmService CreateConfirms() => new(Runner, Settings.Confirm);
        protected virtual TooltipService CreateTooltips() => new(Runner, Settings.Tooltip);
        protected virtual FloatingTextService CreateFloatingTexts() => new(Runner, Settings.FloatingText);
        protected virtual HoldService CreateHolds() => new();
        protected virtual UiInputGate CreateInputGate() => new(Runner, Confirms);
    }
}
