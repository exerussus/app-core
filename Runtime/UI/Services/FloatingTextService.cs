using Exerussus.AppCore.Layers;
using Exerussus.AppCore.Localization;
using LitMotion;
using UnityEngine;
using UnityEngine.UIElements;

namespace Exerussus.AppCore.UI
{
    /// <summary>
    /// Всплывающий текст: «+5», урон, бонус над точкой мира или экрана. Полная зона слоя из настроек
    /// (по умолчанию <see cref="AppLayerOrder.World"/> — над миром, под страницами), указатель не ловит.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Договор со вёрсткой: шаблон с <c>Label</c> по имени <c>text</c>. Экземпляр двигается через translate в px,
    /// поэтому центрирование над точкой — в USS шаблона на внутреннем элементе (<c>translate: -50% -100%</c>).
    /// Варианты (урон, лечение, крит) — классы из настроек по индексу.
    /// </para>
    /// <para>
    /// Все экземпляры живут в дереве постоянно и прячутся через <c>display: none</c>: вставка экземпляра шаблона в
    /// дерево аллоцирует, а переключение display у абсолютного элемента — нет и раскладку соседей не трогает.
    /// Тик — один проход: проекция мира в панель, подъём, «поп», угасание. Мест нет — вытесняется самый старый.
    /// </para>
    /// </remarks>
    public sealed class FloatingTextService
    {
        private const string ItemClass = "ui-float";

        private readonly AppRunner _runner;
        private readonly FloatingTextSettings _settings;

        private VisualElement _full;
        private UiSlots _slots;
        private VisualElement[] _items;
        private Label[] _labels;
        private Vector3[] _world;
        private Vector2[] _point;
        private bool[] _followsWorld;
        private float[] _time;
        private int[] _variant;
        private bool _ready;
        private bool _warned;
        private Camera _camera;

        public FloatingTextService(AppRunner runner, FloatingTextSettings settings)
        {
            _runner = runner;
            _settings = settings ?? new FloatingTextSettings();
        }

        /// <summary>Камера проекции. Не задана — берётся <c>Camera.main</c> при первом показе в мире.</summary>
        public Camera Camera
        {
            get => _camera;
            set => _camera = value;
        }

        public bool IsBusy => _ready && _slots.ActiveCount > 0;
        public int ActiveCount => _ready ? _slots.ActiveCount : 0;

        /// <summary>Текст над точкой мира; следует за ней, пока жив.</summary>
        public UiHandle Spawn(Vector3 worldPosition, string text, int variant = -1) => SpawnCore(worldPosition, default, true, text, variant);

        /// <summary>Перевод ключа берётся в момент появления: текст живёт секунду, смену языка он не догоняет.</summary>
        public UiHandle Spawn(Vector3 worldPosition, LocKey text, int variant = -1) => Spawn(worldPosition, Loc.Get(text), variant);

        /// <summary>Текст в точке панели (координаты слоя: 0,0 — левый верх полосы кадра).</summary>
        public UiHandle SpawnAt(Vector2 panelPosition, string text, int variant = -1) => SpawnCore(default, panelPosition, false, text, variant);

        public UiHandle SpawnAt(Vector2 panelPosition, LocKey text, int variant = -1) => SpawnAt(panelPosition, Loc.Get(text), variant);

        public void Hide(UiHandle handle)
        {
            if (_ready && _slots.IsAlive(handle)) ReleaseNow(handle.Index);
        }

        internal void Warm()
        {
            if (_ready || _settings.Template == null) return;

            var order = _settings.Layer > 0 ? _settings.Layer : AppLayerOrder.World;
            _full = _runner.EnsureLayer(order, order == AppLayerOrder.World ? "worldLayer" : null).Full;
            var capacity = Mathf.Max(1, _settings.Capacity);

            _slots = new UiSlots(capacity);
            _items = new VisualElement[capacity];
            _labels = new Label[capacity];
            _world = new Vector3[capacity];
            _point = new Vector2[capacity];
            _followsWorld = new bool[capacity];
            _time = new float[capacity];
            _variant = new int[capacity];

            for (var i = 0; i < capacity; i++)
            {
                var item = _settings.Template.Instantiate();
                item.AddToClassList(ItemClass);
                item.pickingMode = PickingMode.Ignore;
                foreach (var child in item.Query<VisualElement>().Build()) child.pickingMode = PickingMode.Ignore;

                var style = item.style;
                style.position = Position.Absolute;
                style.left = 0;
                style.top = 0;
                style.display = DisplayStyle.None;
                item.usageHints = UsageHints.DynamicTransform;

                _items[i] = item;
                _labels[i] = item.Q<Label>("text");
                _variant[i] = -1;
                _full.Add(item);
            }

            _ready = true;
        }

        private const float MaxStep = 0.1f;

        internal void Tick(float dt)
        {
            // Подвисание — не время показа: текст, созданный в кадре после него, исчез бы, не появившись.
            dt = Mathf.Min(dt, MaxStep);

            var life = _settings.Lifetime;
            var fadeStart = _settings.FadeStart;
            var popTime = _settings.PopTime;
            var popScale = _settings.PopScale;
            var panel = _full.panel;

            for (var i = _slots.ActiveCount - 1; i >= 0; i--)
            {
                var slot = _slots.ActiveAt(i);
                var t = _time[slot] += dt;
                if (t >= life)
                {
                    ReleaseNow(slot);
                    continue;
                }

                var item = _items[slot];
                var style = item.style;
                var k = t / life;

                // Прозрачность и масштаб пишем только на своих участках жизни: в середине — одна запись translate. И у точки за
                // камерой: иначе вернувшийся в кадр текст остался бы увеличенным.
                if (k > fadeStart) style.opacity = 1f - (k - fadeStart) / Mathf.Max(0.0001f, 1f - fadeStart);

                if (popScale != 1f && popTime > 0f && t - dt < popTime)
                {
                    var s = t >= popTime ? 1f : popScale + (1f - popScale) * (t / popTime);
                    style.scale = new Scale(new Vector3(s, s, 1f));
                }

                Vector2 point;
                if (_followsWorld[slot])
                {
                    if (!Project(panel, _world[slot], out point))
                    {
                        style.display = DisplayStyle.None;
                        continue;
                    }

                    style.display = DisplayStyle.Flex;
                }
                else
                {
                    point = _point[slot];
                }

                var rise = _settings.RiseEase == Ease.Linear ? k : EaseUtility.Evaluate(k, _settings.RiseEase);
                style.translate = new Translate(point.x, point.y - _settings.Rise * rise);
            }
        }

        internal void Release()
        {
            if (!_ready) return;
            for (var i = 0; i < _items.Length; i++) _items[i].RemoveFromHierarchy();
            _ready = false;
        }

        private UiHandle SpawnCore(Vector3 world, Vector2 point, bool followsWorld, string text, int variant)
        {
            if (!_ready)
            {
                WarnOnce();
                return default;
            }

            if (!_slots.TryAcquire(out var slot))
            {
                ReleaseNow(_slots.Oldest);
                _slots.TryAcquire(out slot);
            }

            var item = _items[slot];
            if (_labels[slot] != null) _labels[slot].text = text;

            var variants = _settings.Variants;
            var v = variants != null && variant >= 0 && variant < variants.Length ? variant : -1;
            if (_variant[slot] != v)
            {
                if (_variant[slot] >= 0) item.RemoveFromClassList(variants[_variant[slot]]);
                if (v >= 0) item.AddToClassList(variants[v]);
                _variant[slot] = v;
            }

            _world[slot] = world;
            _point[slot] = point;
            _followsWorld[slot] = followsWorld;
            _time[slot] = 0f;

            if (followsWorld && _camera == null) _camera = Camera.main;

            // Прозрачность и масштаб — всегда с начала жизни: слот мог закончить прошлую почти прозрачным, а точка
            // за камерой появится в кадре позже.
            item.style.opacity = 1f;
            var s = _settings.PopTime > 0f ? _settings.PopScale : 1f;
            item.style.scale = new Scale(new Vector3(s, s, 1f));

            // Первый кадр ставим сразу: иначе текст мигнёт в углу до следующего тика.
            var at = point;
            if (followsWorld && !Project(_full.panel, world, out at))
            {
                item.style.display = DisplayStyle.None;
            }
            else
            {
                item.style.display = DisplayStyle.Flex;
                item.style.translate = new Translate(at.x, at.y);
            }

            item.BringToFront();
            return _slots.HandleOf(slot);
        }

        private bool Project(IPanel panel, Vector3 world, out Vector2 point)
        {
            point = default;
            if (_camera == null || panel == null) return false;

            // За спиной камеры проекция зеркалится — такие точки не показываем.
            var view = _camera.WorldToViewportPoint(world);
            if (view.z <= 0f) return false;

            var panelPoint = RuntimePanelUtils.CameraTransformWorldToPanel(panel, world, _camera);
            point = _full.WorldToLocal(panelPoint);
            return true;
        }

        private void ReleaseNow(int slot)
        {
            if (slot < 0) return;
            _items[slot].style.display = DisplayStyle.None;
            _slots.Release(slot);
        }

        private void WarnOnce()
        {
            if (_warned) return;
            _warned = true;
            Debug.LogWarning("[AppCore.UI] Всплывающий текст не поднят: нет шаблона в UiSettings или сервис ещё не инициализирован. Шаблон: nexus ui.scaffold floating-text.");
        }
    }
}
