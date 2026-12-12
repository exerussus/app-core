using System;
using Exerussus.AppCore.Layers;
using UnityEngine;
using UnityEngine.UIElements;

namespace Exerussus.AppCore.UI
{
    public enum ConfirmTone
    {
        Normal = 0,
        Danger = 1,
    }

    /// <summary>Запрос подтверждения. Пустая <see cref="Cancel"/> — кнопки отмены нет.</summary>
    public struct ConfirmRequest
    {
        public string Title;
        public string Body;
        public string Ok;
        public string Cancel;
        public ConfirmTone Tone;

        public ConfirmRequest(string title, string body, string ok, string cancel = null, ConfirmTone tone = ConfirmTone.Normal)
        {
            Title = title;
            Body = body;
            Ok = ok;
            Cancel = cancel;
            Tone = tone;
        }
    }

    /// <summary>
    /// Подтверждение: модальное окно в слое <see cref="AppLayerOrder.Modal"/>. Затемнение — в полной зоне,
    /// панель — в безопасной.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Договор со вёрсткой: <c>panel</c> (корень окна, если нет — весь шаблон), <c>title</c>, <c>body</c>
    /// (Label), <c>ok</c>, <c>cancel</c> (Button), необязательный <c>dimmer</c>. Классы: <c>ui-confirm</c>,
    /// <c>ui-confirm--danger</c>, <c>ui-confirm__dimmer</c>.
    /// </para>
    /// <para>
    /// Ответ — колбэком с состоянием, без замыканий:
    /// <c>Show(request, this, static (ok, s) =&gt; ((MyController)s).OnAnswer(ok))</c>.
    /// Окно уже открыто — запрос ждёт в очереди. Отмена: кнопка, клик по затемнению, «Назад» навигации UI Toolkit.
    /// </para>
    /// </remarks>
    public sealed class ConfirmService
    {
        private const string PanelClass = "ui-confirm";
        private const string DangerClass = "ui-confirm--danger";
        private const string DimmerClass = "ui-confirm__dimmer";

        private enum Phase : byte { Closed, Enter, Open, Exit }

        private struct Pending
        {
            public ConfirmRequest Request;
            public Action<bool, object> Callback;
            public object State;
            public int Version;
        }

        private readonly AppRunner _runner;
        private readonly ConfirmSettings _settings;

        private VisualElement _template;
        private VisualElement _host;
        private VisualElement _panel;
        private VisualElement _dimmer;
        private Label _title;
        private Label _body;
        private Button _ok;
        private Button _cancel;

        private Phase _phase;
        private float _time;
        private bool _result;
        private int _version;
        private int _lastVersion;
        private Pending _current;

        private Pending[] _queue;
        private int _queueHead;
        private int _queueCount;

        private bool _ready;
        private bool _warned;
        private bool _focusPending;

        public ConfirmService(AppRunner runner, ConfirmSettings settings)
        {
            _runner = runner;
            _settings = settings ?? new ConfirmSettings();
        }

        /// <summary>Окно открылось / закрылось с ответом. Для звука, паузы, блокировки ввода.</summary>
        public event Action Opened;
        public event Action<bool> Closed;

        public bool IsOpen => _phase != Phase.Closed;
        public bool IsBusy => _ready && (_phase == Phase.Enter || _phase == Phase.Exit || _focusPending);

        /// <summary>
        /// Показывает окно или ставит запрос в очередь. Хэндл действителен, пока запрос на экране или ждёт в
        /// очереди. Сервис не поднят или очередь полна — колбэк сразу получает «нет», хэндл пустой.
        /// </summary>
        public UiHandle Show(in ConfirmRequest request, object state = null, Action<bool, object> callback = null)
        {
            if (!_ready)
            {
                WarnOnce();
                Answer(callback, state, false);
                return default;
            }

            if (_phase != Phase.Closed && _queueCount >= _queue.Length)
            {
                Debug.LogWarning("[AppCore.UI] Очередь подтверждений полна — запрос отклонён (ответ «нет»).");
                Answer(callback, state, false);
                return default;
            }

            if (++_lastVersion == 0) _lastVersion = 1;
            var pending = new Pending { Request = request, Callback = callback, State = state, Version = _lastVersion };

            if (_phase == Phase.Closed) Open(pending);
            else
            {
                _queue[(_queueHead + _queueCount) % _queue.Length] = pending;
                _queueCount++;
            }

            return new UiHandle(0, pending.Version);
        }

        /// <summary>Закрывает текущее окно с ответом.</summary>
        public void Close(bool result)
        {
            if (_phase is Phase.Closed or Phase.Exit) return;

            // Уход с текущей видимости: закрытие посреди входа не вспыхивает полностью видимым окном.
            var shown = _phase == Phase.Enter ? _settings.Enter.Progress(_time) : 1f;
            _result = result;
            _phase = Phase.Exit;
            _time = _settings.Exit.TimeFor(shown);
            _panel.pickingMode = PickingMode.Ignore;
        }

        /// <summary>Запрос этого хэндла на экране или ждёт в очереди.</summary>
        public bool IsShown(UiHandle handle)
        {
            if (handle.Version == 0) return false;
            if (_phase != Phase.Closed && handle.Version == _version) return true;

            for (var i = 0; i < _queueCount; i++)
                if (_queue[(_queueHead + i) % _queue.Length].Version == handle.Version) return true;
            return false;
        }

        internal void Warm()
        {
            if (_ready || _settings.Template == null) return;

            var layer = _runner.EnsureLayer(AppLayerOrder.Modal, "modalLayer");
            _template = _settings.Template.Instantiate();

            _panel = _template.Q("panel") ?? _template;
            _dimmer = _template.Q("dimmer");
            _title = _template.Q<Label>("title");
            _body = _template.Q<Label>("body");
            _ok = _template.Q<Button>("ok");
            _cancel = _template.Q<Button>("cancel");

            // Затемнение — фон, место ему в полной зоне; панель — в безопасной.
            if (_dimmer == null)
            {
                _dimmer = new VisualElement { name = "dimmer" };
                _dimmer.AddToClassList(DimmerClass);
            }
            else
            {
                _dimmer.RemoveFromHierarchy();
                _dimmer.AddToClassList(DimmerClass);
            }

            Stretch(_dimmer.style);
            for (var i = 0; i < _template.styleSheets.count; i++) _dimmer.styleSheets.Add(_template.styleSheets[i]);
            layer.Full.Add(_dimmer);

            if (_panel != _template)
            {
                // Таблицы стилей шаблона висят на контейнере: переносим их на панель вместе с ней.
                for (var i = 0; i < _template.styleSheets.count; i++) _panel.styleSheets.Add(_template.styleSheets[i]);
                _panel.RemoveFromHierarchy();
            }

            _panel.AddToClassList(PanelClass);
            _panel.usageHints = UsageHints.DynamicTransform;

            // Хост раскладывает панель, не занимая translate: им пользуется профиль анимации. Раскладка панели
            // (по центру, снизу) — в USS шаблона через .ui-confirm-host, поэтому таблицы шаблона висят и на хосте.
            _host = new VisualElement { name = "ui-confirm-host", pickingMode = PickingMode.Ignore };
            _host.AddToClassList("ui-confirm-host");
            Stretch(_host.style);
            for (var i = 0; i < _template.styleSheets.count; i++) _host.styleSheets.Add(_template.styleSheets[i]);
            _host.Add(_panel);
            layer.Safe.Add(_host);

            _ok?.RegisterCallback<ClickEvent, ConfirmService>(static (_, s) => s.Close(true), this);
            _cancel?.RegisterCallback<ClickEvent, ConfirmService>(static (_, s) => s.Close(false), this);
            _dimmer.RegisterCallback<ClickEvent, ConfirmService>(static (_, s) => { if (s._settings.CancelOnDimmer) s.Close(false); }, this);
            _panel.RegisterCallback<NavigationCancelEvent, ConfirmService>(static (_, s) => s.Close(false), this);

            // Ловушка фокуса: навигация стрелками не уходит на страницу под затемнением.
            _panel.RegisterCallback<FocusOutEvent, ConfirmService>(static (e, s) =>
            {
                if (s._phase is Phase.Enter or Phase.Open && !s.Contains(e.relatedTarget as VisualElement)) s._focusPending = true;
            }, this);

            // 0 — без очереди: запрос при открытом окне сразу получает «нет».
            _queue = new Pending[Mathf.Max(0, _settings.QueueCapacity)];
            SetVisible(false);
            _ready = true;
        }

        internal void Tick(float dt)
        {
            if (_focusPending && _phase is Phase.Enter or Phase.Open)
            {
                _focusPending = false;
                (_ok ?? _cancel)?.Focus();
            }

            _time += dt;

            if (_phase == Phase.Enter)
            {
                var p = _settings.Enter.Progress(_time);
                _settings.Enter.Apply(_panel, p);
                _dimmer.style.opacity = p;
                if (p >= 1f) _phase = Phase.Open;
                return;
            }

            if (_phase != Phase.Exit) return;

            var q = _settings.Exit.Progress(_time);
            _settings.Exit.Apply(_panel, 1f - q);
            _dimmer.style.opacity = 1f - q;
            if (q < 1f) return;

            var done = _current;
            var result = _result;
            _current = default;
            _phase = Phase.Closed;
            _version = 0;
            SetVisible(false);

            // Сначала закрытие текущего, потом следующий из очереди: подписчики видят Closed → Opened,
            // а ответ уже снят в локальную — колбэк не получит чужой результат.
            Closed?.Invoke(result);
            done.Callback?.Invoke(result, done.State);

            if (_phase == Phase.Closed && _queueCount > 0)
            {
                var next = _queue[_queueHead];
                _queue[_queueHead] = default;
                _queueHead = (_queueHead + 1) % _queue.Length;
                _queueCount--;
                Open(next);
            }
        }

        internal void Release()
        {
            if (!_ready) return;
            _dimmer?.RemoveFromHierarchy();
            _host?.RemoveFromHierarchy();
            _ready = false;

            // Ждущие ответа не должны висеть вечно: текущий и очередь получают «нет».
            var current = _current;
            var wasOpen = _phase != Phase.Closed;
            _current = default;
            _phase = Phase.Closed;
            _version = 0;
            if (wasOpen) Answer(current.Callback, current.State, false);

            while (_queueCount > 0)
            {
                var next = _queue[_queueHead];
                _queue[_queueHead] = default;
                _queueHead = (_queueHead + 1) % _queue.Length;
                _queueCount--;
                Answer(next.Callback, next.State, false);
            }
        }

        private static void Answer(Action<bool, object> callback, object state, bool result)
        {
            if (callback == null) return;
            try { callback(result, state); }
            catch (Exception e) { Debug.LogException(e); }
        }

        private void Open(in Pending pending)
        {
            _current = pending;
            _version = pending.Version;
            var r = pending.Request;

            if (_title != null) _title.text = r.Title ?? string.Empty;
            if (_body != null) _body.text = r.Body ?? string.Empty;
            if (_ok != null) _ok.text = r.Ok ?? string.Empty;
            if (_cancel != null)
            {
                var hasCancel = !string.IsNullOrEmpty(r.Cancel);
                _cancel.style.display = hasCancel ? DisplayStyle.Flex : DisplayStyle.None;
                if (hasCancel) _cancel.text = r.Cancel;
            }

            _panel.EnableInClassList(DangerClass, r.Tone == ConfirmTone.Danger);
            _panel.pickingMode = PickingMode.Position;

            SetVisible(true);
            _settings.Exit.Clear(_panel);
            _settings.Enter.Apply(_panel, 0f);
            _dimmer.style.opacity = 0f;
            _phase = Phase.Enter;
            _time = 0f;

            // Фокус — на следующем тике: панель только что стала видимой, стиль ещё не пересчитан и Focus() не сработает.
            _focusPending = true;
            Opened?.Invoke();
        }

        private bool Contains(VisualElement element)
        {
            for (var e = element; e != null; e = e.hierarchy.parent)
                if (ReferenceEquals(e, _panel)) return true;
            return false;
        }

        private void SetVisible(bool visible)
        {
            var display = visible ? DisplayStyle.Flex : DisplayStyle.None;
            _host.style.display = display;
            _dimmer.style.display = display;
        }

        private void WarnOnce()
        {
            if (_warned) return;
            _warned = true;
            Debug.LogWarning("[AppCore.UI] Подтверждения не подняты: нет шаблона в UiSettings или сервис ещё не инициализирован. Шаблон: nexus ui.scaffold confirm.");
        }

        private static void Stretch(IStyle style)
        {
            style.position = Position.Absolute;
            style.left = 0;
            style.right = 0;
            style.top = 0;
            style.bottom = 0;
        }
    }
}
