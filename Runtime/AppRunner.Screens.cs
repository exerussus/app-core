using System;
using Cysharp.Threading.Tasks;
using UnityEngine;
using UnityEngine.UIElements;
using Cursor = UnityEngine.Cursor;
using Exerussus.AppCore.Internal;
using Exerussus.AppCore.Screens;

namespace Exerussus.AppCore
{
    /// <summary>
    /// Скрины: экран загрузки, ошибка, крит. Строки реестра; управление — только через раннер.
    /// </summary>
    public partial class AppRunner
    {
        private ScreenHost _loading;
        private ScreenHost _error;
        private ScreenHost _critical;

        private bool _isForceScreen;

        // Экран поднял сам SetForceScreen(true). Нет — экран уже держал бут или переход, и парный false его не снимает.
        private bool _forceRaised;

        // Экран бута снят проектом (SetForceScreen(false) без включения) ради попапа-гейта.
        private bool _bootScreenLowered;

        // Номер удержания: по нему видно, поднял ли его колбэк, который упал (ReleaseHoldOf).
        private int _holdNumber;
        private int _holdAsks;   // все просьбы об удержании, и поверх уже включённого

        private readonly ListenerList _errorDismissed = new();

        /// <summary>Закрыта ошибка, показанная <see cref="ShowError"/>.</summary>
        public event Action OnErrorDismissed
        {
            add => _errorDismissed.Add(value);
            remove => _errorDismissed.Remove(value);
        }

        /// <summary>
        /// Что делать по кнопке выхода критического скрина и аварийного оверлея. Пусто — выход из приложения
        /// (в редакторе — остановка Play).
        /// </summary>
        public Action CriticalQuit { get; set; }

        /// <summary>Виден ли экран загрузки (логическое состояние: куда экран идёт, а не что видно во время затухания).</summary>
        public bool IsLoadingScreenVisible => IsScreenVisible;

        private bool IsScreenVisible => _loading != null && _loading.IsVisible;

        // Экран на деле закрывает смену страниц (а не ждёт порога SetForceScreen).
        private bool IsScreenCovering => _loading != null && _loading.IsCovering;

        private void CreateScreens()
        {
            _loading = CreateScreen(ScreenKind.Loading);
            _error = CreateScreen(ScreenKind.Error);
            _critical = CreateScreen(ScreenKind.Critical);

            if (_error != null) _error.Dismissed = RaiseErrorDismissed;
            if (_loading != null) _loading.Changed = RefreshCover;
            if (_error != null) _error.Changed = RefreshCover;
            if (_critical != null) _critical.Changed = RefreshCover;
        }

        // Выключенный скрин не создаётся. Пустая строка (реестр не синхронизирован) — код-фолбэк по тем же именам.
        private ScreenHost CreateScreen(ScreenKind kind)
        {
            var row = navigationSettings.GetScreen(kind);
            return row.Off ? null : new ScreenHost(this, kind, row);
        }

        /// <summary>Монтирует скрины до старта бут-машины, а не при первом показе. Порядок — порядок в слое.</summary>
        private void MountScreens()
        {
            MountScreen(_loading);
            MountScreen(_error);
            MountScreen(_critical);
        }

        private void MountScreen(ScreenHost screen)
        {
            if (screen == null) return;

            // Сбой одного скрина не лишает приложение остальных: сломанная загрузка не должна унести с собой крит.
            try { screen.Mount(_screensLayer); }
            catch (Exception e)
            {
                Debug.LogError($"[AppCore] Скрин {screen.Kind} не смонтирован. Причина ниже.", this);
                Debug.LogException(e, this);
                if (!screen.IsMounted) return;
            }

            RegisterSafeArea(screen.View);
        }

        /// <summary>
        /// Прогресс на экране загрузки: 0..1, меньше нуля — неизвестен (кольцо крутится). Статус — строка или ключ «^»,
        /// пусто — подпись скрыта. Каждый новый показ экрана сбрасывает прогресс в «неизвестен»; на буте его ведёт раннер.
        /// </summary>
        public void SetLoadingProgress(float progress, string status = null)
        {
            TouchLoading(progress, status);   // загрузка движется — ни вход страницы, ни шаг бута не завис
            _loading?.SetProgress(progress, status);
        }

        private void ReleaseScreens()
        {
            _loading?.Release();
            _error?.Release();
            _critical?.Release();
        }

        private UniTask ShowScreen(bool instant = false) => _loading != null ? _loading.ShowLoading(instant) : UniTask.CompletedTask;

        private UniTask HideScreen() => _loading != null ? _loading.HideLoading() : UniTask.CompletedTask;

        /// <summary>Показывает закрываемую ошибку. Без скрина ошибки — только лог.</summary>
        public void ShowError(string message)
        {
            // Перезапуск отменил запросы и сам же вызвал эту ошибку: показывать её поверх его экрана некому.
            if (IsStopping)
            {
                Debug.LogWarning($"[AppCore] ShowError во время перезапуска не показан: {message}");
                return;
            }

            // Крит выше ошибки в слое: поверх крита ошибка видна не будет, и фокус её кнопке не нужен.
            if (_error != null) _error.ShowError(message, !IsCriticalVisible);
            else Debug.LogError($"[APP] ShowError без скрина ошибки: {message}");
        }

        private void RaiseErrorDismissed() => _errorDismissed.Invoke();

        /// <summary>
        /// Показывает критический скрин (перезапуск или выход). Без скрина — аварийный оверлей ядра.
        /// </summary>
        /// <param name="message">Сообщение или ключ «^».</param>
        /// <param name="canReboot">Показывать ли перезапуск.</param>
        /// <param name="onReboot">
        /// Свой перезапуск. Пусто — <see cref="Restart"/> с причиной <see cref="RestartReason.Critical"/>. Перед своим
        /// перезапуском крит прячется: дальше экраном распоряжается проект. Бросил исключение — крит возвращается.
        /// </param>
        public void ShowCritical(string message, bool canReboot = true, Action onReboot = null) =>
            ShowCritical(message, (string)null, canReboot, onReboot);

        /// <summary>
        /// Критический скрин с подробностями: текст исключения виден в элементе <c>details</c> только в редакторе и
        /// dev-сборке.
        /// </summary>
        public void ShowCritical(string message, Exception exception, bool canReboot = true, Action onReboot = null) =>
            ShowCritical(message, exception?.ToString(), canReboot, onReboot);

        private void ShowCritical(string message, string details, bool canReboot, Action onReboot)
        {
            if (IsStopping)
            {
                Debug.LogWarning($"[AppCore] ShowCritical во время перезапуска не показан: {message}");
                return;
            }

            _offer = null;   // крит проекта: конец загрузки его уже не прячет
            _coverOffered = false;

            _bootErrorShown = false;
            var reboot = onReboot == null ? (Action)RestartFromCritical : () =>
            {
                HideCriticalNow();

                // Крит часто показывают поверх зависшей загрузки: пока переход ждёт её, навигация проекта из onReboot
                // отбрасывалась бы. Сам переход не обрываем — проект мог восстановить связь, которой он ждёт.
                YieldEnterHooks();
                var hold = _holdAsks;
                var page = _currentPage;
                var changing = _isChangingPage;
                try
                {
                    onReboot();

                    // Удержание экрана поднимала загрузка, из-за сбоя которой и показали крит: проект уходит на другую страницу, и
                    // снять его уже некому. Поднятое самим onReboot остаётся.
                    if (_isForceScreen && _holdAsks == hold && !IsStopping &&
                        (_currentPage != page || (_isChangingPage && (!changing || _hasPendingPage))))
                    {
                        if (_isChangingPage) DropForceScreen();   // экран снимет переход
                        else SetForceScreen(false);
                    }
                }
                catch (Exception e)
                {
                    // Перезапуск проекта не удался: без крита пользователь остался бы в сломанном приложении без выхода.
                    Debug.LogException(e, this);
                    if (!IsStopping) ShowCritical(message, details, canReboot, onReboot);
                }

                RestoreBootError();
            };

            // Скрин выключен или не собрался — аварийный оверлей с теми же кнопками.
            if (_critical == null || (_uiBuilt && !_critical.IsMounted))
            {
                ShowBootErrorOverlay(message, canReboot, reboot);
                return;
            }

            _critical.ShowCritical(message, details, canReboot, reboot, QuitFor(canReboot));
        }

        /// <summary>Прячет критический скрин или заменивший его аварийный оверлей (восстановление после сбоя).</summary>
        /// <remarks>
        /// Крит упавшего бута не снимается: продолжать загрузку некому, и без него остался бы вечный экран загрузки. Из него
        /// ведут только перезапуск и выход.
        /// </remarks>
        public void HideCritical()
        {
            if (_bootState == Boot.BootState.Failed && !IsStopping)
            {
                RestoreBootError();
                return;
            }

            HideCriticalNow();
        }

        private void HideCriticalNow()
        {
            _offer = null;
            _coverOffered = false;
            _critical?.HideNow();
            HideBootErrorOverlay();
        }

        // Крит, который сейчас на экране, — сообщение раннера об упавшем (или остановленном) буте.
        private bool _bootErrorShown;

        /// <summary>Бут упал, а на экране чужой крит или ничего: возвращается крит бута.</summary>
        private void RestoreBootError()
        {
            if (_bootState != Boot.BootState.Failed || IsStopping || (_bootErrorShown && IsCriticalVisible)) return;
            HideCriticalNow();
            ShowBootError(string.IsNullOrEmpty(_bootFailReason) ? "Неизвестная ошибка загрузки" : _bootFailReason);
        }

        /// <summary>
        /// Выход для крита. В WebGL <c>Application.Quit</c> ничего не делает: кнопка без своего <see cref="CriticalQuit"/>
        /// обещала бы то, чего нет, — остаётся «Перезапустить».
        /// </summary>
        private Action QuitFor(bool canReboot)
        {
            if (CriticalQuit != null) return CriticalQuit;
#if UNITY_WEBGL && !UNITY_EDITOR
            if (canReboot) return null;
#endif
            return DefaultQuit;
        }

        /// <summary>Критическая ошибка бута: скрин, а при его отсутствии или сбое — аварийный оверлей.</summary>
        private void ShowBootError(string reason)
        {
            _bootErrorShown = true;

            // Скрин теперь у упавшего бута: предложение перезапуска, показанное в нём раньше, больше никто не отзовёт.
            _offer = null;
            _coverOffered = false;

            // Не смонтированный крит отложил бы показ навсегда — тогда оверлей.
            if (_critical != null && _critical.IsMounted)
            {
                try
                {
                    _critical.ShowCritical(reason, _bootFailDetails, allowRebootOnFail, RestartFromCritical, QuitFor(allowRebootOnFail));
                    return;
                }
                catch (Exception e)
                {
                    Debug.LogException(e);
                    if (_critical.IsVisible) return;   // скрин на экране и с кнопками — закрывать его оверлеем нельзя
                }
            }

            ShowBootErrorOverlay(reason, allowRebootOnFail, RestartFromCritical);
        }

        private void RestartFromCritical() => Restart(RestartReason.Critical);

        private static void DefaultQuit()
        {
#if UNITY_EDITOR
            UnityEditor.EditorApplication.isPlaying = false;
#else
            Application.Quit();
#endif
        }

        /// <summary>
        /// Закрыть кадр экраном загрузки сразу (без порога показа) и дождаться, пока он поднимется: для смены картинки
        /// внутри страницы (переход между мирами, сцена в сцене) — сначала закрыть, потом грузить, потом снять
        /// <see cref="ReleaseCover"/>. Держит экран, как <see cref="SetForceScreen"/>: снятие учитывает минимум показа из
        /// реестра, навигация посреди закрытия экран не снимает.
        /// </summary>
        public async UniTask RaiseCover()
        {
            if (_isRestarting || _loading == null) return;
            _holdAsks++;
            if (!_isForceScreen)
            {
                _isForceScreen = true;
                _coverDropped = false;
                _holdNumber++;
                _forceRaised = _loading.IsMounted && !_loading.IsVisible;
            }

            // Экран уже закрывает кадр (второй вызов) — показ не начинаем заново: он открыл бы кадр на время анимации.
            if (_forceRaised && !IsScreenCovering) await _loading.ShowLoading(false);

            // Экран поднимает кто-то другой (переход, второй вызов) — дождаться, пока он закроет кадр.
            await _loading.WaitShown();
        }

        /// <summary>Снять экран, поднятый <see cref="RaiseCover"/> (то же, что выключить удержание).</summary>
        public void ReleaseCover() => SetForceScreen(false);

        /// <summary>
        /// Держать экран загрузки поднятым независимо от навигации (длинная загрузка проекта). Выключение прячет экран,
        /// если его не держит переход, который ещё не открыл новую страницу. Пара «включить — выключить» поверх экрана, который уже держал бут или переход, его не
        /// снимает: снимет владелец. Одно выключение без включения снимает и экран бута — так из
        /// <c>Initialize</c> сервиса и из <c>OnActivate</c>/<c>OnShow</c> страницы показывают попап-гейт (попапы ниже скринов).
        /// </summary>
        public void SetForceScreen(bool isEnabled)
        {
            if (_isRestarting) return;

            // Экран бута сняли под попап-гейт, теперь его возвращают: он снова принадлежит буту, а не удержанию, которое после
            // старта снять было бы некому.
            if (isEnabled && _bootScreenLowered && !_isForceScreen && !IsAppReady && !_isChangingPage)
            {
                _bootScreenLowered = false;
                ShowScreen().Forget(LogFault);
                return;
            }

            var wasForced = _isForceScreen;
            _isForceScreen = isEnabled;
            if (isEnabled) _holdAsks++;
            if (_loading == null) return;

            if (isEnabled)
            {
                if (wasForced) return;

                // Долгая загрузка проекта может оказаться быстрой — экран появляется только после порога из реестра.
                _coverDropped = false;
                _holdNumber++;
                _forceRaised = _loading.IsMounted && !_loading.IsVisible;
                if (_forceRaised) _loading.ShowLoading(false, true).Forget(LogFault);
                return;
            }

            var raised = _forceRaised;
            _forceRaised = false;
            if (wasForced && !raised) return;
            if (!wasForced && !IsAppReady && !_isChangingPage && _loading.IsVisible)
            {
                _bootScreenLowered = true;
                _gateSeen = false;
            }

            // Новая страница уже под экраном и сама просит его снять (ждёт ответа в попапе) — держать его дальше значило
            // бы ждать ответа, которого пользователь дать не может.
            if (!_loading.IsVisible) return;
            if (!_isChangingPage || _enteringPage) _loading.HideLoading().Forget(LogFault);
            else _coverDropped = true;   // прежняя страница ещё уходит: экран снимется, как только откроется новая
        }

        /// <summary>Удержание снято без показа: экран дальше снимет тот, кто его держит.</summary>
        private void DropForceScreen()
        {
            _isForceScreen = false;
            _forceRaised = false;
        }

        // ------------------------------------------------------------------ ввод под скринами

        private VisualElement _focusBeforeCover;
        private bool _cursorFreed;
        private CursorLockMode _cursorLock;
        private bool _cursorVisible;

        private bool IsErrorVisible => _error != null && _error.IsVisible;
        private bool IsCriticalVisible => (_critical != null && _critical.IsVisible) || _bootOverlay != null;

        /// <summary>Верхний скрин, закрывающий приложение; <c>null</c> — страница и попапы открыты.</summary>
        private VisualElement TopCover()
        {
            if (_bootOverlay != null) return _bootOverlay;
            if (_critical != null && _critical.IsVisible) return _critical.View.Root;
            if (IsErrorVisible) return _error.View.Root;
            return IsScreenOnDisplay ? _loading.View.Root : null;
        }

        // Экран загрузки закрывает ввод, пока он на экране: уже попросили снять, но он ещё держит минимум показа или гаснет —
        // мышь под него не проходит, и клавиатура с «назад» не должны действовать вслепую.
        private bool IsScreenOnDisplay => _loading != null && _loading.IsOnDisplay;

        /// <summary>«Назад» сверху: крит и закрывший кадр экран загрузки его поглощают, ошибка — закрывается.</summary>
        private bool HandleBackOnScreens()
        {
            if (IsCriticalVisible) return true;
            if (IsErrorVisible)
            {
                _error.Dismiss();
                return true;
            }

            return IsScreenOnDisplay;
        }

        /// <summary>
        /// Скрин показан или спрятан: фокус уходит с того, что под ним (иначе Enter и геймпад жали бы кнопку вслепую), и
        /// возвращается; кнопки ошибки и крита доступны мышью и поверх страницы с захваченным курсором.
        /// </summary>
        private void RefreshCover()
        {
            var cover = TopCover();
            var focus = _root?.panel?.focusController;

            if (cover != null)
            {
                CloseDropdowns();
                if (focus?.focusedElement is VisualElement focused && !cover.Contains(focused) && !IsAboveScreens(focused))
                {
                    if (!IsInScreens(focused)) _focusBeforeCover = focused;   // фокус новой страницы главнее фокуса прежней

                    // Потеря фокуса синхронно зовёт обработчики проекта: их сбой не вправе оборвать показ экрана.
                    try { focused.Blur(); }
                    catch (Exception e) { Debug.LogException(e); }
                }
            }
            else if (_focusBeforeCover != null)
            {
                var back = _focusBeforeCover;
                _focusBeforeCover = null;

                // Фокус ещё может числиться за кнопкой только что спрятанного скрина: движок снимет его лишь при раскладке.
                if (IsOnDisplay(back) && (focus?.focusedElement is not VisualElement now || IsInScreens(now))) TryFocus(back);
            }

            var needsCursor = !_isRestarting && (IsErrorVisible || IsCriticalVisible || _modal != null);
            if (needsCursor && !_cursorFreed)
            {
                _cursorFreed = true;
                _cursorLock = AppCursor.Lock;
                _cursorVisible = AppCursor.Visible;
                AppCursor.Set(CursorLockMode.None, true);
            }
            else if (!needsCursor && _cursorFreed)
            {
                _cursorFreed = false;
                AppCursor.Set(_cursorLock, _cursorVisible);
            }
        }

        /// <summary>Элемент на панели и не спрятан вместе с предком (прежней страницей, закрытым попапом).</summary>
        private static bool IsOnDisplay(VisualElement element)
        {
            if (element.panel == null) return false;
            for (var e = element; e != null; e = e.hierarchy.parent)
                if (e.style.display == DisplayStyle.None || e.resolvedStyle.display == DisplayStyle.None) return false;
            return true;
        }

        private static void TryFocus(VisualElement element)
        {
            try { element.Focus(); }
            catch (Exception e) { Debug.LogException(e); }
        }

        /// <summary>
        /// Курсор, которого хочет приложение. Пока его держит ошибка, крит, окно подтверждения или консоль — применится, когда
        /// они закроются. Освободить курсор под открытой консолью можно только так: записи <c>Cursor</c> напрямую она не видит.
        /// </summary>
        public void SetCursor(CursorLockMode lockState, bool visible)
        {
            if (_cursorFreed)
            {
                _cursorLock = lockState;
                _cursorVisible = visible;
                return;
            }

            AppCursor.Set(lockState, visible);
        }

        private bool IsAboveScreens(VisualElement element) => IsAboveLayer(element, Layers.AppLayerOrder.Screens);

        /// <summary>Элемент раннера, закрытый скринами: не сам скрин и не слой над ними.</summary>
        internal bool IsUnderScreens(VisualElement element) =>
            _root != null && _root.Contains(element) && !IsInScreens(element) && !IsAboveScreens(element);

        /// <summary>Элемент лежит в слое выше этого порядка: там ввод уже не наш.</summary>
        internal bool IsAboveLayer(VisualElement element, int order)
        {
            for (var i = 0; i < LayerCount; i++)
                if (LayerAt(i).Order > order && LayerAt(i).Root.Contains(element)) return true;
            return false;
        }

        /// <summary>Поверх элемента встали скрин, модальное окно или попап: начатый на нём жест пользователь уже не ведёт.</summary>
        /// <param name="popups">
        /// Считать ли закрытым попапом: предмет, который сам везут на открытую панель-попап, закрыт им, но это и есть его цель.
        /// </param>
        internal bool IsBlocked(VisualElement element, bool popups = true)
        {
            if (element?.panel == null || _root == null || !_root.Contains(element)) return false;   // своя панель проекта
            var cover = TopCover();
            if (cover != null) return !cover.Contains(element) && !IsAboveScreens(element);
            if (_modal != null) return !_modal.Contains(element) && !IsAboveLayer(element, Layers.AppLayerOrder.Modal);
            return popups && IsUnderPopup(element);
        }

        /// <summary>Приложение закрыто скрином: загрузкой, ошибкой, критом.</summary>
        internal bool IsCovered => TopCover() != null;

        // Модальное окно UI-набора: клавиатура и геймпад под него не проходят.
        private VisualElement _modal;
        private Action _focusModal;
        private Func<bool> _modalBack;

        /// <param name="back">«Назад» для окна: спрашивается раньше всех перехватчиков — окно выше всего, кроме скринов.</param>
        internal void SetModal(VisualElement root, Action focus, Func<bool> back = null)
        {
            if (root != null && _modal == null && _root?.panel?.focusController?.focusedElement is VisualElement focused
                && _root.Contains(focused) && !root.Contains(focused) && !IsInScreens(focused)) _focusBeforeModal = focused;

            var closed = root == null ? _modal : null;
            _modal = root;
            _focusModal = focus;
            _modalBack = back;
            RefreshCover();   // окно ждёт ответа: на странице с захваченным курсором мышью его иначе не нажать
            if (closed != null) ReturnFocusFromModal(closed);
        }

        private VisualElement _focusBeforeModal;

        private void ReturnFocusFromModal(VisualElement modal)
        {
            var back = _focusBeforeModal;
            _focusBeforeModal = null;
            if (back == null || IsStopping || !IsOnDisplay(back)) return;

            // Поверх окна встал скрин: фокус вернёт он.
            if (IsCovered)
            {
                _focusBeforeCover = back;
                return;
            }

            if (IsUnderPopup(back)) return;
            if (_root.panel?.focusController?.focusedElement is VisualElement now && !modal.Contains(now)) return;   // уже занят
            TryFocus(back);
        }

        /// <summary>Клавиатура и геймпад: под закрывающим скрином навигация не действует.</summary>
        private void SetupCoverGate(VisualElement root)
        {
            // На корне панели, а не раннера: без фокуса событие приходит корню панели и до раннера не спускается.
            root.RegisterCallback<AttachToPanelEvent>(e => { if (_root == root) HookGate(e.destinationPanel?.visualTree); });
            root.RegisterCallback<DetachFromPanelEvent>(_ => { if (_root == root) HookGate(null); });
            HookGate(root.panel?.visualTree);
        }

        private VisualElement _gateRoot;

        private void HookGate(VisualElement panelRoot)
        {
            if (_gateRoot == panelRoot) return;

            if (_gateRoot != null)
            {
                _gateRoot.UnregisterCallback<NavigationSubmitEvent>(GateNavigation, TrickleDown.TrickleDown);
                _gateRoot.UnregisterCallback<NavigationMoveEvent>(GateNavigation, TrickleDown.TrickleDown);
                _gateRoot.UnregisterCallback<NavigationCancelEvent>(GateNavigation, TrickleDown.TrickleDown);
            }

            _gateRoot = panelRoot;
            if (panelRoot == null) return;
            panelRoot.RegisterCallback<NavigationSubmitEvent>(GateNavigation, TrickleDown.TrickleDown);
            panelRoot.RegisterCallback<NavigationMoveEvent>(GateNavigation, TrickleDown.TrickleDown);
            panelRoot.RegisterCallback<NavigationCancelEvent>(GateNavigation, TrickleDown.TrickleDown);
        }

        private bool IsInScreens(VisualElement element) =>
            (_loading?.View.Root?.Contains(element) ?? false) || (_error?.View.Root?.Contains(element) ?? false) ||
            (_critical?.View.Root?.Contains(element) ?? false);

        private void GateNavigation(EventBase evt)
        {
            if (evt.target is not VisualElement target) return;
            if (target != _gateRoot && !_root.Contains(target)) return;   // чужая вёрстка на той же панели

            var cover = TopCover();
            if (cover == null)
            {
                if (_modal != null)
                {
                    if (_modal.Contains(target) || IsAboveLayer(target, Layers.AppLayerOrder.Modal)) return;
                    evt.StopImmediatePropagation();
                    _root.panel?.focusController?.IgnoreEvent(evt);
                    _focusModal?.Invoke();
                    return;
                }

                // Под открытым попапом: вслепую кнопка страницы не нажимается, фокус уходит в попап. Без фокуса движение
                // начинается с него же, а не с угла панели.
                if (evt is NavigationCancelEvent || _popupCount == 0) return;
                if (target != _gateRoot ? !IsUnderPopup(target) : evt is not NavigationMoveEvent) return;
                var root = _roots[PeekPopup()];
                if (!FocusFirstButton(root) && !FocusFirst(root) && (target == _gateRoot || evt is NavigationMoveEvent)) return;
                evt.StopImmediatePropagation();
                _root.panel?.focusController?.IgnoreEvent(evt);
                return;
            }

            if (cover.Contains(target) || IsAboveScreens(target)) return;

            // Фокуса нет — событие пришло корню панели: пусть движение выберет кнопку самого скрина, а не страницы.
            evt.StopImmediatePropagation();
            _root.panel?.focusController?.IgnoreEvent(evt);

            // Ошибка и крит без фокуса (кликнули мимо кнопки): первое же нажатие возвращает его их кнопке.
            var focused = _bootOverlay == null && (_critical != null && _critical.IsVisible ? _critical.FocusDefault() : IsErrorVisible && _error.FocusDefault());
            if (!focused && (IsCriticalVisible || IsErrorVisible)) FocusFirstButton(cover);
        }

        // Аварийный оверлей и скрины с кнопками вне договора имён: иначе ловушка держала бы клавиатуру и геймпад взаперти.
        private static bool FocusFirstButton(VisualElement cover)
        {
            Button first = null;
            cover?.Query<Button>().ForEach(b =>
            {
                if (first == null && b.canGrabFocus && b.enabledInHierarchy && IsOnDisplay(b)) first = b;
            });
            if (first == null) return false;
            TryFocus(first);
            return true;
        }

        // Попап без кнопок: переключатель, ползунок, поле, карточка с действием.
        private static bool FocusFirst(VisualElement cover)
        {
            VisualElement first = null;
            cover?.Query<VisualElement>().ForEach(e =>
            {
                if (first == null && e.canGrabFocus && e.enabledInHierarchy && IsOnDisplay(e)) first = e;
            });
            if (first == null) return false;
            TryFocus(first);
            return true;
        }

        // ------------------------------------------------------------------ выпадающие меню

        /// <summary>
        /// Раскрытый список поля живёт в корне панели, поверх скринов, и не знает, что его страницу или попап спрятали: он
        /// остался бы над новой страницей или критом и забрал первое нажатие. Закрывается он сам, когда его поле отсоединяют,
        /// поэтому здесь снимается только само меню.
        /// </summary>
        private bool CloseDropdowns()
        {
            var tree = _root?.panel?.visualTree;
            if (tree == null) return false;

            var closed = false;
            for (var i = tree.childCount - 1; i >= 0; i--)
            {
                if (i >= tree.childCount) continue;
                var child = tree[i];
                if (child == _root || child.Contains(_root) || !child.ClassListContains(GenericDropdownMenu.ussClassName)) continue;
                try
                {
                    // Штатный путь — «отмена» самому меню: оно закрывается и снимает своё состояние с поля. Изнутри чужого
                    // события она встала бы в очередь — тогда меню просто снимается.
                    using (var cancel = NavigationCancelEvent.GetPooled())
                    {
                        var content = child.Q<ScrollView>()?.contentContainer ?? child;
                        cancel.target = content;
                        content.SendEvent(cancel);
                    }

                    child.RemoveFromHierarchy();
                }
                catch (Exception e) { Debug.LogException(e); }
                closed = true;
            }

            return closed;
        }
    }
}
