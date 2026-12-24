using System;
using System.Collections.Generic;
using Exerussus.AppCore.Internal;
using UnityEngine;
using UnityEngine.UIElements;
using Cursor = UnityEngine.Cursor;

namespace Exerussus.AppCore.Deck
{
    /// <summary>
    /// Единственный MonoBehaviour AppDeck: своя панель поверх всех остальных, кадр, клавиши, курсор,
    /// выбор цели. Создаётся кодом до первой сцены и живёт через все загрузки (DontDestroyOnLoad).
    /// </summary>
    /// <remarks>
    /// <para>
    /// Своя панель, а не слой внутри AppRunner: окна игры живут в других документах и панелях,
    /// а экраны загрузки — внутри AppRunner. Только отдельная панель с наибольшим порядком отрисовки
    /// гарантированно накрывает всё, и только объект вне сцен переживает её перезагрузку.
    /// </para>
    /// <para>
    /// Закрытое окно ничего не стоит: дерево скрыто (display: none), кадр — переливка логов
    /// и опрос одной клавиши.
    /// </para>
    /// </remarks>
    [AddComponentMenu("")]
    [DisallowMultipleComponent]
    internal sealed class DeckHost : MonoBehaviour
    {
        private DeckSettings _settings;
        private PanelRenderer _renderer;
        private PanelSettings _panelClone;
        private VisualElement _root;
        private DeckWindow _window;
        private DeckHud _hud;

        private bool _open;
        private bool _wantOpen;
        private int _closedFrame = -1;
        private int _focusFrame = -1;
        private int _refocusFrame = -1;


        private DeckBuiltinMetrics _builtinMetrics;

        // безопасная зона: пересчёт только при смене экрана, выреза или размера панели
        private Rect _safeSeen;
        private int _safeScreenW, _safeScreenH;
        private float _safePanelW, _safePanelH;
        private double _metricsClock;
        private double _metricsNext;

        public static DeckHost Create(DeckSettings settings)
        {
            var go = new GameObject("[AppDeck]");
            go.SetActive(false);
            DontDestroyOnLoad(go);
            AppRunner.IgnoreOnRestart(go);   // консоль живёт через перезапуск приложения

            var host = go.AddComponent<DeckHost>();
            host._settings = settings;
            host._wantOpen = settings != null && settings.StartOpen;

            host._renderer = go.AddComponent<PanelRenderer>();
            host._panelClone = CreatePanelSettings(settings);
            host._renderer.panelSettings = host._panelClone;
            host._renderer.RegisterUIReloadCallback(host.OnUIReload);

            // встроенные вкладки — владелец «встроенное», проект добавляет свои рядом
            AppDeck.AddTab(new ConsoleTab(settings), AppDeck.BuiltinOwner);
            DeckBuiltinTabs.Register(settings);

            AppDeck.TargetChanged += host.OnTargetChanged;
            AppRunner.GlobalsReset += AppDeck.OnAppRestarted;

            host._builtinMetrics = new DeckBuiltinMetrics(AppDeck.BuiltinOwner);
            AppRunner.GlobalsReset += host._builtinMetrics.OnAppRestarted;
            host._builtinMetrics.Register();

            go.SetActive(true);
            return host;
        }

        /// <summary>
        /// Копия настроек панели приложения: та же тема, шрифты и масштаб, но свой порядок отрисовки.
        /// Без источника — пустые настройки (стили AppDeck самодостаточны, но без шрифтов с кириллицей).
        /// </summary>
        private static PanelSettings CreatePanelSettings(DeckSettings settings)
        {
            PanelSettings source = settings != null ? settings.PanelSettings : null;
            PanelSettings clone;

            if (source != null)
            {
                clone = Instantiate(source);
                clone.name = source.name + " (AppDeck)";
            }
            else
            {
                Debug.LogWarning($"[AppDeck] Нет настроек панели в {DeckSettings.AssetPath} — панель без темы приложения.");
                clone = ScriptableObject.CreateInstance<PanelSettings>();
                clone.name = "AppDeck Panel";
            }

            clone.sortingOrder = settings != null ? settings.SortingOrder : 30000f;
            return clone;
        }

        public bool IsOpen => _open;

        public bool IsTyping
        {
            get
            {
                // Опрашивает ввод игры каждый кадр: упавшая вкладка не должна его остановить.
                try { return _open && _window?.ActiveTab != null && _window.ActiveTab.IsTyping; }
                catch (Exception e)
                {
                    Debug.LogException(e);
                    return false;
                }
            }
        }

        /// <summary>Окно закрылось в этом кадре — игра ещё не должна реагировать на ту же клавишу (Escape).</summary>
        public bool ClosedThisFrame => _closedFrame == Time.frameCount;

        public DeckLayout Layout => _window?.Layout ?? DeckLayout.Partial;

        // ---------------------------------------------------------------- панель

        private void OnUIReload(PanelRenderer renderer, VisualElement root, int version)
        {
            if (root == null) return;

            // LiveReload может отдать новый корень — переносим уже построенное окно, а не строим заново
            if (_window != null)
            {
                if (_root != root)
                {
                    _root = root;
                    PrepareRoot(root);
                    try
                    {
                        if (_hud != null) root.Add(_hud);
                        root.Add(_window);
                        return;
                    }
                    catch (InvalidOperationException)
                    {
                        // Движок освободил прежнее дерево вместе с корнем (Live Reload окна Game): окно строится заново.
                        AbandonWindow();
                    }
                }
                else return;
            }

            _root = root;
            PrepareRoot(root);

            _hud = new DeckHud(_settings);
            root.Add(_hud);

            _window = new DeckWindow(_settings);
            _window.style.display = DisplayStyle.None;
            _window.RegisterCallback<KeyDownEvent>(OnWindowKeyDown, TrickleDown.TrickleDown);
            root.Add(_window);

            if (_wantOpen) SetOpen(true);
        }

        /// <summary>
        /// Корень панели: стили AppDeck и прозрачность для указателя. Корень растянут на весь экран
        /// на самом верхнем порядке отрисовки — ловя указатель, он отнял бы клики у всех панелей ниже.
        /// </summary>
        private void PrepareRoot(VisualElement root)
        {
            root.pickingMode = PickingMode.Ignore;

            StyleSheet sheet = _settings != null ? _settings.StyleSheet : null;
            if (sheet == null)
            {
                Debug.LogWarning($"[AppDeck] Нет таблицы стилей ({DeckSettings.StyleSheetPath}) — окно без оформления.");
                return;
            }

            if (!root.styleSheets.Contains(sheet)) root.styleSheets.Add(sheet);
        }

        /// <summary>
        /// Символ клавиши открытия не должен попасть в поле ввода (нажали «`» — окно закрылось,
        /// а в строке остался «`»). Глотаем его до того, как событие дойдёт до поля.
        /// </summary>
        private void OnWindowKeyDown(KeyDownEvent evt)
        {
            DeckHotkey key = _settings != null ? _settings.ToggleKey : DeckHotkey.BackQuote;
            KeyCode code = DeckInput.ToKeyCode(key);

            // Escape тоже глотаем: поле ввода на Escape откатывает текст к значению на момент фокуса —
            // набранная строка пропала бы. Сам Escape обрабатывает кадр хоста (подсказки, закрытие окна).
            bool swallow = (evt.keyCode == code && code != KeyCode.None) || evt.keyCode == KeyCode.Escape;
            if (!swallow && key == DeckHotkey.BackQuote)
            {
                char c = evt.character;
                swallow = c == '`' || c == '~' || c == 'ё' || c == 'Ё';
            }

            if (!swallow) return;

            evt.StopImmediatePropagation();
            _window.focusController?.IgnoreEvent(evt);
        }

        // ---------------------------------------------------------------- открыть / закрыть

        /// <summary>
        /// Просьба открыть или закрыть. Из колбэка вкладки или слушателя <see cref="AppDeck.OpenChanged"/> — выполнится сразу
        /// после текущего переключения: каждый слушатель видит события по порядку, и последнее совпадает с окном на экране.
        /// </summary>
        public void SetOpen(bool open)
        {
            _wantOpen = open;
            if (_window == null || _switching) return;

            _switching = true;
            try
            {
                for (var i = 0; _open != _wantOpen; i++)
                {
                    if (i == MaxSwitches)
                    {
                        _wantOpen = _open;
                        Debug.LogError("[AppDeck] Окно открывают и закрывают из собственных колбэков по кругу — оставлено как есть.");
                        break;
                    }

                    Switch(_wantOpen);
                }
            }
            finally
            {
                _switching = false;
            }
        }

        private const int MaxSwitches = 8;
        private bool _switching;

        private void Switch(bool open)
        {
            _open = open;
            _window.style.display = open ? DisplayStyle.Flex : DisplayStyle.None;

            if (open)
            {
                CaptureCursor();
                try { _window.OnOpened(); }
                catch (Exception e) { Debug.LogException(e); }   // курсор уже забран: игра обязана узнать, что окно открыто
                // фокус — в следующем кадре: в этом ещё летит событие клавиши открытия
                _focusFrame = Time.frameCount + 1;
            }
            else
            {
                _closedFrame = Time.frameCount;
                ReleaseCursor();
                _window.OnClosed();
                // Потеря фокуса и отсоединение зовут колбэки вкладок: их сбой не вправе отнять у игры OpenChanged.
                try { _window.focusController?.focusedElement?.Blur(); }
                catch (Exception e) { Debug.LogException(e); }

                try { CloseMenus(); }
                catch (Exception e) { Debug.LogException(e); }
            }

            AppDeck.RaiseOpenChanged(open);
        }

        /// <summary>
        /// Выпадающие меню живут в самом корне панели (visualTree), рядом с корнем рендерера, и вместе с окном не прячутся:
        /// раскрытый список остался бы поверх игры и ел её ввод. Меню закрывается само, когда его поле отсоединяют от панели.
        /// </summary>
        private void CloseMenus()
        {
            VisualElement tree = _root?.panel?.visualTree;
            VisualElement tab = _window.ActiveTab?.Root;
            if (tree == null || tab?.parent == null) return;

            // Панель своя: кроме ветки с корнем рендерера в ней бывают только меню.
            var hasMenu = false;
            for (var i = 0; i < tree.childCount && !hasMenu; i++)
                hasMenu = tree[i] != _root && !tree[i].Contains(_root) && tree[i] != _hud && tree[i] != _window;
            if (!hasMenu) return;

            VisualElement parent = tab.parent;
            int index = parent.IndexOf(tab);
            try { tab.RemoveFromHierarchy(); }
            finally { parent.Insert(index, tab); }
        }

        public void SetLayout(DeckLayout layout) => _window?.SetLayout(layout);

        public void ShowTab(string tabId) => _window?.ShowTab(tabId);

        public void OnTabRemoved(DeckTab tab) => _window?.OnTabRemoved(tab);

        private void OnTargetChanged(DeckTarget target) => _window?.SetTarget(target);

        private void AbandonWindow()
        {
            bool wasOpen = _open;
            IReadOnlyList<DeckTab> tabs = AppDeck.Tabs;
            for (var i = 0; i < tabs.Count; i++) _window.OnTabRemoved(tabs[i]);
            _window = null;
            _hud = null;
            _safeScreenW = _safeScreenH = 0;   // новому окну отступы безопасной зоны ставятся заново
            _open = _wantOpen = false;
            if (!wasOpen) return;
            ReleaseCursor();
            AppDeck.RaiseOpenChanged(false);
        }

        // ---------------------------------------------------------------- курсор

        private void CaptureCursor()
        {
            if (_settings != null && !_settings.UnlockCursor) return;

            AppCursor.Hold();
            EnforceCursor();
        }

        /// <summary>Игра могла захватить курсор сама, мимо AppCore, пока окно открыто, — запоминаем её желание и держим свободным.</summary>
        private void EnforceCursor()
        {
            if (!AppCursor.IsHeld) return;

            if (Cursor.lockState != CursorLockMode.None)
            {
                AppCursor.Set(Cursor.lockState, AppCursor.Visible);
                Cursor.lockState = CursorLockMode.None;
            }

            if (Cursor.visible) return;
            AppCursor.Set(AppCursor.Lock, false);

            // курсор рисует проект (свой, поверх всего) — системную стрелку не показываем
            if (!AppDeck.HardwareCursorHidden) Cursor.visible = true;
        }

        private static void ReleaseCursor() => AppCursor.Release();

        // ---------------------------------------------------------------- кадр

        private void Update()
        {
            AppDeck.PumpLogs();

            if (_window == null) return;

            TickSafeArea();

            DeckHotkey key = _settings != null ? _settings.ToggleKey : DeckHotkey.BackQuote;
            if (DeckInput.WasPressed(key))
            {
                if (_open && DeckInput.ShiftHeld) _window.SetLayout(_window.Layout == DeckLayout.Full ? DeckLayout.Partial : DeckLayout.Full);
                else if (!_open && DeckInput.ShiftHeld)
                {
                    SetOpen(true);
                    _window.SetLayout(DeckLayout.Full);
                }
                else SetOpen(!_open);
            }

            float dt = Time.unscaledDeltaTime;

            if (_open)
            {
                if (DeckInput.EscapePressed && !_window.HandleEscape()) SetOpen(false);
            }

            if (_open)
            {
                EnforceCursor();

                if (Time.frameCount == _focusFrame) _window.FocusTab(false);
                else if (Time.frameCount == _refocusFrame) _window.FocusTab(true);

                _window.Tick(dt);
            }

            _builtinMetrics?.Tick(dt);
            TickAlwaysTracked(dt);
            _hud?.Tick(dt, _open);
        }

        /// <summary>Треки с «копить всегда» опрашиваются и при закрытом окне — с частотой метрик.</summary>
        private void TickAlwaysTracked(float dt)
        {
            _metricsClock += dt;
            if (_metricsClock < _metricsNext) return;

            float interval = 1f / Mathf.Max(1, _settings != null ? _settings.MetricsRate : 8);
            _metricsNext = _metricsClock + interval;

            MetricRegistry metrics = AppDeck.Metrics;
            for (var slot = 0; slot < metrics.HighWater; slot++)
            {
                if (metrics.IsAliveSlot(slot) && metrics.AlwaysTrack(slot)) metrics.Sample(slot, interval * 0.5f);
            }
        }

        /// <summary>
        /// Подставить аргумент в консоль. Фокус возвращается в строку в следующем кадре: клик по миру, которым
        /// выбрали сущность, мог его забрать.
        /// </summary>
        public bool InsertArgument(string text)
        {
            if (_window == null || string.IsNullOrEmpty(text) || !_window.InsertArgument(text)) return false;

            if (_open) _refocusFrame = Time.frameCount + 1;
            return true;
        }

        public bool IsOverWindow(Vector2 screen)
        {
            if (!_open) return false;

            IPanel panel = _root?.panel;
            if (panel == null) return false;

            // корень, окно и HUD не ловят указатель — любой пойманный элемент принадлежит окну или его
            // всплывающим меню (выпадающие списки живут в корне панели, вне окна)
            Vector2 point = RuntimePanelUtils.ScreenToPanel(panel, new Vector2(screen.x, Screen.height - screen.y));
            return panel.Pick(point) != null;
        }

        /// <summary>Верхний элемент панели AppDeck под точкой экрана или null (окно закрыто, точка мимо).</summary>
        /// <summary>
        /// БЕЗОПАСНАЯ ЗОНА (вырез, скругления, системные полосы): Screen.safeArea в логических точках своей панели.
        /// Панель AppDeck — на весь экран (без полосы кадра приложения), поэтому отступы считаются от экрана.
        /// В обычном кадре — несколько сравнений и выход.
        /// </summary>
        private void TickSafeArea()
        {
            IPanel panel = _root?.panel;
            if (panel == null) return;

            Rect safe = Screen.safeArea;
            int width = Screen.width;
            int height = Screen.height;
            IResolvedStyle resolved = panel.visualTree.resolvedStyle;
            float panelWidth = resolved.width;
            float panelHeight = resolved.height;

            if (width <= 0 || height <= 0 || float.IsNaN(panelWidth) || float.IsNaN(panelHeight) ||
                panelWidth <= 0f || panelHeight <= 0f) return;

            if (safe == _safeSeen && width == _safeScreenW && height == _safeScreenH &&
                panelWidth.Equals(_safePanelW) && panelHeight.Equals(_safePanelH)) return;

            _safeSeen = safe;
            _safeScreenW = width;
            _safeScreenH = height;
            _safePanelW = panelWidth;
            _safePanelH = panelHeight;

            float sx = panelWidth / width;
            float sy = panelHeight / height;

            // Screen считает Y снизу, UI Toolkit — сверху
            float left = Mathf.Max(0f, safe.xMin) * sx;
            float right = Mathf.Max(0f, width - safe.xMax) * sx;
            float top = Mathf.Max(0f, height - safe.yMax) * sy;
            float bottom = Mathf.Max(0f, safe.yMin) * sy;

            _window.ApplySafeArea(left, right, top, bottom);
            _hud?.ApplySafeArea(left, right, top, bottom);
        }

        public VisualElement PickAt(Vector2 screen)
        {
            IPanel panel = _root?.panel;
            if (panel == null) return null;

            Vector2 point = RuntimePanelUtils.ScreenToPanel(panel, new Vector2(screen.x, Screen.height - screen.y));
            return panel.Pick(point);
        }

        private void OnDestroy()
        {
            AppDeck.TargetChanged -= OnTargetChanged;
            AppRunner.GlobalsReset -= AppDeck.OnAppRestarted;
            if (_builtinMetrics != null) AppRunner.GlobalsReset -= _builtinMetrics.OnAppRestarted;
            _builtinMetrics?.Dispose();
            if (_renderer != null) _renderer.UnregisterUIReloadCallback(OnUIReload);

            ReleaseCursor();
            PlayerPrefs.Save();

            if (_panelClone != null) Destroy(_panelClone);
            AppDeck.DetachHost(this);
        }

        private void OnApplicationPause(bool paused)
        {
            if (paused) PlayerPrefs.Save();
        }
    }
}
