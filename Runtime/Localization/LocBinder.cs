using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UIElements;
using Unity.Scripting.LifecycleManagement;
using Object = UnityEngine.Object;

namespace Exerussus.AppCore.Localization
{
    /// <summary>
    /// Вторая ступень после перевода: проект дорабатывает строку — подставляет живые значения,
    /// раскрашивает куски. Работа разделена на дорогую и дешёвую часть:
    /// <see cref="Prepare"/> зовётся раз на перевод (разобрать строку, подписаться на данные),
    /// <see cref="Build"/> — на каждое изменение данных (склеить готовые куски).
    /// </summary>
    public interface ILocTextProcessor
    {
        /// <summary>
        /// Нужна ли привязка строке без ключа. Например, в ней есть токены значений, которые
        /// должны обновляться: такую строку биндер держит, хотя переводить в ней нечего.
        /// </summary>
        bool Wants(string template);

        /// <summary>
        /// Разбирает переведённую строку. Подписки на данные — через <see cref="LocBinding.Track"/>,
        /// изменение — <see cref="LocBinding.Invalidate"/> (только если видимый текст и правда
        /// изменился: значение может меняться каждый кадр, а показ — раз в секунду).
        /// <c>null</c> — дорабатывать нечего, показывается сама строка.
        /// </summary>
        object Prepare(string text, LocBinding binding);

        /// <summary>Собирает строку из разобранного состояния. Зовётся часто — без разбора и без лишних аллокаций.</summary>
        string Build(object state, LocBinding binding);
    }

    /// <summary>
    /// Элемент, который сам собирает часть своих текстов (составной компонент: строки по состоянию,
    /// форматирование). <see cref="LocBinder.BindTree"/> запоминает его и на смене языка зовёт
    /// <see cref="Relocalize"/> — после пересборки привязанных строк. Обход дерева внутрь него
    /// при этом продолжается: ключи в его вёрстке переводятся как обычно.
    /// </summary>
    public interface ILocalizedElement
    {
        void Relocalize();
    }

    /// <summary>
    /// Привязка одного элемента — лёгкий хэндл записи биндера. Её получает процессор строк: подписки на данные —
    /// <see cref="Track"/>, изменение — <see cref="Invalidate"/>. Хэндл можно хранить: после отвязки элемента он
    /// устаревает и молча ничего не делает.
    /// </summary>
    public readonly struct LocBinding : IEquatable<LocBinding>
    {
        private readonly LocBinder _owner;
        private readonly int _index;
        private readonly int _version;

        internal LocBinding(LocBinder owner, int index, int version)
        {
            _owner = owner;
            _index = index;
            _version = version;
        }

        /// <summary>Привязка ещё жива: элемент не отвязан.</summary>
        public bool IsValid => _owner != null && _owner.IsLive(_index, _version);

        /// <summary>Элемент, которому пишется текст. <c>null</c> — привязка устарела.</summary>
        public TextElement Element => _owner?.ElementOf(_index, _version);

        /// <summary>Исходная строка (ключ или текст с токенами) — источник каждой сборки.</summary>
        public string Template => _owner?.TemplateOf(_index, _version);

        /// <summary>Идёт разбор (<see cref="ILocTextProcessor.Prepare"/>): подписки можно ставить.</summary>
        public bool IsTracking => _owner != null && _owner.IsTrackingEntry(_index, _version);

        /// <summary>Контекст для логов (владелец биндера).</summary>
        public Object Context => _owner?.Context;

        /// <summary>Подписка процессора. Снимается на смене языка, при уходе элемента с панели и при отвязке.</summary>
        public void Track(IDisposable subscription)
        {
            if (subscription == null) return;
            if (_owner == null) subscription.Dispose();
            else _owner.TrackEntry(_index, _version, subscription);
        }

        /// <summary>
        /// Данные изменились — пересобрать текст. Сборка откладывается и склеивается: одна на биндер
        /// за кадр, сколько бы значений ни поменялось. Скрытый (приостановленный) биндер копит.
        /// </summary>
        public void Invalidate() => _owner?.InvalidateEntry(_index, _version);

        /// <summary>Та же запись того же биндера: хэндл годится ключом словаря и для <c>List.Remove</c> без упаковки.</summary>
        public bool Equals(LocBinding other) =>
            ReferenceEquals(_owner, other._owner) && _index == other._index && _version == other._version;

        public override bool Equals(object obj) => obj is LocBinding other && Equals(other);

        public override int GetHashCode()
        {
            unchecked
            {
                var hash = _owner != null ? System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(_owner) : 0;
                return (hash * 397 ^ _index) * 397 ^ _version;
            }
        }
    }

    /// <summary>
    /// Держатель переведённых текстов одного дерева: обходит вёрстку, переводит ключи <c>^</c>,
    /// помнит шаблоны и пересобирает тексты на смене языка и при изменении данных.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Показанный текст никогда не служит исходником: у каждого элемента хранится шаблон, и любая
    /// пересборка идёт от него. Иначе смена языка не нашла бы ключ — он уже заменён текстом.
    /// </para>
    /// <para>
    /// Хранение плоское: запись текста — структура в массиве биндера, редкое (аргументы, оформление, состояние
    /// процессора) — в отдельном объекте только у тех, кому нужно. До 32 записей элемент ищется проходом по массиву,
    /// словарь появляется у больших биндеров. На прицепление к панели подписан только текст, на данные которого
    /// подписан процессор: ему подписки нужно снимать, пока элемент снят с панели. Обычные тексты на смене языка
    /// пересобираются все, снятые с панели надолго — убираются.
    /// </para>
    /// <para>
    /// Стоимость: перевод и разбор строки — раз на язык; изменение данных — одна склейка готовых
    /// кусков, одна запись в элемент и только если видимый текст изменился. Изменения собираются
    /// в одну очередь на биндер и обрабатываются раз за кадр; <see cref="Suspend"/> (скрытый
    /// монитор) копит их до <see cref="Resume"/>.
    /// </para>
    /// <para>
    /// Страницам, попапам, фрагментам и скринам AppCore заводит биндер сам (у контроллера — свойство
    /// <c>Text</c>). Свой биндер нужен коду вне AppCore — мониторам, world-space панелям; его обязательно
    /// освобождают (<see cref="Dispose"/>), иначе подписка на <see cref="Loc.Changed"/> держит дерево.
    /// </para>
    /// <para>Только главный поток.</para>
    /// </remarks>
    [NoAutoStaticsCleanup]
    public sealed class LocBinder : IDisposable
    {
        // Снятые с панели и не возвращённые дольше этого — мусор: элемент выбросили, не отвязав.
        private const int SleepPruneFrames = 300;

        // До стольких записей элемент ищется проходом по массиву, дальше — словарь.
        private const int LinearLimit = 32;

        private const byte FlagSleeping = 1;   // снят с панели, подписки процессора сняты (только у Watching)
        private const byte FlagDirty = 2;      // данные изменились, нужна склейка
        private const byte FlagWatching = 4;   // подписан на прицепление к панели
        private const byte FlagForeign = 8;    // о записи мимо биндера уже предупредили
        private const byte FlagReturn = 16;    // снят с панели, ждём возвращения: срок уборки начнётся заново
        private const byte FlagQueued = 64;    // лежит в очереди пересборки (снимает только сама очередь)

        /// <summary>Редкое у записи: аргументы, оформление, разбор процессора, подписки.</summary>
        private sealed class Extra
        {
            public Func<string, string> Decorate;
            public string DecorateIn;
            public string DecorateOut;
            public object[] Args;
            public (string name, object value)[] Named;
            public bool Plural;
            public double Count;
            public object State;
            public string Source;
            public LocTemplate Parsed;      // разобранный литерал с аргументами: у записи строка постоянна
            public List<IDisposable> Tracked;
        }

        private struct Entry
        {
            public TextElement Element;   // null — запись свободна
            public string Template;
            public string Key;            // ключ без «^»; null — шаблон не ключ
            public string Written;
            public Extra Extra;
            public int Version;
            // Кадр, с которого элемент видели снятым с панели (уход с панели или первая уборка, заставшая его
            // снятым); −1 — на панели или ещё не видели снятым. У свободной записи — следующая свободная.
            public int OffFrame;
            public byte Flags;
        }

        private static readonly Entry[] NoEntries = new Entry[0];

        private Entry[] _entries = NoEntries;
        private int _top;                       // записи [0, _top) — живые и свободные
        private int _live;
        private int _freeHead = -1;             // свободные связаны через OffFrame
        private int _pruneAt = 64;
        private int _prunedFrame = -1;
        private Dictionary<TextElement, int> _index;

        private int _trackingIndex = -1;
        private List<long> _dirtyList;          // индекс и версия в одном long
        private List<long> _flushingList;
        private List<long> _bufferList;         // снимок записей для пересборки: индекс и версия

        // Составные элементы и кадр, с которого их видят снятыми с панели (−1 — на панели): срок тот же, что у текстов.
        private Dictionary<ILocalizedElement, int> _compositeSet;
        private List<ILocalizedElement> _compositeBufferList;
        private bool _bindEnabled;

        private List<long> _dirty => _dirtyList ??= new List<long>();
        private List<long> _flushing => _flushingList ??= new List<long>();
        private Dictionary<ILocalizedElement, int> _composites => _compositeSet ??= new Dictionary<ILocalizedElement, int>();
        private readonly bool _hasContext;

        private IVisualElementScheduledItem _flush;
        private VisualElement _flushHost;
        private bool _subscribed;
        private bool _disposed;
        private bool _suspended;

        // Обработчики на биндер, а не общие: регистрация того же делегата на элементе заменяет прежнюю, и два
        // биндера на одном элементе перехватывали бы события друг друга. Создаются при первой подписке.
        private EventCallback<DetachFromPanelEvent> _onDetach;
        private EventCallback<AttachToPanelEvent> _onAttach;
        private EventCallback<DetachFromPanelEvent> _onHostDetach;

        /// <summary>Пустышка для выключенной локализации и вью без дерева: ставит текст как есть.</summary>
        public static LocBinder Passthrough { get; } = new(null, null, false);

        /// <summary>Контекст для логов и проверки «владелец уничтожен».</summary>
        public Object Context { get; }

        /// <summary>Доработка строк после перевода. Может быть <c>null</c>.</summary>
        public ILocTextProcessor Processor { get; }

        /// <summary>Сколько элементов на руках — в отладке течь видно отсюда.</summary>
        public int BoundCount => _live;

        // Записей в массиве, живых и свободных: тесты видят, что освобождённое место переиспользуется.
        internal int SlotCount => _top;

        /// <summary>Приостановлен: изменения данных копятся, текст не пересобирается.</summary>
        public bool Suspended => _suspended;

        /// <summary>
        /// Тексты пересобраны на новом языке. Подписываются те, кто собирает строки в коде
        /// и держит их сам (у контроллеров — <c>OnLanguageChanged</c>).
        /// </summary>
        public event Action LanguageChanged
        {
            add
            {
                // Пустышка и освобождённый биндер событие не поднимут, а подписчика держали бы до конца процесса.
                if (_disposed) return;

                // Подписка на смену языка — не только с первой привязкой: свои строки биндер может и не держать.
                EnsureSubscribed();
                _languageChanged.Add(value);
            }
            remove => _languageChanged.Remove(value);
        }

        private readonly Internal.ListenerList _languageChanged = new();

        // Вью скрыто: смена языка только помечается, пересборка — при показе (SetHidden(false)).
        private bool _hidden;
        private bool _staleLanguage;
        private HashSet<string> _staleKeySet;

        /// <summary>Скрыто ли вью этого биндера (ставит раннер). Скрытые тексты пересобираются при показе.</summary>
        public bool Hidden => _hidden;

        /// <summary>
        /// Вью скрыто или показано. Пока скрыто, смена языка и пересборка таблицы только помечаются; при показе
        /// тексты пересобираются один раз.
        /// </summary>
        public void SetHidden(bool hidden)
        {
            if (_hidden == hidden) return;
            _hidden = hidden;
            if (hidden) return;

            if (_staleLanguage)
            {
                _staleLanguage = false;
                OnChanged();
            }
            else if (_staleKeySet != null && _staleKeySet.Count > 0) RefreshStale();
        }

        public LocBinder(Object context = null, ILocTextProcessor processor = null) : this(context, processor, true) { }

        private LocBinder(Object context, ILocTextProcessor processor, bool live)
        {
            Context = context;
            Processor = processor;
            _hasContext = !ReferenceEquals(context, null);

            if (!live) _disposed = true;
        }

        private void EnsureSubscribed()
        {
            if (_subscribed || _disposed) return;
            _subscribed = true;
            Loc.Changed += OnChanged;
            Loc.KeysRefreshed += OnKeysRefreshed;
        }

        // ---------- разметка ----------

        /// <summary>
        /// Обходит поддерево и берёт в работу каждый текстовый элемент с ключом (или со строкой,
        /// которую хочет процессор). Идемпотентен: связанные элементы пересобираются, новые
        /// привязываются.
        /// </summary>
        public void BindTree(VisualElement root)
        {
            if (root == null || _disposed) return;

            var enabled = Loc.Enabled;
            if (!enabled && Processor == null) return;

            EnsureSubscribed();
            PruneOncePerFrame();
            Walk(root, enabled);
        }

        /// <summary>
        /// Подготовка к обходу, который ведёт вызывающий (монтирование вью одним проходом).
        /// <c>false</c> — привязывать нечего: локализация выключена и процессора нет.
        /// </summary>
        internal bool BeginBind()
        {
            if (_disposed) return false;

            _bindEnabled = Loc.Enabled;
            if (!_bindEnabled && Processor == null) return false;

            EnsureSubscribed();
            PruneOncePerFrame();
            return true;
        }

        /// <summary>
        /// Один элемент обхода без спуска к детям. <c>false</c> — детей элемента не привязывать (поле ввода:
        /// переводится только подпись, она обработана здесь же).
        /// </summary>
        internal bool VisitForBind(VisualElement element)
        {
            if (element is ILocalizedElement composite) _composites[composite] = -1;

            if (element is TextField field)
            {
                if (field.labelElement != null) Walk(field.labelElement, _bindEnabled);
                return false;
            }

            if (element is TextElement text) VisitText(text, _bindEnabled);
            return true;
        }

        // Обход — по hierarchy, а не по contentContainer: надписи внутри компонентов
        // (у которых свой контейнер содержимого) тоже живут в обычных Label.
        private void Walk(VisualElement element, bool enabled)
        {
            if (element is ILocalizedElement composite) _composites[composite] = -1;

            // Текст, который набирает пользователь, не шаблон: у поля ввода переводим только подпись.
            if (element is TextField field)
            {
                if (field.labelElement != null) Walk(field.labelElement, enabled);
                return;
            }

            if (element is TextElement text) VisitText(text, enabled);

            var children = element.hierarchy;
            for (var i = 0; i < children.childCount; i++) Walk(children[i], enabled);
        }

        private void VisitText(TextElement text, bool enabled)
        {
            var i = Find(text);
            if (i >= 0) Refresh(i);
            else if (NeedsBinding(text.text, enabled)) Bind(text, text.text, null, null, null, false, 0);
        }

        /// <summary>
        /// Возвращает элементам их ключи вместо перевода: дерево сейчас обойдёт другой биндер, а он узнаёт ключ по тексту.
        /// Текст, который с тех пор поменяли мимо биндера, не трогается.
        /// </summary>
        internal void RestoreTemplates()
        {
            for (var i = 0; i < _top; i++)
            {
                ref var entry = ref _entries[i];
                if (entry.Element == null || entry.Template == null || entry.Extra?.Args != null || entry.Extra?.Named != null
                    || entry.Extra?.Decorate != null || (entry.Extra != null && entry.Extra.Plural)) continue;
                if (string.Equals(entry.Element.text, entry.Written, StringComparison.Ordinal)) entry.Element.text = entry.Template;
            }
        }

        // ---------- установка из кода ----------

        /// <summary>
        /// Ставит текст элементу, созданному в коде. Запоминается шаблон, а не результат, поэтому
        /// строка переживает смену языка. Повторный вызов с тем же шаблоном ничего не стоит.
        /// </summary>
        public void Set(TextElement element, string template) => SetCore(element, template, null, null, null, false, 0);

        /// <summary>
        /// Ставит текст с пост-обработкой. <paramref name="decorate"/> хранится с шаблоном и
        /// прогоняется на сборке (с кэшем по входу) — иначе смена языка стёрла бы оформление.
        /// </summary>
        public void Set(TextElement element, string template, Func<string, string> decorate) =>
            SetCore(element, template, decorate, null, null, false, 0);

        /// <summary>
        /// Ставит текст с аргументами: <c>Set(label, L.MSG_SEND_PROGRESS, recorded, total)</c>.
        /// Аргументы подставляются до живых значений — фигурные скобки в значениях игры не мешают.
        /// </summary>
        public void Set(TextElement element, string template, params object[] args) =>
            SetCore(element, template, null, args, null, false, 0, own: false);

        /// <summary>
        /// Один позиционный аргумент (<c>{0}</c>). Тот же шаблон и то же значение — ничего не стоит (без массива
        /// и упаковки), можно звать каждый кадр из <c>Tick</c>.
        /// </summary>
        public void Set<T0>(TextElement element, string template, T0 a0)
        {
            // string[] подходит сюда лучше, чем params object[], — а это список аргументов, не один.
            if (!typeof(T0).IsValueType && a0 is object[] many)
            {
                SetCore(element, template, null, many, null, false, 0, own: false);
                return;
            }

            if (Unchanged(element, template, out var x))
            {
                if (SamePositional(x, a0, false, 0d)) return;
                if (CanReuseArgs(x, 1, false))
                {
                    x.Args[0] = a0;
                    RefreshElement(element);
                    return;
                }
            }

            SetCore(element, template, null, new object[] { a0 }, null, false, 0);
        }

        /// <summary>Два позиционных аргумента — без аллокаций при тех же значениях.</summary>
        public void Set<T0, T1>(TextElement element, string template, T0 a0, T1 a1)
        {
            if (Unchanged(element, template, out var x))
            {
                if (SamePositional(x, a0, a1)) return;
                if (CanReuseArgs(x, 2, false))
                {
                    x.Args[0] = a0;
                    x.Args[1] = a1;
                    RefreshElement(element);
                    return;
                }
            }

            SetCore(element, template, null, new object[] { a0, a1 }, null, false, 0);
        }

        /// <summary>Три позиционных аргумента — без аллокаций при тех же значениях.</summary>
        public void Set<T0, T1, T2>(TextElement element, string template, T0 a0, T1 a1, T2 a2)
        {
            if (Unchanged(element, template, out var x) && SamePositional(x, a0, a1, a2)) return;
            SetCore(element, template, null, new object[] { a0, a1, a2 }, null, false, 0);
        }

        /// <summary>
        /// Ставит текст с именованным аргументом: <c>Set(label, "^POINTS_LEFT", ("count", left))</c>.
        /// Тот же шаблон и то же значение — ничего не стоит (без упаковки), можно звать каждый кадр.
        /// </summary>
        public void Set<T0>(TextElement element, string template, (string name, T0 value) a0)
        {
            if (Unchanged(element, template, out var x))
            {
                if (SameSingle(x, a0, false, 0d)) return;
                if (CanReuseNamed(x, 1, false))
                {
                    x.Named[0] = (a0.name, a0.value);
                    RefreshElement(element);
                    return;
                }
            }

            SetCore(element, template, null, null, new (string, object)[] { (a0.name, a0.value) }, false, 0);
        }

        public void Set<T0, T1>(TextElement element, string template, (string name, T0 value) a0, (string name, T1 value) a1)
        {
            if (Unchanged(element, template, out var x) && SameDouble(x, a0, a1)) return;
            SetCore(element, template, null, null, new (string, object)[] { (a0.name, a0.value), (a1.name, a1.value) }, false, 0);
        }

        public void Set<T0, T1, T2>(TextElement element, string template, (string name, T0 value) a0, (string name, T1 value) a1, (string name, T2 value) a2)
        {
            if (Unchanged(element, template, out var x) && SameTriple(x, a0, a1, a2)) return;
            SetCore(element, template, null, null,
                    new (string, object)[] { (a0.name, a0.value), (a1.name, a1.value), (a2.name, a2.value) }, false, 0);
        }

        /// <summary>Ставит текст с именованными аргументами (четыре и больше).</summary>
        public void Set(TextElement element, string template, params (string name, object value)[] named) =>
            SetCore(element, template, null, null, named, false, 0, own: false);

        /// <summary>Ставит текст с окончанием по числу: число — <c>{0}</c>.</summary>
        public void SetPlural(TextElement element, string template, double count) =>
            SetCore(element, template, null, null, null, true, count);

        /// <summary>Ставит текст с окончанием по числу (см. <see cref="Loc.Plural(string,double,object[])"/>).</summary>
        public void SetPlural(TextElement element, string template, double count, params object[] args) =>
            SetCore(element, template, null, args, null, true, count, own: false);

        /// <summary>Окончание по числу и один позиционный аргумент — без аллокаций при тех же значениях.</summary>
        public void SetPlural<T0>(TextElement element, string template, double count, T0 a0)
        {
            if (!typeof(T0).IsValueType && a0 is object[] many)
            {
                SetCore(element, template, null, many, null, true, count, own: false);
                return;
            }

            if (Unchanged(element, template, out var x) && SamePositional(x, a0, true, count)) return;
            SetCore(element, template, null, new object[] { a0 }, null, true, count);
        }

        /// <summary>Окончание по числу (<c>{0}</c>) и именованные аргументы.</summary>
        public void SetPlural(TextElement element, string template, double count, params (string name, object value)[] named) =>
            SetCore(element, template, null, null, named, true, count, own: false);

        /// <summary>Окончание по числу и один именованный аргумент — без упаковки при том же значении.</summary>
        public void SetPlural<T0>(TextElement element, string template, double count, (string name, T0 value) a0)
        {
            if (Unchanged(element, template, out var x) && SameSingle(x, a0, true, count)) return;
            SetCore(element, template, null, null, new (string, object)[] { (a0.name, a0.value) }, true, count);
        }

        /// <summary>Ставит строку как есть и снимает привязку: ключ в ней не переводится.</summary>
        public void SetRaw(TextElement element, string text)
        {
            if (element == null) return;
            if (!_disposed) ReleaseElement(element);
            SetText(element, text);
        }

        /// <summary>
        /// Пишет текст в элемент без события <c>ChangeEvent</c>: перевод — не ввод пользователя. Событие подписи всплыло
        /// бы до поля, и обработчик значения принял бы её за новое значение. У кнопки свой <c>text</c> (иконка, отдельный
        /// элемент надписи) — она пишется обычным путём.
        /// </summary>
        private static void SetText(TextElement element, string text)
        {
            if (element is Button) element.text = text;
            else ((INotifyValueChanged<string>)element).SetValueWithoutNotify(text ?? string.Empty);
        }

        // Массив аргументов записи — свой: новые значения пишутся в него без новых массивов.
        private static bool CanReuseArgs(Extra x, int length, bool plural) =>
            x != null && x.Decorate == null && x.Named == null && x.Plural == plural && x.Args != null && x.Args.Length == length;

        private static bool CanReuseNamed(Extra x, int length, bool plural) =>
            x != null && x.Decorate == null && x.Args == null && x.Plural == plural && x.Named != null && x.Named.Length == length;

        private void RefreshElement(TextElement element)
        {
            var i = Find(element);
            if (i >= 0) Refresh(i);
        }

        // Тот же шаблон у живой записи; x — её редкая часть (null — ни аргументов, ни оформления).
        private bool Unchanged(TextElement element, string template, out Extra x)
        {
            x = null;
            if (element == null || _disposed) return false;
            var i = Find(element);
            if (i < 0 || _entries[i].Template != template) return false;
            x = _entries[i].Extra;
            return true;
        }

        private void SetCore(TextElement element, string template, Func<string, string> decorate, object[] args,
                             (string name, object value)[] named, bool plural, double count, bool own = true)
        {
            if (element == null) return;

            if (!_disposed)
            {
                var i = Find(element);
                if (i >= 0 && _entries[i].Template == template)
                {
                    var x = _entries[i].Extra;
                    if (SameAs(x, decorate, args, named, plural, count)) return;

                    if (SameExceptDecorate(x, args, named, plural, count))
                    {
                        // шаблон и готовый текст — разные исходники
                        var source = WantsPattern(x?.Decorate) != WantsPattern(decorate);
                        SetDecorate(i, decorate);
                        if (source) Refresh(i);
                        else Rebuild(i);
                        return;
                    }

                    Own(ref args, ref named, own);
                    Configure(i, decorate, args, named, plural, count);
                    Refresh(i);
                    return;
                }

                if (i >= 0) Release(i);
            }

            var enabled = Loc.Enabled;
            var hasArgs = plural || decorate != null || (args != null && args.Length > 0) || (named != null && named.Length > 0);

            // Литерал с аргументами (или оформлением) держим ради них самих: повторный Set с теми же значениями обязан ничего
            // не стоить.
            if (_disposed || !(NeedsBinding(template, enabled) || (hasArgs && !string.IsNullOrEmpty(template))))
            {
                // Держать нечего: ни ключа, ни того, что хочет процессор.
                LocTemplate parsed = null;
                var text = Loc.ComposeBinding(template, args, named, plural, count, Context, ref parsed, WantsPattern(decorate));
                SetText(element, decorate != null ? Decorated(decorate, text, IsPattern(template, args, named, plural)) : text);
                return;
            }

            EnsureSubscribed();
            Own(ref args, ref named, own);
            Bind(element, template, decorate, args, named, plural, count);
        }

        // Массив вызывающего запоминать нельзя: он вправе его переиспользовать, и запись сравнивала бы массив сама с собой.
        private static void Own(ref object[] args, ref (string name, object value)[] named, bool own)
        {
            if (own) return;
            if (args != null && args.Length > 0) args = (object[])args.Clone();
            if (named != null && named.Length > 0) named = ((string name, object value)[])named.Clone();
        }

        /// <summary>Пост-обработка «подставить аргументы». Устарело: передавайте аргументы в <c>Set</c>.</summary>
        public static Func<string, string> Args(string key, params object[] args) => new ArgsDecoration(key, args).Apply;

        // Своим типом, чтобы узнать его в записи: после этой подстановки скобки уже раскрыты.
        private sealed class ArgsDecoration
        {
            private readonly string _key;
            private readonly object[] _args;

            public ArgsDecoration(string key, object[] args)
            {
                _key = key;
                _args = args;
            }

            public string Apply(string pattern) => Loc.FormatPattern(_key, pattern, _args);
        }

        // Оформление получает шаблон: внутри бывает string.Format. Скобки, которые оно не раскрыло, раскрываются после него.
        private static bool WantsPattern(Func<string, string> decorate) => decorate != null;

        private static string Decorated(Func<string, string> decorate, string text, bool pattern)
        {
            var result = decorate(text);

            // Удвоенные скобки раскрываются, только если они были в самом переводе: в подставленных данных («{{Neo}}») они — текст.
            return pattern && decorate.Target is not ArgsDecoration && !ReferenceEquals(Loc.Unescape(text), text) ? Loc.Unescape(result) : result;
        }

        /// <summary>Аргументов нет: оформление получило шаблон ключа, а не готовый текст.</summary>
        private static bool IsPattern(string template, object[] args, (string name, object value)[] named, bool plural) =>
            !plural && (args == null || args.Length == 0) && (named == null || named.Length == 0) && Loc.IsKey(template) && Loc.Enabled;

        /// <summary>Снимает привязки с элемента и поддерева.</summary>
        public void Release(VisualElement element)
        {
            if (element == null || _disposed) return;

            if (element is TextElement text) ReleaseElement(text);
            if (element is ILocalizedElement composite) _compositeSet?.Remove(composite);

            var children = element.hierarchy;
            for (var i = 0; i < children.childCount; i++) Release(children[i]);
        }

        /// <summary>Снимает все привязки. Подписка на смену языка остаётся.</summary>
        public void Clear()
        {
            // Версии растут и при очистке: старый хэндл не попадёт в новую запись на том же месте.
            for (var i = 0; i < _top; i++)
            {
                if (_entries[i].Element != null) Unhook(i);
                var version = _entries[i].Version + 1;
                _entries[i] = default;
                _entries[i].Version = version;
            }

            _generation++;
            _top = 0;
            _live = 0;
            _freeHead = -1;
            _index?.Clear();
            _compositeSet?.Clear();
            _dirtyList?.Clear();
        }

        /// <summary>
        /// Приостановить пересборку по данным (монитор скрыт или вдали). Изменения копятся и
        /// применяются одной сборкой на <see cref="Resume"/>. Смена языка обрабатывается всегда.
        /// </summary>
        public void Suspend() => _suspended = true;

        public void Resume()
        {
            if (!_suspended) return;
            _suspended = false;
            if (_dirtyList != null && _dirtyList.Count > 0) ScheduleFlush(null);
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;

            if (_subscribed)
            {
                Loc.Changed -= OnChanged;
                Loc.KeysRefreshed -= OnKeysRefreshed;
            }

            _subscribed = false;

            SetFlushHost(null);

            Clear();
            _languageChanged.Clear();
        }

        // ---------- записи ----------

        private int Find(TextElement element)
        {
            if (_index != null) return _index.TryGetValue(element, out var found) ? found : -1;

            for (var i = 0; i < _top; i++)
                if (ReferenceEquals(_entries[i].Element, element)) return i;
            return -1;
        }

        private int Allocate()
        {
            int i;
            if (_freeHead >= 0)
            {
                i = _freeHead;
                _freeHead = _entries[i].OffFrame;
            }
            else
            {
                if (_top == _entries.Length) Array.Resize(ref _entries, _entries.Length == 0 ? 8 : _entries.Length * 2);
                i = _top++;
            }

            _live++;
            return i;
        }

        private void Bind(TextElement element, string template, Func<string, string> decorate, object[] args,
                          (string name, object value)[] named, bool plural, double count)
        {
            // Снятые с панели и забытые записи не копятся: порог — от числа записей НА ПАНЕЛИ, а не от всех, иначе
            // мусор сам отодвигал бы уборку. Не чаще раза в кадр: строки могут собираться и вне панели.
            if (_live >= _pruneAt) PruneOncePerFrame();

            DropTrace(element);
            var i = Allocate();
            ref var e = ref _entries[i];
            var version = e.Version;
            e = default;
            e.Version = version;
            e.Element = element;
            e.Template = template;
            e.Key = Loc.IsKey(template) ? Loc.KeyOfTemplate(template) : null;
            e.OffFrame = -1;

            if (_index != null) _index.Add(element, i);
            else if (_live > LinearLimit)
            {
                _index = new Dictionary<TextElement, int>(_live * 2);
                for (var k = 0; k < _top; k++)
                    if (_entries[k].Element != null) _index.Add(_entries[k].Element, k);
            }

            Configure(i, decorate, args, named, plural, count);
            Refresh(i);
        }

        internal void ReleaseElement(TextElement element)
        {
            DropTrace(element);
            var i = Find(element);
            if (i >= 0) Release(i);
        }

        private void Release(int i)
        {
            var version = _entries[i].Version;
            Unhook(i);

            // Подписка процессора могла сама освободить запись (Dispose → Release): второй раз не освобождаем.
            if (_entries[i].Version != version || _entries[i].Element == null) return;

            ref var e = ref _entries[i];
            _index?.Remove(e.Element);
            e = default;
            e.Version = version + 1;
            e.OffFrame = _freeHead;
            _freeHead = i;
            _live--;
        }

        // Подписки записи: на прицепление и процессорные.
        private void Unhook(int i)
        {
            ref var e = ref _entries[i];
            if ((e.Flags & FlagWatching) != 0) e.Element.UnregisterCallback(_onDetach);
            if ((e.Flags & (FlagWatching | FlagReturn)) != 0) e.Element.UnregisterCallback(_onAttach);
            e.Flags &= unchecked((byte)~(FlagWatching | FlagReturn));

            // Снятие подписок — код процессора: массив записей мог вырасти, ссылка на запись берётся заново.
            DisposeTracked(i);
            var x = _entries[i].Extra;
            if (x != null) x.State = null;
        }

        // Запись слушает прицепление: подписки процессора снимаются на время, пока элемент снят с панели, а сборка,
        // пропущенная вне панели, догоняется при возвращении.
        private void Watch(int i)
        {
            ref var e = ref _entries[i];
            if ((e.Flags & FlagWatching) != 0) return;

            var returning = (e.Flags & FlagReturn) != 0;
            e.Flags |= FlagWatching;
            e.Element.RegisterCallback(_onDetach ??= evt => OnDetach(evt.target as TextElement));
            if (!returning) e.Element.RegisterCallback(_onAttach ??= evt => OnAttach(evt.target as TextElement));
        }

        // Обычный текст прицепление не слушает; снятый с панели — слушает, пока не вернётся: вернувшись, он снова живой, и
        // срок уборки начинается заново.
        private void WatchReturn(int i)
        {
            ref var e = ref _entries[i];
            if ((e.Flags & (FlagWatching | FlagReturn)) != 0) return;
            e.Flags |= FlagReturn;
            e.Element.RegisterCallback(_onAttach ??= evt => OnAttach(evt.target as TextElement));
        }

        internal bool IsLive(int i, int version) =>
            i >= 0 && i < _top && _entries[i].Version == version && _entries[i].Element != null;

        internal TextElement ElementOf(int i, int version) => IsLive(i, version) ? _entries[i].Element : null;

        internal string TemplateOf(int i, int version) => IsLive(i, version) ? _entries[i].Template : null;

        internal bool IsTrackingEntry(int i, int version) => _trackingIndex == i && IsLive(i, version);

        internal void TrackEntry(int i, int version, IDisposable subscription)
        {
            if (!IsTrackingEntry(i, version))
            {
                subscription.Dispose();
                return;
            }

            var x = _entries[i].Extra ??= new Extra();
            (x.Tracked ??= new List<IDisposable>(2)).Add(subscription);

            // Подписки на данные нужно снимать, пока элемент снят с панели: только такие тексты слушают прицепление.
            Watch(i);
        }

        internal void InvalidateEntry(int i, int version)
        {
            if (!IsLive(i, version)) return;

            ref var e = ref _entries[i];
            if ((e.Flags & FlagSleeping) != 0) return;

            if (e.Element.panel == null)
            {
                // Снятый с панели текст ждёт прицепления (процессор мог и не звать Track): там соберётся полностью.
                Watch(i);
                Sleep(i);
                return;
            }

            e.Flags |= FlagDirty;
            if ((e.Flags & FlagQueued) == 0)
            {
                e.Flags |= FlagQueued;
                if (_dirty.Count >= _dirtyPruneAt) PruneDirty();
                _dirty.Add(Pack(i, version));
            }

            // И у уже грязной записи: задача могла пропасть вместе с хостом — ScheduleFlush поставит новую.
            if (!_suspended) ScheduleFlush(e.Element);
        }

        private int _dirtyPruneAt = 64;

        // Освобождённая запись остаётся в очереди до пересборки, а у приостановленного биндера её может не быть долго: мёртвые
        // номера убираются, как только их набралось больше живых.
        private void PruneDirty()
        {
            var kept = 0;
            for (var k = 0; k < _dirty.Count; k++)
            {
                var packed = _dirty[k];
                if (IsLive((int)(packed & 0xFFFFFFFF), (int)(packed >> 32))) _dirty[kept++] = packed;
            }

            _dirty.RemoveRange(kept, _dirty.Count - kept);
            _dirtyPruneAt = Math.Max(64, kept * 2);
        }

        private static long Pack(int index, int version) => ((long)version << 32) | (uint)index;

        // ---------- настройка записи ----------

        private void Configure(int i, Func<string, string> decorate, object[] args, (string name, object value)[] named, bool plural, double count)
        {
            args = args != null && args.Length > 0 ? args : null;
            named = named != null && named.Length > 0 ? named : null;

            ref var e = ref _entries[i];
            var x = e.Extra;
            if (x == null)
            {
                if (decorate == null && args == null && named == null && !plural) return;
                x = e.Extra = new Extra();
            }

            x.Decorate = decorate;
            x.DecorateIn = null;
            x.DecorateOut = null;
            x.Args = args;
            x.Named = named;
            x.Plural = plural;
            x.Count = count;
        }

        private void SetDecorate(int i, Func<string, string> decorate)
        {
            ref var e = ref _entries[i];
            if (e.Extra == null && decorate == null) return;

            var x = e.Extra ??= new Extra();
            x.Decorate = decorate;
            x.DecorateIn = null;
            x.DecorateOut = null;
        }

        private static bool SameAs(Extra x, Func<string, string> decorate, object[] args, (string name, object value)[] named, bool plural, double count) =>
            Equals(x?.Decorate, decorate) && SameExceptDecorate(x, args, named, plural, count);

        /// <summary>Те же шаблон и аргументы, другое оформление: подписки не трогаем.</summary>
        private static bool SameExceptDecorate(Extra x, object[] args, (string name, object value)[] named, bool plural, double count)
        {
            var xp = x != null && x.Plural;
            return xp == plural && (!plural || x.Count.Equals(count)) && SameArgs(x?.Args, args) && SameNamed(x?.Named, named);
        }

        /// <summary>
        /// Один именованный аргумент того же значения — без упаковки: повторный <c>Set</c> с тем же числом
        /// каждый кадр ничего не стоит.
        /// </summary>
        private static bool SameSingle<T0>(Extra x, (string name, T0 value) a0, bool plural, double count) =>
            x != null && x.Decorate == null && x.Args == null && x.Plural == plural && (!plural || x.Count.Equals(count)) &&
            x.Named != null && x.Named.Length == 1 && Same(x.Named[0], a0);

        private static bool SameDouble<T0, T1>(Extra x, (string name, T0 value) a0, (string name, T1 value) a1) =>
            x != null && x.Decorate == null && x.Args == null && !x.Plural && x.Named != null && x.Named.Length == 2 &&
            Same(x.Named[0], a0) && Same(x.Named[1], a1);

        private static bool SameTriple<T0, T1, T2>(Extra x, (string name, T0 value) a0, (string name, T1 value) a1, (string name, T2 value) a2) =>
            x != null && x.Decorate == null && x.Args == null && !x.Plural && x.Named != null && x.Named.Length == 3 &&
            Same(x.Named[0], a0) && Same(x.Named[1], a1) && Same(x.Named[2], a2);

        /// <summary>Позиционные аргументы того же значения — без упаковки и без массива.</summary>
        private static bool SamePositional<T0>(Extra x, T0 a0, bool plural, double count) =>
            x != null && x.Decorate == null && x.Named == null && x.Plural == plural && (!plural || x.Count.Equals(count)) &&
            x.Args != null && x.Args.Length == 1 && SameValue(x.Args[0], a0);

        private static bool SamePositional<T0, T1>(Extra x, T0 a0, T1 a1) =>
            x != null && x.Decorate == null && x.Named == null && !x.Plural && x.Args != null && x.Args.Length == 2 &&
            SameValue(x.Args[0], a0) && SameValue(x.Args[1], a1);

        private static bool SamePositional<T0, T1, T2>(Extra x, T0 a0, T1 a1, T2 a2) =>
            x != null && x.Decorate == null && x.Named == null && !x.Plural && x.Args != null && x.Args.Length == 3 &&
            SameValue(x.Args[0], a0) && SameValue(x.Args[1], a1) && SameValue(x.Args[2], a2);

        private static bool SameValue<T>(object stored, T given) =>
            stored is T previous ? EqualityComparer<T>.Default.Equals(previous, given) : stored == null && given == null;

        private static bool Same<T>((string name, object value) stored, (string name, T value) given) =>
            string.Equals(stored.name, given.name, StringComparison.Ordinal) && SameValue(stored.value, given.value);

        private static bool SameNamed((string name, object value)[] a, (string name, object value)[] b)
        {
            var la = a?.Length ?? 0;
            var lb = b?.Length ?? 0;
            if (la != lb) return false;
            for (var i = 0; i < la; i++)
                if (!string.Equals(a[i].name, b[i].name, StringComparison.Ordinal) || !Equals(a[i].value, b[i].value)) return false;
            return true;
        }

        private static bool SameArgs(object[] a, object[] b)
        {
            var la = a?.Length ?? 0;
            var lb = b?.Length ?? 0;
            if (la != lb) return false;
            for (var i = 0; i < la; i++)
                if (!Equals(a[i], b[i])) return false;
            return true;
        }

        // ---------- сборка записи ----------

        /// <summary>Полная сборка: перевод, аргументы, разбор процессором, подписки заново.</summary>
        private void Refresh(int i)
        {
            if (_entries[i].Element == null) return;

            DisposeTracked(i);
            _entries[i].Flags &= unchecked((byte)~(FlagSleeping | FlagDirty));

            var x = _entries[i].Extra;
            var version = _entries[i].Version;

            // Перевод → проходы Pattern → аргументы → проходы Text (с владельцем биндера).
            var parsed = x?.Parsed;
            var source = x == null
                ? Loc.ComposeBinding(_entries[i].Template, null, null, false, 0, Context)
                : Loc.ComposeBinding(_entries[i].Template, x.Args, x.Named, x.Plural, x.Count, Context, ref parsed, WantsPattern(x.Decorate));
            if (x != null) x.Parsed = parsed;

            // Проход или ToString аргумента мог отвязать элемент, а его место — занять другой.
            if (!IsLive(i, version)) return;

            object state = null;
            var processor = Processor;

            // Литерал, который процессор не просил, держится только ради аргументов: в нём могут быть данные игрока.
            if (processor != null && NeedsBinding(_entries[i].Template, Loc.Enabled))
            {
                var previous = _trackingIndex;
                _trackingIndex = i;
                try { state = processor.Prepare(source, new LocBinding(this, i, version)); }
                catch (Exception e) { Debug.LogException(e, Context); }
                finally { _trackingIndex = previous; }

                // Процессор мог отвязать элемент (перестроил надписи).
                if (!IsLive(i, version)) return;
            }

            x = _entries[i].Extra;
            if (state != null || x != null)
            {
                x ??= _entries[i].Extra = new Extra();
                x.State = state;
                x.Source = source;
            }

            Write(i, source);
            if (!IsLive(i, version)) return;

            // Подписанный на данные текст вне панели: подписки ждут прицепления (и после Refresh по Set или BindTree).
            ref var entry = ref _entries[i];
            if (entry.Element.panel != null) entry.OffFrame = -1;
            else if ((entry.Flags & FlagWatching) != 0) Sleep(i);
        }

        /// <summary>Частичная сборка: только склейка из готового разбора. Перевод не перечитывается.</summary>
        private void Rebuild(int i)
        {
            ref var e = ref _entries[i];
            e.Flags &= unchecked((byte)~FlagDirty);
            if (e.Element == null || (e.Flags & FlagSleeping) != 0) return;

            var x = e.Extra;
            if (x?.Source == null)
            {
                Refresh(i);
                return;
            }

            Write(i, x.Source);
        }

        private void Write(int i, string text)
        {
            var version = _entries[i].Version;
            var x = _entries[i].Extra;

            if (x?.State != null)
            {
                try { text = Processor.Build(x.State, new LocBinding(this, i, version)); }
                catch (Exception e) { Debug.LogException(e, Context); }

                if (!IsLive(i, version)) return;
            }

            if (x?.Decorate != null)
            {
                // Оформление дорогое (регулярки), а вход часто тот же — кэш последней пары.
                if (!ReferenceEquals(text, x.DecorateIn) && text != x.DecorateIn)
                {
                    x.DecorateIn = text;
                    try { x.DecorateOut = Decorated(x.Decorate, text, IsPattern(_entries[i].Template, x.Args, x.Named, x.Plural)); }
                    catch (Exception e)
                    {
                        Debug.LogException(e, Context);
                        x.DecorateOut = text;
                    }

                    // Оформление — код игры: могло отвязать или перепривязать элемент.
                    if (!IsLive(i, version)) return;
                }

                text = x.DecorateOut;
            }

            ref var entry = ref _entries[i];
            var element = entry.Element;

            if (AppCoreDev.IsDevBuild && entry.Written != null && (entry.Flags & FlagForeign) == 0 && element.text != entry.Written)
            {
                // Кто-то пишет в элемент мимо биндера: следующая сборка его перетрёт.
                entry.Flags |= FlagForeign;
                Debug.LogWarning($"[Loc] Текст элемента «{element.name}» (шаблон «{entry.Template}») изменён в обход биндера — " +
                                 "ставьте его через Set/SetRaw, иначе смена языка вернёт шаблон.", Context);
            }

            if (text == entry.Written) return;

            entry.Written = text;
            SetText(element, text);
        }

        // ---------- панель ----------

        /// <summary>
        /// Элемент ушёл с панели: засыпаем — подписки процессора снимаются, шаблон остаётся. Вернётся
        /// (переприцепили, включили панель) — проснётся полной сборкой.
        /// </summary>
        private void OnDetach(TextElement element)
        {
            if (element == null || _disposed) return;
            var i = Find(element);
            if (i >= 0) Sleep(i);
        }

        private void OnAttach(TextElement element)
        {
            if (element == null || _disposed) return;
            var i = Find(element);
            if (i < 0) return;
            _entries[i].OffFrame = -1;
            if ((_entries[i].Flags & FlagSleeping) != 0) SafeRefresh(i);
        }

        private void Sleep(int i)
        {
            ref var e = ref _entries[i];
            if (e.Element == null) return;

            e.Flags |= FlagSleeping;
            e.OffFrame = Time.frameCount;
            DisposeTracked(i);
        }

        private void DisposeTracked(int i)
        {
            var x = _entries[i].Extra;
            var tracked = x?.Tracked;
            if (tracked == null || tracked.Count == 0) return;

            // Список забирается до вызовов: Dispose подписки может снова зайти сюда (освободить запись) — тогда
            // повторный вход ничего не делает, а каждая подписка снимается один раз.
            x.Tracked = null;
            for (var k = 0; k < tracked.Count; k++)
            {
                try { tracked[k].Dispose(); }
                catch (Exception e) { Debug.LogException(e, Context); }
            }

            tracked.Clear();
            x.Tracked ??= tracked;
        }

        // ---------- внутреннее ----------

        private bool NeedsBinding(string template, bool enabled)
        {
            if (string.IsNullOrEmpty(template)) return false;
            if (enabled && Loc.IsKey(template)) return true;
            if (Processor == null) return false;

            // Сбой на одной строке не обрывает привязку остального дерева.
            try { return Processor.Wants(template); }
            catch (Exception e)
            {
                Debug.LogException(e, Context);
                return false;
            }
        }

        /// <summary>
        /// Одна задача планировщика на биндер. Хост — любой живой элемент биндера; оторвался —
        /// берём другой.
        /// </summary>
        private void ScheduleFlush(VisualElement candidate)
        {
            if (_flush != null && _flushHost != null && _flushHost.panel != null)
            {
                if (!_flush.isActive) _flush.ExecuteLater(0);
                return;
            }

            var host = candidate != null && candidate.panel != null ? candidate : FindLiveHost();
            SetFlushHost(host);
            if (host != null) return;

            // Всё оторвано: каждая грязная запись ждёт прицепления сама (процессор мог и не звать Track).
            for (var k = 0; k < _dirty.Count; k++)
            {
                var packed = _dirty[k];
                var i = (int)(packed & 0xFFFFFFFF);
                if (!IsLive(i, (int)(packed >> 32)) || (_entries[i].Flags & FlagSleeping) != 0) continue;
                Watch(i);
                Sleep(i);
            }
        }

        /// <summary>Задача пересборки на новом хосте (или ни на каком). Уход хоста с панели слушаем сами.</summary>
        private void SetFlushHost(VisualElement host)
        {
            _flush?.Pause();
            _flush = null;
            if (_flushHost != null) _flushHost.UnregisterCallback(_onHostDetach);
            _flushHost = host;
            if (host == null) return;

            host.RegisterCallback(_onHostDetach ??= OnFlushHostDetach);
            _flush = host.schedule.Execute(Flush);
        }

        /// <summary>
        /// Хост задачи уходит с панели — задача пропадёт с ним. Тексты из уходящего поддерева засыпают до
        /// прицепления, остальным ставится новая задача на живом элементе.
        /// </summary>
        private void OnFlushHostDetach(DetachFromPanelEvent evt)
        {
            var host = _flushHost;
            if (host == null || !ReferenceEquals(evt.target, host)) return;

            SetFlushHost(null);
            if (_disposed || _dirty.Count == 0) return;

            for (var k = 0; k < _dirty.Count; k++)
            {
                var packed = _dirty[k];
                var i = (int)(packed & 0xFFFFFFFF);
                if (!IsLive(i, (int)(packed >> 32)) || (_entries[i].Flags & FlagSleeping) != 0) continue;

                var element = _entries[i].Element;
                if (element.panel != null && !IsWithin(element, host)) continue;
                Watch(i);
                Sleep(i);
            }

            if (!_suspended) ScheduleFlush(null);
        }

        private static bool IsWithin(VisualElement element, VisualElement ancestor)
        {
            for (var e = element; e != null; e = e.hierarchy.parent)
                if (ReferenceEquals(e, ancestor)) return true;
            return false;
        }

        private VisualElement FindLiveHost()
        {
            for (var k = 0; k < _dirty.Count; k++)
            {
                var packed = _dirty[k];
                var i = (int)(packed & 0xFFFFFFFF);
                if (!IsLive(i, (int)(packed >> 32)) || (_entries[i].Flags & FlagSleeping) != 0) continue;

                var element = _entries[i].Element;
                if (element.panel != null) return element;
            }

            return null;
        }

        private void Flush()
        {
            if (_disposed || _suspended) return;

            // Снимок: сборка может поставить элемент в очередь снова (значение поменялось при чтении).
            _flushing.Clear();
            _flushing.AddRange(_dirty);
            _dirty.Clear();

            // Метка очереди — до сборок и у всех: запись с висящей меткой в очередь больше не попала бы.
            for (var k = 0; k < _flushing.Count; k++)
            {
                var at = (int)(_flushing[k] & 0xFFFFFFFF);
                if (IsLive(at, (int)(_flushing[k] >> 32))) _entries[at].Flags &= unchecked((byte)~FlagQueued);
            }

            for (var k = 0; k < _flushing.Count; k++)
            {
                var packed = _flushing[k];
                var i = (int)(packed & 0xFFFFFFFF);
                if (!IsLive(i, (int)(packed >> 32)) || (_entries[i].Flags & FlagDirty) == 0) continue;   // уже собрана по Set

                // Сбой одной записи не морозит остальные: их метка «в очереди» снялась бы только вместе со сборкой.
                try { Rebuild(i); }
                catch (Exception e) { Debug.LogException(e, Context); }
            }

            _flushing.Clear();

            // Поставленные в очередь во время сборки: текущая задача ещё активна и после колбэка снимется, поэтому
            // повторный запуск — новой задачей.
            if (_dirty.Count > 0 && !_disposed && !_suspended)
            {
                var host = _flushHost != null && _flushHost.panel != null ? _flushHost : FindLiveHost();
                _flush = null;
                if (_flushHost != null) _flushHost.UnregisterCallback(_onHostDetach);
                _flushHost = null;
                SetFlushHost(host);
            }
        }

        /// <summary>
        /// Уборка: записи элементов, снятых с панели и не возвращённых дольше <see cref="SleepPruneFrames"/>
        /// кадров. Срок идёт с ухода с панели, а у текстов, которые прицепление не слушают, — с первой уборки,
        /// заставшей их снятыми: элемент, вынутый на миг (пул шаблонов, вкладки), не отпускается.
        /// </summary>
        private void Prune()
        {
            var frame = Time.frameCount;
            _prunedFrame = frame;
            var onPanel = 0;

            for (var i = 0; i < _top; i++)
            {
                ref var e = ref _entries[i];
                if (e.Element == null) continue;

                if (e.Element.panel != null)
                {
                    e.OffFrame = -1;
                    onPanel++;
                }
                else if (e.OffFrame < 0)
                {
                    e.OffFrame = frame;
                    WatchReturn(i);
                }
                else if (frame - e.OffFrame > SleepPruneFrames) Forget(i);
            }

            _pruneAt = _live + Math.Max(64, onPanel);
            PruneComposites(frame);
        }

        /// <summary>
        /// След отпущенной записи — на самом элементе, а не у биндера: выброшенный элемент он не удерживает, а вернувшийся на
        /// панель (вкладка, которую долго держали вне дерева) снова связан и показывает текущий язык.
        /// </summary>
        private sealed class Trace
        {
            public LocBinder Owner;
            public int Generation;
            public string Template;
            public string Written;
            public Extra Extra;
        }

        private void Forget(int i)
        {
            var element = _entries[i].Element;
            var x = _entries[i].Extra;
            var trace = new Trace { Owner = this, Generation = _generation, Template = _entries[i].Template, Written = _entries[i].Written, Extra = x };
            Release(i);
            if (x != null) x.State = null;
            DropTrace(element);
            _anyTrace = true;
            element.RegisterCallback<AttachToPanelEvent, Trace>(OnForgottenReturn, trace);
        }

        private int _generation;          // растёт в Clear: следы прежних записей больше ничего не привязывают
        private static bool _anyTrace;    // пока следов не было, снимать нечего

        // Элемент явно отпустили или им занялся другой биндер — вернувшись на панель, он к прежнему не привяжется.
        private static void DropTrace(TextElement element)
        {
            if (_anyTrace) element.UnregisterCallback<AttachToPanelEvent, Trace>(OnForgottenReturn);
        }

        private static readonly EventCallback<AttachToPanelEvent, Trace> OnForgottenReturn = static (e, trace) =>
        {
            if (e.currentTarget is not TextElement element) return;
            element.UnregisterCallback<AttachToPanelEvent, Trace>(OnForgottenReturn);
            var owner = trace.Owner;

            // За это время элемент мог получить другой текст или другого владельца.
            if (owner._disposed || owner._generation != trace.Generation || owner.Find(element) >= 0 || !string.Equals(element.text, trace.Written, StringComparison.Ordinal)) return;
            var x = trace.Extra;
            try { owner.Bind(element, trace.Template, x?.Decorate, x?.Args, x?.Named, x != null && x.Plural, x?.Count ?? 0d); }
            catch (Exception ex) { Debug.LogException(ex, owner.Context); }
        };

        private void PruneOncePerFrame()
        {
            if ((_live > 0 || _compositeSet != null) && _prunedFrame != Time.frameCount) Prune();
        }

        private void PruneComposites(int frame)
        {
            if (_compositeSet == null || _compositeSet.Count == 0) return;

            var buffer = _compositeBufferList ?? new List<ILocalizedElement>();
            _compositeBufferList = null;   // повторный вход возьмёт свой
            buffer.Clear();
            buffer.AddRange(_compositeSet.Keys);
            for (var i = 0; i < buffer.Count; i++)
            {
                if (buffer[i] is not VisualElement ve) continue;
                var since = _compositeSet[buffer[i]];
                if (ve.panel != null)
                {
                    if (since >= 0) _compositeSet[buffer[i]] = -1;
                }
                else if (since < 0)
                {
                    _compositeSet[buffer[i]] = frame;
                    ve.RegisterCallback(_onCompositeReturn ??= OnCompositeReturn);
                }
                else if (frame - since > SleepPruneFrames)
                {
                    _compositeSet.Remove(buffer[i]);
                    ve.UnregisterCallback(_onCompositeReturn);
                }
            }

            buffer.Clear();
            _compositeBufferList = buffer;
        }

        // Вернувшийся на панель компонент — снова живой: отсчёт до уборки начнётся с его следующего ухода.
        private EventCallback<AttachToPanelEvent> _onCompositeReturn;

        private void OnCompositeReturn(AttachToPanelEvent e)
        {
            if (e.currentTarget is not VisualElement ve) return;
            ve.UnregisterCallback(_onCompositeReturn);
            if (_compositeSet != null && ve is ILocalizedElement composite && _compositeSet.ContainsKey(composite)) _compositeSet[composite] = -1;
        }

        /// <summary>Проход пересчитал ключи (<see cref="Loc.RefreshPass(string,string)"/>): пересобрать только их.</summary>
        private void OnKeysRefreshed(IReadOnlyCollection<string> keys)
        {
            if (_disposed || _live == 0) return;

            if (_hasContext && Context == null)
            {
                Dispose();
                return;
            }

            // Скрытое вью собирает при показе: пока копятся только ключи, сами тексты не перебираются.
            if (_hidden)
            {
                // Язык сменился — при показе соберётся всё.
                if (_staleLanguage) return;
                _staleKeySet ??= new HashSet<string>(StringComparer.Ordinal);

                // Ключей больше, чем текстов: запомнить только свои, а не копию всего набора в каждом скрытом вью.
                if (keys.Count > _live && keys is ICollection<string> all)
                {
                    for (var i = 0; i < _top; i++)
                        if (_entries[i].Element != null && _entries[i].Key != null && all.Contains(_entries[i].Key)) _staleKeySet.Add(_entries[i].Key);
                    return;
                }

                if (keys is HashSet<string> same)
                    foreach (var key in same) _staleKeySet.Add(key);
                else
                    foreach (var key in keys) _staleKeySet.Add(key);
                return;
            }

            var buffer = TakeBuffer();
            Collect(keys, buffer);
            RefreshBuffered(buffer);
        }

        // Тексты с этими ключами. Снятый с панели текст уборка либо вернёт, либо отпустит.
        private void Collect(IReadOnlyCollection<string> keys, List<long> buffer)
        {
            var set = keys as ICollection<string>;
            for (var i = 0; i < _top; i++)
            {
                ref var e = ref _entries[i];
                if (e.Element == null || e.Key == null || (e.Flags & FlagSleeping) != 0) continue;
                if (set != null ? set.Contains(e.Key) : Contains(keys, e.Key)) buffer.Add(Pack(i, e.Version));
            }
        }

        // Вью показано: собрать то, что пересчитали проходы, пока оно было скрыто. Язык не менялся.
        private void RefreshStale()
        {
            var buffer = TakeBuffer();
            Collect(_staleKeySet, buffer);
            _staleKeySet.Clear();
            RefreshBuffered(buffer);
        }

        private static bool Contains(IReadOnlyCollection<string> keys, string key)
        {
            foreach (var k in keys)
                if (string.Equals(k, key, StringComparison.Ordinal)) return true;
            return false;
        }

        // Буфер на время обхода забирается: пересборка — код проекта, она может снова зайти сюда (RefreshPass из прохода), и
        // общий список вложенный обход очистил бы под внешним.
        private List<long> TakeBuffer()
        {
            var buffer = _bufferList ?? new List<long>();
            _bufferList = null;
            buffer.Clear();
            return buffer;
        }

        // Снимок индексов с версиями: пересборка может отвязать элементы (компонент перестроил надписи).
        private void RefreshBuffered(List<long> buffer)
        {
            for (var k = 0; k < buffer.Count; k++)
            {
                var packed = buffer[k];
                var i = (int)(packed & 0xFFFFFFFF);
                if (IsLive(i, (int)(packed >> 32))) SafeRefresh(i);
            }

            buffer.Clear();
            _bufferList = buffer;
        }

        // Сбой одного текста (правило окончаний, обработчик кнопки) не оставляет остальные на старом языке и не вылетает в
        // показ вью.
        private void SafeRefresh(int i)
        {
            try { Refresh(i); }
            catch (Exception e) { Debug.LogException(e, Context); }
        }

        private void OnChanged()
        {
            if (_disposed) return;

            // Владелец уничтожен, а биндер не освободили — освобождаемся сами.
            if (_hasContext && Context == null)
            {
                Dispose();
                return;
            }

            if (_hidden)
            {
                _staleLanguage = true;
                return;
            }

            Prune();

            // Обычные тексты пересобираются все, и снятые с панели: вернувшись, они уже на новом языке.
            // Подписанные на данные спят до прицепления — там проснутся полной сборкой.
            _staleKeySet?.Clear();
            var buffer = TakeBuffer();
            for (var i = 0; i < _top; i++)
            {
                ref var e = ref _entries[i];
                if (e.Element != null && (e.Flags & FlagSleeping) == 0) buffer.Add(Pack(i, e.Version));
            }

            RefreshBuffered(buffer);

            if (_compositeSet != null && _compositeSet.Count > 0)
            {
                // И снятые с панели, как тексты: вернувшись, компонент уже на новом языке. Забытых убирает Prune.
                var composites = _compositeBufferList ?? new List<ILocalizedElement>();
                _compositeBufferList = null;
                composites.Clear();
                composites.AddRange(_compositeSet.Keys);
                for (var i = 0; i < composites.Count; i++)
                {
                    try { composites[i].Relocalize(); }
                    catch (Exception e) { Debug.LogException(e, Context); }
                }

                composites.Clear();
                _compositeBufferList = composites;
            }

            _languageChanged.Invoke();
        }
    }
}
