using System;
using System.Collections.Generic;
using Cysharp.Threading.Tasks;
using UnityEngine;
using UnityEngine.UIElements;
using Exerussus.AppCore.Internal;
using Exerussus.AppCore.Navigation;
using Exerussus.AppCore.Views;

namespace Exerussus.AppCore
{
    /// <summary>
    /// Стек попапов: открытие, закрытие и переключение.
    /// </summary>
    public partial class AppRunner
    {
        private bool _isChangingPopup;

        /// <summary>Стек открытых попапов (слоты); вершина — <c>_popupStack[_popupCount - 1]</c>.</summary>
        private int[] _popupStack = Array.Empty<int>();
        private int _popupCount;

        private readonly ListenerList<PopupId> _popupOpened = new();
        private readonly ListenerList<PopupId> _popupClosed = new();

        private Func<bool> _isPopupBusy;

        private enum PopupOp : byte { Open, Switch, Close }

        private struct PopupRequest
        {
            public PopupOp Op;
            public int Slot;
        }

        /// <summary>Запросы, пришедшие посреди операции: исполняются по порядку сразу после неё.</summary>
        private readonly List<PopupRequest> _popupQueue = new(4);

        /// <summary>Попап, чьи колбэки закрытия идут прямо сейчас: снят со стека, но ещё на экране; -1 — нет.</summary>
        private int _closingPopup = -1;

        /// <summary>Попап, получивший <c>OnFocus</c>; -1 — ни один.</summary>
        private int _focusedPopup = -1;

        /// <summary>Навигация закрывает все попапы: новые запросы странице, с которой уходят, не нужны.</summary>
        private bool _closingAllPopups;

        /// <summary>Контроллеры вью созданы. Попап, открытый раньше, стоит одной вёрсткой и получает свой контроллер, как только тот есть.</summary>
        private bool _controllersReady;

        /// <summary>После открытия попапа. Главный поток; упавший подписчик не мешает остальным.</summary>
        public event Action<PopupId> OnPopupOpened
        {
            add => _popupOpened.Add(value);
            remove => _popupOpened.Remove(value);
        }

        /// <summary>После закрытия попапа.</summary>
        public event Action<PopupId> OnPopupClosed
        {
            add => _popupClosed.Add(value);
            remove => _popupClosed.Remove(value);
        }

        /// <summary>Верхний открытый попап. <see cref="PopupId.None"/> — попапов нет.</summary>
        public PopupId TopPopup => _popupCount > 0 ? _views.PopupAt(_popupStack[_popupCount - 1]) : PopupId.None;

        /// <summary>Закрывает верхний попап (если есть) и открывает указанный.</summary>
        /// <remarks>
        /// Попап, уже стоящий наверху, повторно не открывается; попап, открытый ниже по стеку, — отказ с предупреждением.
        /// </remarks>
        public void SwitchPopup(PopupId popup)
        {
            // Перезапуск или разборка: вью и стек уже не живут — запрос молча отбрасывается.
            if (IsStopping) return;
            var slot = SlotOf(popup);
            if (slot < 0)
            {
                Debug.LogError($"Popup {popup} is not exist.");
                return;
            }

            RequestPopup(PopupOp.Switch, slot);
        }

        /// <summary>Открыт ли попап (лежит ли он в стеке).</summary>
        public bool IsActive(PopupId popup)
        {
            var slot = SlotOf(popup);
            return slot >= 0 && IsInPopupStack(slot);
        }

        /// <summary>Открыт ли хотя бы один попап.</summary>
        public bool IsActiveAnyPopup() => _popupCount > 0;

        /// <summary>
        /// Открывает попап поверх стека; новый попап получает фокус. Пока другой попап открывается или закрывается,
        /// запрос ждёт своей очереди; во время смены страницы попапы закрываются все, и запрос отбрасывается.
        /// </summary>
        public void OpenPopup(PopupId popup)
        {
            // Перезапуск или разборка: вью и стек уже не живут — запрос молча отбрасывается.
            if (IsStopping) return;
            var slot = SlotOf(popup);
            if (slot < 0)
            {
                Debug.LogError($"Popup {popup} is not exist.");
                return;
            }

            RequestPopup(PopupOp.Open, slot);
        }

        /// <summary>
        /// Закрывает верхний попап; фокус возвращается предыдущему. Попап ещё открывается — закроется, как только
        /// откроется (зависший <c>OnShow</c> закрытие не держит). Просьбы из кода исполняются по порядку: верхний уже
        /// закрывается — закроется и следующий (повтор в том же кадре — та же просьба). Нажатие в самом попапе и «назад»
        /// относятся к тому попапу, который пользователь видит: второе нажатие двойного клика соседа не закрывает. Закрыть
        /// определённый попап — <see cref="ClosePopup"/>.
        /// </summary>
        public void CloseActivePopup()
        {
            if (IsStopping) return;

            // Нажатие внутри попапа — о нём самом. Попап уже уходит, а в очереди следующий (два вопроса подряд): второе нажатие
            // двойного клика не вправе закрыть вопрос, которого пользователь ещё не видел. О нём — первая просьба нажатия: после
            // неё обработчик уже мог открыть другой попап, и «закрыть» дальше — о том, что получилось.
            if (_pressFrame == Time.frameCount && _pressStamp == _popupRequests)
            {
                // Попап, чью кнопку держали, успели закрыть без пользователя: отпустил он её уже над чужим.
                // Нажали в прежнем, пока он отдаёт фокус новому (OnUnfocus), а нового ещё нет на экране — это о прежнем.
                if (_popupOp.Op == PopupOp.Open && IsOpeningPopup && !IsInPopupStack(_popupOp.Slot) && IsInPopupStack(_pressedPopup))
                    RequestClose(_pressedPopup);
                else if (IsInPopupStack(_pressedPopup) || (IsOpeningPopup && _popupOp.Slot == _pressedPopup)) CloseVisiblePopup();
                else if (_isChangingPopup) HurryStuckClose();
                return;
            }

            // Попап, который просит закрыть себя из собственного OnHide, уже закрывается.
            if (_closingPopup >= 0 && _closingPopup == _insidePopupHook) return;

            // Одно событие, обработанное дважды (сигнал и подписка на кнопку): в том же кадре просят о том же попапе, и он ещё
            // не закрылся. Попросили с тех пор что-то ещё — «закрыть» уже о другом.
            if (_closeFrame == Time.frameCount && _closeStamp == _popupRequests && IsClosePending(_closeSlot)) return;

            // Код проекта: просьба о том, кто будет верхним, когда дойдёт её очередь, — «закрыть p1, открыть p2, закрыть» о p2.
            if (_closingPopup >= 0) HurryStuckClose();
            var target = TopAfterQueue();
            if (target >= 0) RequestClose(target);
        }

        private void RequestClose(int slot)
        {
            _closeFrame = Time.frameCount;
            _closeSlot = slot;
            _closeStamp = _popupRequests + 1;   // эта просьба — последняя: сверяется, просили ли с тех пор что-то ещё
            RequestPopup(PopupOp.Close, slot);

            // Просьбы, пришедшие из самого закрытия (OnHide открыл следующий попап), — его часть: повтор «закрыть» не о них.
            _closeSlot = slot;
            _closeStamp = _popupRequests;
        }

        private bool IsClosePending(int slot)
        {
            if (_closingPopup == slot) return true;
            for (var i = 0; i < _popupQueue.Count; i++)
                if (_popupQueue[i].Op == PopupOp.Close && _popupQueue[i].Slot == slot) return true;
            return false;
        }

        /// <summary>
        /// Закрывает определённый попап, где бы он ни был: верхний, под другим или ещё ждущий открытия. Не открыт — ничего не
        /// делает. Для кода, который ждёт своего («Соединение…» закрывается ответом сервера, что бы ни открыли поверх).
        /// </summary>
        public void ClosePopup(PopupId popup)
        {
            if (IsStopping) return;
            var slot = SlotOf(popup);
            if (slot < 0)
            {
                Debug.LogError($"Popup {popup} is not exist.");
                return;
            }

            // Ещё только ждёт очереди: открывать незачем.
            for (var i = _popupQueue.Count - 1; i >= 0; i--)
                if (_popupQueue[i].Op == PopupOp.Open && _popupQueue[i].Slot == slot) _popupQueue.RemoveAt(i);

            var opening = IsOpeningPopup && _popupOp.Slot == slot;
            if (opening || IsInPopupStack(slot) || IsPopupQueued(slot)) RequestPopup(PopupOp.Close, slot);
        }

        private bool IsPopupQueued(int slot)
        {
            for (var i = 0; i < _popupQueue.Count; i++)
                if (_popupQueue[i].Op != PopupOp.Close && _popupQueue[i].Slot == slot) return true;
            return false;
        }

        private readonly List<int> _stackAfter = new(4);

        /// <summary>Верхний попап после идущей операции и всей очереди; <c>-1</c> — ни одного.</summary>
        private int TopAfterQueue()
        {
            _stackAfter.Clear();
            for (var i = 0; i < _popupCount; i++) _stackAfter.Add(_popupStack[i]);
            if (IsOpeningPopup && !_stackAfter.Contains(_popupOp.Slot)) _stackAfter.Add(_popupOp.Slot);

            for (var i = 0; i < _popupQueue.Count; i++)
            {
                var request = _popupQueue[i];
                if (request.Op == PopupOp.Close)
                {
                    _stackAfter.Remove(request.Slot);
                    continue;
                }

                if (_stackAfter.Contains(request.Slot)) continue;
                if (request.Op == PopupOp.Switch && _stackAfter.Count > 0) _stackAfter.RemoveAt(_stackAfter.Count - 1);
                _stackAfter.Add(request.Slot);
            }

            return _stackAfter.Count > 0 ? _stackAfter[_stackAfter.Count - 1] : -1;
        }

        /// <summary>«Назад» и нажатие в самом попапе: закрывается то, что пользователь видит.</summary>
        private void CloseVisiblePopup()
        {
            var target = CloseTarget();
            if (target >= 0) RequestClose(target);
            else if (_isChangingPopup) HurryStuckClose();
        }

        private int _popupRequests;     // счётчик просьб о попапах
        private int _closeFrame = -1;   // последнее «закрыть»: кадр, о ком и каким по счёту
        private int _closeSlot = -1;
        private int _closeStamp = -1;

        // Последнее нажатие, пришедшее в попап: первое «закрыть» в его кадре — о нём.
        private int _pressedPopup = -1;
        private int _pressFrame = -1;
        private int _pressStamp = -1;

        // Нажатие началось сразу после открытия попапа — это второе нажатие двойного клика, который его открыл.
        private const float OpeningGuardSeconds = 0.25f;
        private bool _earlyPress;

        private void GuardClosing(EventBase evt, int slot)
        {
            if (evt is PointerDownEvent) _earlyPress = Time.unscaledTime - _popupShownAt < OpeningGuardSeconds;
            if (_closingPopup == slot && Time.unscaledTime - _closingSince < ClosingGuardSeconds) evt.StopImmediatePropagation();
        }

        private void OnPopupPress(int slot)
        {
            // Отпускание, клик и подтверждение — одно и то же нажатие.
            if (_pressFrame == Time.frameCount && _pressedPopup == slot) return;
            _pressedPopup = slot;
            _pressFrame = Time.frameCount;
            _pressStamp = _popupRequests;
        }

        // Кнопка на нажатии захватывает указатель, и отпускание приходит ей одной, мимо корня попапа; clicked она зовёт из него,
        // а ClickEvent приходит уже после. Поэтому отпускание слушают сами элементы под пальцем: какой из них захватит, заранее
        // не видно. На цели фаза спуска идёт раньше всплытия, то есть раньше clicked.
        private readonly List<VisualElement> _pressPath = new(16);
        private EventCallback<PointerUpEvent, int> _onPressedUp;

        private void WatchRelease(EventBase evt, int slot)
        {
            ForgetPress();
            _onPressedUp ??= (_, s) => OnPopupPress(s);
            var root = _roots[slot];
            for (var element = evt.target as VisualElement; element != null && element != root; element = element.hierarchy.parent)
            {
                element.RegisterCallback(_onPressedUp, slot, TrickleDown.TrickleDown);
                _pressPath.Add(element);
            }
        }

        private void ForgetPress()
        {
            for (var i = 0; i < _pressPath.Count; i++) _pressPath[i].UnregisterCallback(_onPressedUp, TrickleDown.TrickleDown);
            _pressPath.Clear();
        }

        // Второе нажатие двойного клика по кнопке, которая попап закрыла: его действие уже выполнено. Дольше ввод не держим —
        // уходящий попап вправе задать свой вопрос («закрыть без сохранения?»).
        private const float ClosingGuardSeconds = 0.5f;
        private float _closingSince;
        private bool _closingWasTop;

        private void WatchPopupPress(VisualElement root, int slot)
        {
            root.RegisterCallback<PointerDownEvent, int>((e, s) =>
            {
                WatchRelease(e, s);
                GuardClosing(e, s);
            }, slot, TrickleDown.TrickleDown);
            root.RegisterCallback<NavigationSubmitEvent, int>((e, s) => GuardClosing(e, s), slot, TrickleDown.TrickleDown);
            root.RegisterCallback<PointerUpEvent, int>((_, s) => OnPopupPress(s), slot, TrickleDown.TrickleDown);
            root.RegisterCallback<ClickEvent, int>((_, s) => OnPopupPress(s), slot, TrickleDown.TrickleDown);
            root.RegisterCallback<NavigationSubmitEvent, int>((_, s) => OnPopupPress(s), slot, TrickleDown.TrickleDown);
        }

        /// <summary>
        /// Какой попап на экране сейчас закроет «закрыть»: тот, что открывается, иначе верхний. Попап, который ещё только ждёт
        /// очереди, пользователь не видел — просьба не о нём. <c>-1</c> — попап уже закрывается (двойное нажатие). Закрывается
        /// попап под верхним (<see cref="ClosePopup"/>) — верхнего это не касается.
        /// </summary>
        private int CloseTarget()
        {
            if (IsOpeningPopup) return _popupOp.Slot;
            if (_popupCount == 0 || (_closingPopup >= 0 && _closingWasTop)) return -1;
            return PeekPopup();
        }

        // ------------------------------------------------------------------ фокус под попапом

        private float _popupShownAt = float.NegativeInfinity;

        // Где был фокус, когда попап открылся: туда он и вернётся (геймпад не теряет место в списке).
        private VisualElement[] _focusUnderPopup;

        private void CoverFocusByPopup(int slot)
        {
            _focusUnderPopup ??= new VisualElement[_views.Count];
            var focused = _root?.panel?.focusController?.focusedElement as VisualElement;
            if (focused != null && !_root.Contains(focused)) focused = null;
            _focusUnderPopup[slot] = focused;
            if (focused == null) return;

            // Что попап закрыл собой, видно только после раскладки. Закрытое поле под попапом продолжало бы принимать текст.
            _roots[slot].schedule.Execute(() =>
            {
                if (_tornDown || _popupCount == 0 || PeekPopup() != slot || _modal != null || IsCovered) return;
                if (!IsUnderPopup(focused) || !ReferenceEquals(_root.panel?.focusController?.focusedElement, focused)) return;
                try { focused.Blur(); }
                catch (Exception e) { Debug.LogException(e); }
            }).ExecuteLater(50);
        }

        private void ReturnFocusFromPopup(int slot)
        {
            var back = _focusUnderPopup?[slot];
            if (back == null) return;
            _focusUnderPopup[slot] = null;

            // Закрыли попап под другим: место, где был фокус, всё ещё закрыто — вернёт его верхний.
            if (_popupCount > 0 && IsUnderPopup(back))
            {
                var top = PeekPopup();
                if (_focusUnderPopup[top] == null || (_roots[slot]?.Contains(_focusUnderPopup[top]) ?? false)) _focusUnderPopup[top] = back;
                return;
            }

            // Попап закрыли ответом в окне, а оно ещё гаснет: место фокуса отдаётся ему, вернёт он.
            if (_modal != null)
            {
                if (_focusBeforeModal == null || (_roots[slot]?.Contains(_focusBeforeModal) ?? false)) _focusBeforeModal = back;
                return;
            }

            if (_isChangingPage || IsStopping || IsCovered || !IsOnDisplay(back)) return;

            // Фокус уже взял кто-то другой — не отбираем.
            if (_root?.panel?.focusController?.focusedElement is VisualElement now && !(_roots[slot]?.Contains(now) ?? false)) return;
            TryFocus(back);
        }

        /// <summary>
        /// Элемент закрыт верхним попапом: в его центре под указателем — попап. Клавиатура и геймпад не нажимают того, чего не
        /// нажать мышью; панель сбоку, которая страницу не закрывает, её и не запирает.
        /// </summary>
        private bool IsUnderPopup(VisualElement element)
        {
            if (_popupCount == 0 || element.panel == null) return false;
            var root = _roots[PeekPopup()];
            if (root == null || root.Contains(element) || IsAboveLayer(element, Layers.AppLayerOrder.Popups)) return false;

            var picked = element.panel.Pick(element.worldBound.center);
            return picked != null && root.Contains(picked);
        }

        /// <summary>Сколько попапов показано за всё время: жест сверяет, не открылся ли попап уже после его начала.</summary>
        internal int PopupsShown { get; private set; }

        private bool IsInPopupStack(int slot)
        {
            for (var i = 0; i < _popupCount; i++)
                if (_popupStack[i] == slot) return true;
            return false;
        }

        private int PeekPopup() => _popupStack[_popupCount - 1];

        private int PopPopup() => _popupStack[--_popupCount];

        private bool TakeFromStack(int slot)
        {
            for (var i = _popupCount - 1; i >= 0; i--)
            {
                if (_popupStack[i] != slot) continue;
                Array.Copy(_popupStack, i + 1, _popupStack, i, _popupCount - i - 1);
                _popupCount--;
                return true;
            }

            return false;
        }

        private bool RejectReopen(int slot)
        {
            if (_popupCount == 0) return false;
            if (PeekPopup() == slot) return true;
            if (!IsInPopupStack(slot)) return false;

            Debug.LogWarning($"[AppCore] Попап \"{_views.Ids[slot]}\" уже открыт ниже по стеку — повторное открытие отклонено.", this);
            return true;
        }

        private void RequestPopup(PopupOp op, int slot)
        {
            var request = new PopupRequest { Op = op, Slot = slot };
            _popupRequests++;

            if (_isChangingPopup || _closingAllPopups)
            {
                QueuePopup(request);
                return;
            }

            RunPopups(request).Forget(LogFault);
        }

        private void QueuePopup(PopupRequest request)
        {
            if (_closingAllPopups)
            {
                if (request.Op != PopupOp.Close)
                    Debug.LogWarning($"[AppCore] Попап \"{_views.Ids[request.Slot]}\" не открыт: идёт смена страницы, попапы закрываются.");
                else HurryStuckClose();
                return;
            }

            var last = _popupQueue.Count - 1;
            if (request.Op == PopupOp.Close)
            {
                // Повтор — если после прошлого «закрыть» этот попап снова не просили открыть. Просили — «закрыть» о том, новом
                // открытии, и место ему после него.
                for (var i = last; i >= 0; i--)
                {
                    if (_popupQueue[i].Slot != request.Slot) continue;
                    if (_popupQueue[i].Op != PopupOp.Close) _popupQueue.Add(request);
                    return;
                }

                // Просьба о том, кто ещё в очереди, — по порядку.
                if (request.Slot != CloseTarget())
                {
                    _popupQueue.Add(request);
                    return;
                }

                // Попап ещё открывается: анимации входа хватит короткого срока, зависшему — тоже. Закрывается сразу после идущей
                // операции, раньше очереди: иначе он остался бы под попапом, который просили открыть до «закрыть».
                HurryPopupHooks();
                _popupQueue.Insert(0, request);
                return;
            }
            else if (last >= 0 && _popupQueue[last].Op == request.Op && _popupQueue[last].Slot == request.Slot) return;

            _popupQueue.Add(request);
        }

        /// <summary>Исполняет запрос и всё, что пришло за время его исполнения.</summary>
        private async UniTask RunPopups(PopupRequest request)
        {
            _isChangingPopup = true;
            var frame = Time.frameCount;
            var sameFrame = 0;
            try
            {
                while (true)
                {
                    // Попапы, открывающие друг друга из своих событий, не должны подвесить кадр.
                    if (Time.frameCount != frame)
                    {
                        frame = Time.frameCount;
                        sameFrame = 0;
                    }
                    else if (++sameFrame > MaxOperationsPerFrame)
                    {
                        await UniTask.NextFrame(_lifetimeToken);
                        if (_closingAllPopups) return;
                    }

                    await ExecutePopup(request);
                    ThrowIfDestroyed();

                    // Навигация ждёт конца операции, чтобы закрыть всё: остальные запросы ей не нужны.
                    if (_closingAllPopups) return;

                    // Фокус — верхнему, когда стек устоялся: новому попапу, а если открыть не удалось — прежнему.
                    // Запрос из OnFocus попадает в ту же очередь.
                    if (_popupQueue.Count == 0) FocusTopPopup();
                    if (_popupQueue.Count == 0) return;

                    request = _popupQueue[0];
                    _popupQueue.RemoveAt(0);
                }
            }
            finally
            {
                _isChangingPopup = false;
            }
        }

        // Операция, которая идёт сейчас. Попап, который она ещё только откроет, «закрыть» уже касается (SwitchPopup, чей прежний
        // попап ещё уходит): иначе он открылся бы после просьбы его закрыть и остался навсегда.
        private PopupRequest _popupOp = new() { Op = PopupOp.Close };
        private bool IsOpeningPopup => _isChangingPopup && _popupOp.Op != PopupOp.Close;

        private async UniTask ExecutePopup(PopupRequest request)
        {
            _popupOp = request;
            _popupHurry = -1f;
            switch (request.Op)
            {
                case PopupOp.Close:
                    // Просили закрыть именно этот попап: не открылся или уже закрыт — трогать другой не просили.
                    var top = _popupCount > 0 && PeekPopup() == request.Slot;
                    if (TakeFromStack(request.Slot)) await HidePopupCore(request.Slot, top);
                    return;

                case PopupOp.Switch:
                    if (RejectReopen(request.Slot)) return;
                    if (_popupCount > 0) await HidePopupCore(PopPopup());
                    if (_closingAllPopups) return;   // началась смена страницы: открывать, чтобы тут же закрыть, незачем
                    await ShowPopupCore(request.Slot);
                    return;

                default:
                    if (RejectReopen(request.Slot)) return;
                    if (_popupCount > 0) await UnfocusPopup(PeekPopup());
                    if (_closingAllPopups) return;
                    await ShowPopupCore(request.Slot);
                    return;
            }
        }

        private async UniTask ShowPopupCore(int slot)
        {
            MountView(slot, _popupsLayer);

            var root = _roots[slot];
            if (root == null) return;   // пустой попап в стеке перехватывал бы «назад», а закрыть его было бы нечем

            root.style.display = DisplayStyle.Flex;
            root.BringToFront();
            _popupStack[_popupCount++] = slot;
            _popupShownAt = Time.unscaledTime;
            PopupsShown++;
            SetVisible(slot, true);
            CoverFocusByPopup(slot);

            await RunHook(slot, ViewHook.Activate);
            ThrowIfDestroyed();
            await RunHook(slot, ViewHook.Show);
            ThrowIfDestroyed();

            // Попап в стеке и на экране — событие приходит, даже если его колбэк упал: парное закрытие придёт тоже.
            _popupOpened.Invoke(_views.PopupAt(slot));
        }

        /// <summary>
        /// Закрытие попапа, уже снятого со стека. Колбэк закрытие не отменяет: упавший, отменённый или зависший попап
        /// всё равно уходит с экрана — иначе он остался бы поверх страницы вне стека, и закрыть его было бы нечем.
        /// </summary>
        private async UniTask HidePopupCore(int slot, bool top = true)
        {
            _closingPopup = slot;
            _closingWasTop = top;
            _closingSince = Time.unscaledTime;
            try
            {
                await UnfocusPopup(slot);
                await RunHook(slot, ViewHook.Hide);
                ThrowIfDestroyed();
                await RunHook(slot, ViewHook.Deactivate);
                ThrowIfDestroyed();
            }
            finally
            {
                _closingPopup = -1;
            }

            // Вёрстка попапа живёт на панели: без скрытия он оставался бы поверх страницы и забирал ввод.
            var root = _roots[slot];
            if (root != null) root.style.display = DisplayStyle.None;
            SetVisible(slot, false);
            CloseDropdowns();
            ReturnFocusFromPopup(slot);
            _popupClosed.Invoke(_views.PopupAt(slot));
        }

        private async UniTask UnfocusPopup(int slot)
        {
            if (_focusedPopup != slot) return;
            _focusedPopup = -1;
            await RunHook(slot, ViewHook.Unfocus);
            ThrowIfDestroyed();
        }

        // OnFocus никто не ждёт: ошибки — в лог, зависший ничего не держит.
        private void FocusTopPopup()
        {
            if (_popupCount == 0) return;
            var slot = PeekPopup();
            if (_focusedPopup == slot) return;

            _focusedPopup = slot;
            if (_controllers[slot] is not AppPopupController) return;

            try { CallHook(slot, ViewHook.Focus).Forget(LogFault); }
            catch (Exception e) { LogFault(e); }
        }

        /// <summary>Закрывает весь стек перед сменой страницы. Идущей операции и её колбэкам остаётся короткий срок.</summary>
        private async UniTask CloseAllPopups()
        {
            _closingAllPopups = true;
            _popupQueue.Clear();
            try
            {
                if (_isChangingPopup)
                {
                    HurryPopupHooks();
                    _isPopupBusy ??= () => _isChangingPopup;
                    await UniTask.WaitWhile(_isPopupBusy, cancellationToken: _lifetimeToken);
                }

                if (_popupCount == 0) return;

                _isChangingPopup = true;
                try
                {
                    _popupOp = new PopupRequest { Op = PopupOp.Close, Slot = -1 };
                    _popupHurry = _transitionAbandoned ? 0f : -1f;   // срок общий на весь стек: первый зависший его и съедает
                    while (_popupCount > 0) await HidePopupCore(PopPopup());
                }
                finally
                {
                    _isChangingPopup = false;
                }
            }
            finally
            {
                _closingAllPopups = false;
            }
        }

        /// <summary>
        /// Контроллеры созданы: попапы, открытые до них (гейт из <c>AppBootstrapper.PreInitialize</c>), разворачиваются заново —
        /// уже с контроллером. Ждать контроллеров раньше нельзя: бутстраппер сам может ждать ответа попапа.
        /// </summary>
        private void AttachEarlyPopups()
        {
            if (_controllersReady) return;
            _controllersReady = true;
            if (_popupCount > 0 || _isChangingPopup) AttachEarlyPopupsAsync().Forget(LogFault);
            else DropClosedEarlyPopups();
        }

        /// <summary>
        /// Попап, который успели и открыть, и закрыть до контроллеров, остался бы без своего навсегда: монтируется вью один раз.
        /// Его вёрстка сносится — следующий показ соберёт его с контроллером.
        /// </summary>
        private void DropClosedEarlyPopups()
        {
            for (var i = _mountOrderCount - 1; i >= 0; i--)
            {
                if (i >= _mountOrderCount) continue;
                var slot = _mountOrder[i];
                if (_controllers[slot] != null && _controllers[slot].Root == null && !IsInPopupStack(slot)) DropEarlyView(slot);
            }
        }

        /// <summary>
        /// Снос вью, собранного без контроллера. Само дерево остаётся и монтируется заново: на его кнопки уже мог подписаться
        /// бутстраппер, который ждёт ответа. Текстам возвращаются ключи — иначе новый обход принял бы перевод за литерал.
        /// </summary>
        private void DropEarlyView(int slot)
        {
            var root = _roots[slot];
            if (_layers[slot] != null) _safeAreaViews.Remove(_layers[slot]);
            _texts[slot]?.RestoreTemplates();
            UnmountView(slot);
            try { root?.RemoveFromHierarchy(); }
            catch (Exception e) { Debug.LogException(e); }
        }

        private async UniTask AttachEarlyPopupsAsync()
        {
            _isPopupBusy ??= () => _isChangingPopup;
            if (_isChangingPopup) await UniTask.WaitWhile(_isPopupBusy, cancellationToken: _lifetimeToken);
            if (IsStopping) return;
            DropClosedEarlyPopups();
            if (_closingAllPopups || _popupCount == 0) return;

            _isChangingPopup = true;
            _popupOp = new PopupRequest { Op = PopupOp.Close, Slot = -1 };
            _popupHurry = -1f;
            try
            {
                for (var i = 0; i < _popupCount; i++)
                {
                    var slot = _popupStack[i];
                    if (_controllers[slot] == null || !_mounted[slot])
                    {
                        _roots[slot]?.BringToFront();   // порядок на экране — порядок стека
                        continue;
                    }

                    DropEarlyView(slot);
                    MountView(slot, _popupsLayer);
                    var root = _roots[slot];
                    if (root == null)
                    {
                        // Вёрстка со своим контроллером не собралась (ошибка в логе): пустой попап в стеке не оставляем.
                        Array.Copy(_popupStack, i + 1, _popupStack, i, _popupCount - i - 1);
                        _popupCount--;
                        i--;
                        _popupClosed.Invoke(_views.PopupAt(slot));
                        continue;
                    }

                    root.style.display = DisplayStyle.Flex;
                    root.BringToFront();
                    SetVisible(slot, true);
                    await RunHook(slot, ViewHook.Activate);
                    ThrowIfDestroyed();
                    await RunHook(slot, ViewHook.Show);
                    ThrowIfDestroyed();
                }

                _focusedPopup = -1;
                FocusTopPopup();
            }
            finally
            {
                _isChangingPopup = false;
            }

            if (_popupQueue.Count == 0 || _closingAllPopups) return;
            var request = _popupQueue[0];
            _popupQueue.RemoveAt(0);
            RunPopups(request).Forget(LogFault);
        }
    }
}
