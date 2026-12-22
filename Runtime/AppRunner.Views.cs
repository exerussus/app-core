using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UIElements;
using Exerussus.AppCore.Localization;
using Exerussus.AppCore.Navigation;
using Exerussus.AppCore.Services;
using Exerussus.AppCore.Signals;
using Exerussus.AppCore.Views;

namespace Exerussus.AppCore
{
    /// <summary>
    /// Состояние вью плоскими массивами по слоту, монтирование одним обходом дерева, делегирование кликов, тик.
    /// </summary>
    public partial class AppRunner
    {
        /// <summary>Элемент вью с действием (кнопка или любой элемент с классом действия): навигация и (или) сигнал.</summary>
        private struct ButtonAction
        {
            public VisualElement Element;
            public ViewAction Navigation;
            public bool HasSignal;
            public SignalId Signal;

            /// <summary>У кнопки — подписка на её <c>clicked</c>; у остальных элементов <c>null</c> (действие с корня вью).</summary>
            public Action Handler;
        }

        /// <summary>
        /// Подписка кнопки с действием. Действие висит на <c>clicked</c> самой кнопки, как в 6.x: после обработчиков
        /// контроллера, одинаково для мыши, касания, клавиатуры и геймпада, и не зависит от всплытия клика.
        /// </summary>
        private sealed class ButtonHook
        {
            private readonly AppRunner _runner;
            private readonly int _slot;
            private readonly VisualElement _button;

            public ButtonHook(AppRunner runner, int slot, VisualElement button)
            {
                _runner = runner;
                _slot = slot;
                _button = button;
            }

            public void Invoke() => _runner.OnButtonAction(_slot, _button);
        }

        private ViewTable _views;

        // ------------------------------------------------------------------ по слоту

        private AppViewController[] _controllers;
        private VisualElement[] _roots;
        private ViewRoot[] _layers;
        private LocBinder[] _texts;
        private bool[] _mounted;
        private bool[] _visible;
        private ButtonAction[][] _actions;
        private FragmentHost[][] _hosts;

        /// <summary>Для владельца: какой фрагмент (слот) показан в каждом его хосте; -1 — ничего.</summary>
        private int[][] _shownInHost;

        /// <summary>Для фрагмента: хост, в котором развёрнута его вёрстка.</summary>
        private FragmentHost[] _fragmentParent;

        /// <summary>Карта имён элементов вью (имя → номер слота элемента). <c>null</c> — привязывать нечего.</summary>
        private Dictionary<string, int>[] _names;
        private int[] _elementOffset;
        private int[] _elementCount;

        /// <summary>Все именованные элементы всех вью — один массив.</summary>
        private VisualElement[] _elements = Array.Empty<VisualElement>();

        // ------------------------------------------------------------------ тик

        private IViewTick[] _tickers;
        private int[] _tickSlots;
        private int[] _tickPosition;
        private int _tickCount;
        private bool _tickingViews;
        private bool _tickHoles;

        // ------------------------------------------------------------------ порядок монтирования (для сноса)

        private int[] _mountOrder;
        private int _mountOrderCount;

        // ------------------------------------------------------------------ буферы обхода (переиспользуются)

        private readonly List<ButtonAction> _actionBuffer = new();
        private readonly List<FragmentHost> _hostBuffer = new();
        private readonly List<Button> _buttonBuffer = new();

        internal IAppManipulatorBuilder[] _appManipulatorBuilders = Array.Empty<IAppManipulatorBuilder>();

        private void AllocateViewState()
        {
            var n = _views.Count;
            _controllers = new AppViewController[n];
            _roots = new VisualElement[n];
            _layers = new ViewRoot[n];
            _texts = new LocBinder[n];
            _mounted = new bool[n];
            _visible = new bool[n];
            _actions = new ButtonAction[n][];
            _hosts = new FragmentHost[n][];
            _shownInHost = new int[n][];
            _fragmentParent = new FragmentHost[n];
            _names = new Dictionary<string, int>[n];
            _elementOffset = new int[n];
            _elementCount = new int[n];
            _tickers = new IViewTick[n];
            _tickSlots = new int[n];
            _tickPosition = new int[n];
            _mountOrder = new int[n];
            for (var i = 0; i < n; i++) _tickPosition[i] = -1;
            _popupStack = new int[_views.PopupCount];
        }

        // ------------------------------------------------------------------ контроллеры

        /// <summary>Создаёт контроллеры сгенерированной фабрикой и раскладывает их элементы в общий массив.</summary>
        private void CreateControllers()
        {
            if (!AppControllers.Any)
            {
                Debug.LogWarning("[AppCore] Фабрика контроллеров не сгенерирована (nexus app.generate) — вью работают без контроллеров.");
                return;
            }

            var total = 0;
            for (var slot = 0; slot < _views.Count; slot++)
            {
                if (_views.Excluded[slot]) continue;
                var kind = _views.Kinds[slot];
                var id = _views.Ids[slot];

                AppViewController controller;
                try { controller = AppControllers.CreateView(kind, id); }
                catch (Exception e) { throw new Exception($"контроллер {kind} \"{id}\": {e.Message}", e); }

                if (controller == null) continue;

                if (controller.Kind != kind)
                    throw new Exception($"контроллер {controller.GetType().Name} — контроллер {controller.Kind}, а вью \"{id}\" — {kind}");

                controller.Runner = this;
                controller.Slot = slot;

                switch (controller)
                {
                    case AppPageController page: page.Id = _views.PageAt(slot); break;
                    case AppPopupController popup: popup.Id = _views.PopupAt(slot); break;
                    case AppFragmentController fragment: fragment.Id = _views.FragmentAt(slot); break;
                }

                _controllers[slot] = controller;
                if (controller is IViewTick ticker) _tickers[slot] = ticker;

                var names = controller.ElementNames;
                if (names == null || names.Length == 0) continue;

                var map = new Dictionary<string, int>(names.Length, StringComparer.Ordinal);
                for (var i = 0; i < names.Length; i++)
                    if (!string.IsNullOrEmpty(names[i]) && !map.ContainsKey(names[i])) map.Add(names[i], i);

                _names[slot] = map;
                _elementOffset[slot] = total;
                _elementCount[slot] = names.Length;
                total += names.Length;
            }

            _elements = new VisualElement[total];
        }

        // ------------------------------------------------------------------ монтирование

        /// <summary>Монтирует страницу и сообщает <see cref="OnPageMounted"/>. Идемпотентно.</summary>
        private void MountPage(int slot)
        {
            if (!MountView(slot, _pagesLayer)) return;
            _pageMounted.Invoke(_views.PageAt(slot), _roots[slot]);
        }

        /// <summary>
        /// Монтирует вью в родителя: вёрстка, один обход дерева (элементы, хосты, кнопки, тексты), контроллер,
        /// манипуляторы. <c>true</c> — монтирование произошло сейчас.
        /// </summary>
        private bool MountView(int slot, VisualElement parent)
        {
            if (_mounted[slot]) return false;

            var id = _views.Ids[slot];
            var tree = _views.Trees[slot];
            var kind = _views.Kinds[slot];
            if (tree == null)
            {
                Debug.LogError($"[AppCore] У {kind} \"{id}\" не задана вёрстка в реестре (nexus app.generate проставит канонический uxml).", this);
                return false;
            }

            VisualElement root;
            if (kind == ViewKind.Fragment)
            {
                // Слоёв у фрагмента нет: полноэкранность решает хост.
                root = new VisualElement { name = id };
                root.style.flexGrow = 1;
                root.pickingMode = PickingMode.Ignore;
                tree.CloneTree(root);
            }
            else
            {
                var layers = _layers[slot] ??= new ViewRoot();
                layers.Build(id, tree);
                root = layers.Root;
                if (kind == ViewKind.Page) root.AddToClassList("page");
                RegisterSafeArea(layers);
            }

            root.style.display = DisplayStyle.None;
            parent.Add(root);
            _roots[slot] = root;
            if (kind == ViewKind.Fragment) _fragmentParent[slot] = parent as FragmentHost;

            // Первый обход — до контроллера: имена нужны BindElements, хосты — ShowFragment из Initialize.
            var text = Loc.Enabled ? new LocBinder(this) : null;
            var locActive = text != null && text.BeginBind();
            var offset = _elementOffset[slot];
            var count = _elementCount[slot];
            if (count > 0) Array.Clear(_elements, offset, count);

            _hostBuffer.Clear();
            _actionBuffer.Clear();
            var known = _views.ActionElements[slot];
            _actionElementsLeft = known >= 0 ? known : int.MaxValue;
            _walkRoot = root;
            _walkClasses = _views.ActionClasses[slot] ?? _views.AllActionClasses;
            Walk(root, _names[slot], offset, locActive ? text : null, true, false, false);
            _walkRoot = null;
            _walkClasses = null;

            if (kind != ViewKind.Fragment)
            {
                _hosts[slot] = _hostBuffer.Count > 0 ? _hostBuffer.ToArray() : Array.Empty<FragmentHost>();
                var shown = new int[_hosts[slot].Length];
                for (var i = 0; i < shown.Length; i++) shown[i] = -1;
                _shownInHost[slot] = shown;
            }

            // Элементы с действием, которые не кнопки, — только из вёрстки, до контроллера: счёт реестра описывает
            // файл, и элементы, созданные кодом, его не расходуют. Буфер общий (вложенное монтирование из Initialize
            // его перезапишет), поэтому найденное уходит в свой массив.
            var elementActions = _actionBuffer.Count > 0 ? _actionBuffer.ToArray() : null;
            _actionBuffer.Clear();

            _texts[slot] = text;
            text?.SetHidden(!_visible[slot]);
            _mounted[slot] = true;
            _mountOrder[_mountOrderCount++] = slot;

            var controller = _controllers[slot];
            if (controller != null)
            {
                if (text != null)
                {
                    var c = controller;
                    text.LanguageChanged += c.NotifyLanguageChanged;
                }

                controller.AttachMount(kind == ViewKind.Fragment ? FragmentRoot(root) : _layers[slot], text);

                // Упавший Initialize не оставляет вью без действий и манипуляторов: повторного монтирования не будет.
                try { controller.Setup(new ViewElements(_elements, offset, count)); }
                catch (Exception e) { Debug.LogException(e, this); }
            }

            // Второй обход — после Initialize, как RegisterAppView в 6.4: кнопки, созданные контроллером, тоже
            // получают навигацию, сигналы и манипуляторы. Вложенное монтирование из Initialize уже закончилось.
            _actionBuffer.Clear();
            _buttonBuffer.Clear();
            if (elementActions != null) _actionBuffer.AddRange(elementActions);
            var firstButton = _actionBuffer.Count;
            CollectButtons(root, _appManipulatorBuilders.Length > 0);

            _actions[slot] = _actionBuffer.Count > 0 ? _actionBuffer.ToArray() : null;
            _actionBuffer.Clear();

            var actions = _actions[slot];
            if (actions != null)
            {
                for (var i = firstButton; i < actions.Length; i++)
                {
                    var handler = (Action)new ButtonHook(this, slot, actions[i].Element).Invoke;
                    actions[i].Handler = handler;
                    ((Button)actions[i].Element).clicked += handler;
                }
            }

            if (elementActions != null)
            {
                root.RegisterCallback<ClickEvent, int>(OnViewClick, slot);
                root.RegisterCallback<NavigationSubmitEvent, int>(OnViewSubmit, slot);
            }

            if (_appManipulatorBuilders.Length > 0) RunManipulators(slot, root);
            return true;
        }

        /// <summary>Обёртка корня фрагмента для контроллера: слоёв нет, Full и Safe пусты.</summary>
        private static ViewRoot FragmentRoot(VisualElement root) => ViewRoot.Wrap(root);

        // Состояние первого прохода: корень вью и классы действий его вёрстки (колонка реестра).
        private VisualElement _walkRoot;
        private string[] _walkClasses;

        // Сколько элементов с действием, которые не кнопки, ещё не найдено в вёрстке вью (из реестра). Ноль — дальше
        // такие элементы не проверяются: у большинства вью их нет, и проход стоит как по одним именам и текстам.
        private int _actionElementsLeft;

        /// <summary>
        /// Первый проход по дереву вью: имена → слоты элементов, хосты фрагментов, тексты с ключами и элементы с
        /// действием, которые не кнопки (затемнение вокруг попапа, карточка). Действия ищутся по классам из вёрстки
        /// вью, а во вложенном шаблоне (<c>ui:Instance</c>) — по всем классам проекта: его вёрстка в другом файле, и
        /// счёт реестра на него не действует. Внутри хоста фрагмента действия не ищутся — у фрагмента своя таблица.
        /// Сам корень вью действием не бывает.
        /// </summary>
        private void Walk(VisualElement element, Dictionary<string, int> names, int offset, LocBinder text, bool locHere,
                          bool inTemplate, bool inHost)
        {
            var locChildren = locHere;
            if (text != null && locHere) locChildren = text.VisitForBind(element);

            if (names != null)
            {
                var name = element.name;
                if (!string.IsNullOrEmpty(name) && names.TryGetValue(name, out var index) && _elements[offset + index] == null)
                    _elements[offset + index] = element;
            }

            if (element is FragmentHost host)
            {
                _hostBuffer.Add(host);
                inHost = true;
            }
            else if (!inHost && element is not Button && (inTemplate || _actionElementsLeft > 0) && !ReferenceEquals(element, _walkRoot))
            {
                if (CollectAction(element, inTemplate ? _views.AllActionClasses : _walkClasses) && !inTemplate) _actionElementsLeft--;
            }

            var children = element.hierarchy;
            for (var i = 0; i < children.childCount; i++)
            {
                var child = children[i];
                var template = inTemplate || child is TemplateContainer;
                Walk(child, names, offset, text, locChildren, template, inHost);
            }
        }

        /// <summary>
        /// Второй проход, после Initialize: кнопки, включая созданные контроллером. Кнопка проверяется по всем классам
        /// действий проекта, как в 6.x: её классы могут не встречаться в вёрстке вью. В хосты фрагментов не заходим —
        /// у фрагмента своя таблица.
        /// </summary>
        private void CollectButtons(VisualElement element, bool collectManipulators)
        {
            if (element is Button button)
            {
                if (collectManipulators) _buttonBuffer.Add(button);
                CollectAction(element, _views.AllActionClasses);
            }

            var children = element.hierarchy;
            for (var i = 0; i < children.childCount; i++)
            {
                var child = children[i];
                if (child is FragmentHost) continue;
                CollectButtons(child, collectManipulators);
            }
        }

        /// <summary>Действие элемента в таблицу. <c>true</c> — у элемента есть действие.</summary>
        private bool CollectAction(VisualElement element, string[] classes)
        {
            var action = default(ButtonAction);
            action.Element = element;
            var back = false;
            var signal = false;

            for (var i = 0; i < classes.Length; i++)
            {
                var cls = classes[i];
                if (!element.ClassListContains(cls)) continue;

                if (cls == ViewTable.BackClass) back = true;
                else if (cls == ViewTable.SignalClass) signal = true;
                else if (action.Navigation.Kind == ViewActionKind.None && _views.ActionByClass.TryGetValue(cls, out var nav))
                    action.Navigation = nav;
            }

            // «Назад» главнее остальной навигации — как в 6.x.
            if (back) action.Navigation = new ViewAction(ViewActionKind.Back, 0);

            // SignalButton поднимает сигнал сам; класс нужен остальным элементам.
            if (signal && element is not SignalButton && !string.IsNullOrEmpty(element.name))
            {
                action.HasSignal = true;
                action.Signal = AppSignals.Id(element.name);
            }

            if (action.Navigation.Kind == ViewActionKind.None && !action.HasSignal) return false;
            _actionBuffer.Add(action);
            return true;
        }

        private void RunManipulators(int slot, VisualElement root)
        {
            var info = InfoOf(slot);
            for (var b = 0; b < _buttonBuffer.Count; b++)
            for (var i = 0; i < _appManipulatorBuilders.Length; i++)
            {
                try { _appManipulatorBuilders[i].OnBuildButtonManipulator(info, _buttonBuffer[b]); }
                catch (Exception e) { Debug.LogException(e); }
            }

            for (var i = 0; i < _appManipulatorBuilders.Length; i++)
            {
                try { _appManipulatorBuilders[i].OnBuildManipulators(info); }
                catch (Exception e) { Debug.LogException(e); }
            }

            _buttonBuffer.Clear();
        }

        private AppViewInfo InfoOf(int slot)
        {
            var kind = _views.Kinds[slot];
            return new AppViewInfo(kind, _views.Ids[slot], _roots[slot],
                kind == ViewKind.Page ? _views.PageAt(slot) : PageId.None,
                kind == ViewKind.Popup ? _views.PopupAt(slot) : PopupId.None,
                kind == ViewKind.Fragment ? _views.FragmentAt(slot) : FragmentId.None);
        }

        /// <summary>Сносит вёрстку вью (фрагмент с unmountOnHide, уничтожение раннера).</summary>
        private void UnmountView(int slot)
        {
            if (!_mounted[slot]) return;

            SetVisible(slot, false);
            _controllers[slot]?.ReleaseMount();

            _texts[slot]?.Dispose();
            _texts[slot] = null;

            UnhookButtons(slot);

            var root = _roots[slot];
            if (root != null)
            {
                root.UnregisterCallback<ClickEvent, int>(OnViewClick);
                root.UnregisterCallback<NavigationSubmitEvent, int>(OnViewSubmit);
                if (_views.Kinds[slot] == ViewKind.Fragment) root.RemoveFromHierarchy();
            }

            _actions[slot] = null;
            _roots[slot] = null;
            _fragmentParent[slot] = null;
            _mounted[slot] = false;

            var count = _elementCount[slot];
            if (count > 0) Array.Clear(_elements, _elementOffset[slot], count);

            for (var i = _mountOrderCount - 1; i >= 0; i--)
            {
                if (_mountOrder[i] != slot) continue;
                Array.Copy(_mountOrder, i + 1, _mountOrder, i, _mountOrderCount - i - 1);
                _mountOrderCount--;
                break;
            }
        }

        /// <summary>Уничтожение раннера: все смонтированные вью получают OnUnmount в обратном порядке монтирования.</summary>
        private void ReleaseAllViews()
        {
            if (_mounted == null) return;

            for (var i = _mountOrderCount - 1; i >= 0; i--)
            {
                var slot = _mountOrder[i];
                _controllers[slot]?.ReleaseMount();
                UnhookButtons(slot);
                _texts[slot]?.Dispose();
                _texts[slot] = null;
                _mounted[slot] = false;
                _visible[slot] = false;
            }

            _mountOrderCount = 0;
            _tickCount = 0;
            _popupCount = 0;
            _currentPage = -1;
            IsAppReady = false;
        }

        // ------------------------------------------------------------------ клики

        /// <summary>Снимает подписки кнопок вью.</summary>
        private void UnhookButtons(int slot)
        {
            var actions = _actions[slot];
            if (actions == null) return;

            for (var i = 0; i < actions.Length; i++)
            {
                if (actions[i].Handler == null) continue;
                ((Button)actions[i].Element).clicked -= actions[i].Handler;
                actions[i].Handler = null;
            }
        }

        private void OnButtonAction(int slot, VisualElement button)
        {
            if (_isRestarting || !_mounted[slot]) return;
            var actions = _actions[slot];
            if (actions == null) return;

            for (var i = 0; i < actions.Length; i++)
            {
                if (!ReferenceEquals(actions[i].Element, button)) continue;
                Execute(in actions[i]);
                return;
            }
        }

        // Элементы, которые не кнопки: клик и подтверждение всплывают до корня вью. Выполненное действие событие
        // останавливает — иначе сработал бы ещё и элемент с действием у вью-владельца фрагмента.
        private void OnViewClick(ClickEvent evt, int slot)
        {
            if (HandleAction(evt.target as VisualElement, slot)) evt.StopPropagation();
        }

        private void OnViewSubmit(NavigationSubmitEvent evt, int slot)
        {
            if (HandleAction(evt.target as VisualElement, slot)) evt.StopPropagation();
        }

        /// <summary>
        /// От цели события вверх до корня вью ищем элемент с действием (не кнопку — у кнопок своя подписка). Элемент
        /// управления на пути (кнопка, переключатель, поле, ползунок) клик забирает себе. «Назад» на элементе, который
        /// не кнопка, — это затемнение: срабатывает только клик по нему самому, а не по панели внутри него.
        /// <c>true</c> — действие выполнено.
        /// </summary>
        private bool HandleAction(VisualElement target, int slot)
        {
            if (_isRestarting) return false;
            var actions = _actions[slot];
            if (actions == null) return false;

            var root = _roots[slot];
            for (var element = target; element != null; element = element.hierarchy.parent)
            {
                for (var i = 0; i < actions.Length; i++)
                {
                    if (actions[i].Handler != null || !ReferenceEquals(actions[i].Element, element)) continue;
                    if (!element.enabledInHierarchy) return false;
                    if (actions[i].Navigation.Kind == ViewActionKind.Back && !ReferenceEquals(element, target)) return false;
                    Execute(in actions[i]);
                    return true;
                }

                if (ReferenceEquals(element, root) || IsControl(element)) return false;
            }

            return false;
        }

        /// <summary>
        /// Элемент управления забирает клик: кнопки (даже без фокуса), поля, переключатели, ползунки. Выделяемый текст
        /// берёт фокус, но клик по нему — клик по карточке, поэтому текст элементом управления не считается.
        /// </summary>
        private static bool IsControl(VisualElement element) =>
            element is Button || element is RepeatButton || (element.focusable && element is not TextElement);

        private void Execute(in ButtonAction action)
        {
            switch (action.Navigation.Kind)
            {
                case ViewActionKind.ToPage: SwitchToPage(new PageId(action.Navigation.Target)); break;
                case ViewActionKind.OpenPopup: OpenPopup(new PopupId(action.Navigation.Target)); break;
                case ViewActionKind.Back: Back(fallbackToPrevPage: true); break;
            }

            if (action.HasSignal) AppSignals.Raise(action.Signal);
        }

        // ------------------------------------------------------------------ видимость и тик

        private void SetVisible(int slot, bool visible)
        {
            if (_visible[slot] == visible) return;
            _visible[slot] = visible;

            // Скрытое вью не пересобирает тексты при смене языка — соберёт при показе.
            _texts[slot]?.SetHidden(!visible);

            var ticker = _tickers[slot];
            if (ticker == null) return;

            if (visible)
            {
                _tickPosition[slot] = _tickCount;
                _tickSlots[_tickCount] = slot;
                _tickCount++;
                return;
            }

            var at = _tickPosition[slot];
            if (at < 0) return;

            // Во время прохода тика — дыра, а не перестановка: иначе последний вью переехал бы на уже пройденный
            // индекс и пропустил кадр. Дыры убираются после прохода с сохранением порядка.
            if (_tickingViews)
            {
                _tickSlots[at] = -1;
                _tickPosition[slot] = -1;
                _tickHoles = true;
                return;
            }

            // Удаление перестановкой последнего на место удалённого.
            var last = --_tickCount;
            var moved = _tickSlots[last];
            _tickSlots[at] = moved;
            _tickPosition[moved] = at;
            _tickPosition[slot] = -1;
        }

        private void TickViews(float deltaTime)
        {
            _tickingViews = true;
            try
            {
                for (var i = 0; i < _tickCount; i++)
                {
                    var slot = _tickSlots[i];
                    if (slot < 0) continue;

                    // Фрагмент на спрятанной странице не тикает — как объект на выключенном родителе в 6.x.
                    if (_views.IsFragment(slot))
                    {
                        var owner = _views.FragmentOwnerSlot[_views.FragmentPosition(slot)];
                        if (owner < 0 || !_visible[owner]) continue;
                    }

                    try { _tickers[slot].Tick(deltaTime); }
                    catch (Exception e) { Debug.LogException(e); }
                }
            }
            finally
            {
                _tickingViews = false;
                if (_tickHoles) CompactTickSlots();
            }
        }

        private void CompactTickSlots()
        {
            _tickHoles = false;
            var count = 0;
            for (var i = 0; i < _tickCount; i++)
            {
                var slot = _tickSlots[i];
                if (slot < 0) continue;
                _tickSlots[count] = slot;
                _tickPosition[slot] = count;
                count++;
            }
            _tickCount = count;
        }

        // ------------------------------------------------------------------ публичный API вью

        internal string IdOfSlot(int slot) => _views != null && slot >= 0 && slot < _views.Count ? _views.Ids[slot] : null;

        /// <summary>Контроллер страницы нужного типа. <c>false</c> — у страницы нет контроллера такого типа.</summary>
        public bool TryGetController<T>(PageId id, out T controller) where T : AppViewController => TryGetController(SlotOf(id), out controller);

        /// <inheritdoc cref="TryGetController{T}(PageId,out T)"/>
        public bool TryGetController<T>(PopupId id, out T controller) where T : AppViewController => TryGetController(SlotOf(id), out controller);

        /// <inheritdoc cref="TryGetController{T}(PageId,out T)"/>
        public bool TryGetController<T>(FragmentId id, out T controller) where T : AppViewController => TryGetController(SlotOf(id), out controller);

        private bool TryGetController<T>(int slot, out T controller) where T : AppViewController
        {
            controller = slot >= 0 ? _controllers[slot] as T : null;
            return controller != null;
        }

        /// <summary>Строковый id страницы из реестра — для сохранений, сервера и логов.</summary>
        public string GetViewId(PageId id) => IdOfSlot(SlotOf(id));

        /// <inheritdoc cref="GetViewId(PageId)"/>
        public string GetViewId(PopupId id) => IdOfSlot(SlotOf(id));

        /// <inheritdoc cref="GetViewId(PageId)"/>
        public string GetViewId(FragmentId id) => IdOfSlot(SlotOf(id));

        /// <summary>Id страницы по строковому id. Холодный путь: словарь.</summary>
        public bool TryFindPage(string id, out PageId page)
        {
            page = PageId.None;
            if (_views == null || !_views.TryFind(ViewKind.Page, id, out var position)) return false;
            page = new PageId(position + 1);
            return true;
        }

        /// <summary>Id попапа по строковому id. Холодный путь: словарь.</summary>
        public bool TryFindPopup(string id, out PopupId popup)
        {
            popup = PopupId.None;
            if (_views == null || !_views.TryFind(ViewKind.Popup, id, out var position)) return false;
            popup = new PopupId(position + 1);
            return true;
        }

        /// <summary>Id фрагмента по строковому id. Холодный путь: словарь.</summary>
        public bool TryFindFragment(string id, out FragmentId fragment)
        {
            fragment = FragmentId.None;
            if (_views == null || !_views.TryFind(ViewKind.Fragment, id, out var position)) return false;
            fragment = new FragmentId(position + 1);
            return true;
        }

        /// <summary>Корень смонтированной страницы. <c>null</c> — вёрстки ещё нет.</summary>
        public VisualElement GetRoot(PageId id) => RootOf(SlotOf(id));

        /// <inheritdoc cref="GetRoot(PageId)"/>
        public VisualElement GetRoot(PopupId id) => RootOf(SlotOf(id));

        /// <inheritdoc cref="GetRoot(PageId)"/>
        public VisualElement GetRoot(FragmentId id) => RootOf(SlotOf(id));

        private VisualElement RootOf(int slot) => slot >= 0 ? _roots[slot] : null;

        /// <summary>Поведение «назад» страницы из реестра.</summary>
        public PageBackAction GetBackAction(PageId id)
        {
            var slot = SlotOf(id);
            return slot >= 0 ? _views.Back[slot] : PageBackAction.None;
        }

        /// <summary>Режим курсора страницы из реестра.</summary>
        public PageCursorMode GetCursorMode(PageId id)
        {
            var slot = SlotOf(id);
            return slot >= 0 ? _views.Cursor[slot] : PageCursorMode.Keep;
        }

        private int SlotOf(PageId id) => _views != null ? _views.SlotOf(id) : -1;
        private int SlotOf(PopupId id) => _views != null ? _views.SlotOf(id) : -1;
        private int SlotOf(FragmentId id) => _views != null ? _views.SlotOf(id) : -1;
    }
}
