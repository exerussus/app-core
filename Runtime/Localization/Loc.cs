using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using UnityEngine;

namespace Exerussus.AppCore.Localization
{
    /// <summary>
    /// Локализация AppCore: таблица строк из слоёв, текущий язык, окончания, история патчей.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Строка, начинающаяся с <c>^</c>, — ключ: <c>Loc.Get("^MENU_PLAY")</c> → «Играть». Любая
    /// другая строка возвращается как есть, поэтому звать можно на любом тексте.
    /// </para>
    /// <para>
    /// Таблица собирается из слоёв по порядку: встроенный <c>appcore</c>, базовая таблица
    /// проекта <c>base</c>, пакеты модулей (<see cref="SetPackages"/>), дальше слои, добавленные через <see cref="AddLayer"/>, в порядке
    /// добавления. Каждый слой дополняет и заменяет значения предыдущих; приоритетов нет —
    /// порядок решает тот, кто слои добавляет (загрузчик модов проекта). Id слоя задаёт
    /// вызывающий, он обязан быть уникальным: по нему видно в истории, кто что изменил.
    /// </para>
    /// <para>
    /// Пока локализация выключена в <see cref="LocSettings"/>, ничего не грузится и не
    /// патчится: <see cref="Get(string)"/> возвращает строку как есть, <see cref="AddLayer"/> — false.
    /// </para>
    /// </remarks>
    public static partial class Loc
    {
        public const char Prefix = '^';

        /// <summary>Id встроенного слоя AppCore.</summary>
        public const string AppCoreLayerId = "appcore";

        /// <summary>Id базовой таблицы проекта.</summary>
        public const string BaseLayerId = "base";

        private sealed class Layer
        {
            public string Id;
            public LocSource Source;
            public object Owner;
            public LocTable Table;
            public string Path;
            public int Rejected;
            public string FirstReject;

            /// <summary>Пакет, из которого слой (<see cref="SetPackages"/>). <c>null</c> — обычный слой.</summary>
            public LocPackage Package;
        }

        private static readonly List<Layer> External = new();
        private static Layer _appCoreLayer;
        private static Layer _baseLayer;

        // ключ → слот → слои, писавшие значение, по порядку (последний — победитель)
        private static readonly Dictionary<string, Dictionary<string, List<string>>> Writers = new(StringComparer.Ordinal);

        // ключ → шаги истории (только при включённой трассировке)
        private static readonly Dictionary<string, List<LocStep>> Trace = new(StringComparer.Ordinal);

        private static readonly List<LocLanguage> LanguageList = new();
        private static readonly HashSet<string> ReportedMissing = new(StringComparer.Ordinal);
        private static readonly HashSet<string> RequestedMissing = new(StringComparer.Ordinal);
        private static readonly List<string> RuntimeProtected = new();

        private static bool _initialized;

        // Включена ли локализация — кэш на горячий путь Get: настройки читаются только при
        // инициализации и при их изменении, а не на каждую строку.
        private static bool _active;

        private static bool _traceActive;
        private static string _language;

        // Язык, выбранный явно (SetLanguage) в этой сессии: он может временно пропасть из таблицы вместе с пакетом.
        private static string _wantedLanguage;
        private static string _primary;
        private static int _batchDepth;
        private static bool _batchDirty;

        /// <summary>
        /// Таблица пересобрана или сменился язык — тексты пора обновить. <see cref="LocBinder"/>
        /// подписан сам; подписываться вручную нужно только на строки, собранные в коде.
        /// </summary>
        public static event Action Changed
        {
            add => ChangedListeners.Add(value);
            remove => ChangedListeners.Remove(value);
        }

        // Рассылка без GetInvocationList: упавший подписчик не оставляет остальные тексты на старом языке.
        private static readonly Internal.ListenerList ChangedListeners = new();

        /// <summary>Подписчиков на <see cref="Changed"/> — проверка утечек при перезапуске.</summary>
        internal static int ChangedListenerCount => ChangedListeners.Count;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics()
        {
            External.Clear();
            PackageGroups.Clear();
            _appCoreLayer = null;
            _baseLayer = null;
            ClearValues();
            Writers.Clear();
            Trace.Clear();
            LanguageList.Clear();
            ReportedMissing.Clear();
            ReportedRejects.Clear();
            ReportedRules.Clear();
            RequestedMissing.Clear();
            RuntimeProtected.Clear();
            _initialized = false;
            _active = false;
            _enabledOverride = null;
            ClearResolved();
            ResetPipeline();
            _traceActive = false;
            _language = null;
            _wantedLanguage = null;
            _primary = null;
            _batchDepth = 0;
            _batchDirty = false;
            ChangedListeners.Clear();
        }

        // ================================================================ состояние

        private static LocSettings Settings => LocSettings.Current;

        /// <summary>
        /// Включена ли локализация: галочка в настройках, с поправкой на <see cref="LocSettings.DisableInBatchMode"/>
        /// и <see cref="OverrideEnabled"/>.
        /// </summary>
        public static bool Enabled
        {
            get
            {
                if (_enabledOverride.HasValue) return _enabledOverride.Value;

                var settings = Settings;
                if (settings == null || !settings.Enabled) return false;
                return !(settings.DisableInBatchMode && Application.isBatchMode);
            }
        }

        private static bool? _enabledOverride;

        /// <summary>
        /// Включить или выключить локализацию на этот запуск — до первой инициализации (выделенный сервер,
        /// тесты). Выключено — таблицы не разбираются, слои и проходы не принимаются, <c>Get("^X")</c> → «^X».
        /// </summary>
        public static void OverrideEnabled(bool enabled)
        {
            if (_initialized)
            {
                Debug.LogWarning("[Loc] OverrideEnabled после инициализации не действует — зовите его до первого обращения к Loc.");
                return;
            }

            _enabledOverride = enabled;
        }

        /// <summary>Пишется ли история ключей в этом запуске.</summary>
        public static bool TraceActive
        {
            get
            {
                EnsureInitialized();
                return _traceActive;
            }
        }

        /// <summary>Строка — ключ (начинается с <c>^</c>).</summary>
        public static bool IsKey(string text) => !string.IsNullOrEmpty(text) && text[0] == Prefix;

        /// <summary>Ключ без <c>^</c>. Строка без префикса возвращается как есть.</summary>
        public static string KeyOf(string text) => IsKey(text) ? text.Substring(1) : text;

        // ================================================================ языки

        /// <summary>Код текущего языка. Пусто — локализация выключена или таблица пуста.</summary>
        public static string Language
        {
            get
            {
                if (!EnsureInitialized()) return string.Empty;
                return _language ?? string.Empty;
            }
        }

        /// <summary>Основной язык: из него берётся непереведённое.</summary>
        public static string PrimaryLanguage
        {
            get
            {
                if (!EnsureInitialized()) return string.Empty;
                return _primary ?? string.Empty;
            }
        }

        /// <summary>Языки в порядке объявления (база, затем языки, добавленные слоями).</summary>
        public static IReadOnlyList<LocLanguage> Languages
        {
            get
            {
                EnsureInitialized();
                return LanguageList;
            }
        }

        public static LocLanguage GetLanguage(string code)
        {
            EnsureInitialized();
            return FindLanguage(code);
        }

        /// <summary>Переключает язык (и запоминает, если так настроено). False — такого языка нет.</summary>
        public static bool SetLanguage(string code)
        {
            if (!EnsureInitialized()) return false;

            var settings = Settings;
            var language = FindLanguage(code);
            if (language == null)
            {
                // Внутри Batch таблица ещё не пересобрана: язык мог принести слой той же пачки. Выберется при её закрытии.
                if (_batchDepth > 0 && _batchDirty && DeclaredLanguage(code) is { } declared)
                {
                    _wantedLanguage = declared;
                    RememberLanguage(settings, declared);
                    return true;
                }

                Debug.LogWarning($"[Loc] Языка «{code}» нет в таблице.");
                return false;
            }

            _wantedLanguage = language.Code;
            RememberLanguage(settings, language.Code);
            if (language.Code == _language) return true;

            _language = language.Code;
            ReportedMissing.Clear();
            ExpireResolved();
            RaiseChanged();
            return true;
        }

        // Сразу на диск: сами настройки пишутся только при выходе, а мобильную сборку и вкладку браузера чаще просто убивают.
        // Отказ записи (квота хранилища в браузере) смене языка не мешает.
        private static void RememberLanguage(LocSettings settings, string code)
        {
            if (settings == null || !settings.RememberChoice) return;
            try
            {
                if (PlayerPrefs.GetString(settings.PrefsKey, string.Empty) == code) return;
                PlayerPrefs.SetString(settings.PrefsKey, code);
                PlayerPrefs.Save();
            }
            catch (Exception e)
            {
                Debug.LogWarning($"[Loc] Выбор языка не записался (действует до конца запуска): {e.Message}");
            }
        }

        private static string DeclaredLanguage(string code)
        {
            foreach (var layer in AllLayers())
            foreach (var header in layer.Table.Languages)
                if (LocSlots.Same(header.Code, code)) return header.Code;
            return null;
        }

        // ================================================================ чтение

        /// <summary>Перевод ключа на заданном языке (без кэша и без проходов — для инструментов).</summary>
        public static string Get(string text, string language)
        {
            if (!IsKey(text) || !EnsureInitialized()) return text;
            return ResolveOrMissing(text.Substring(1), language, null);
        }

        /// <summary>
        /// Культура текущего языка: числа и даты в <c>{0:N1}</c> форматируются по языку игры, а не
        /// по настройкам Windows. Неизвестный код — инвариантная культура.
        /// </summary>
        public static CultureInfo Culture
        {
            get
            {
                if (_culture != null) return _culture;
                var code = EnsureInitialized() ? _language : null;
                try { _culture = string.IsNullOrEmpty(code) ? CultureInfo.InvariantCulture : CultureInfo.GetCultureInfo(code.Replace('_', '-')); }
                catch (CultureNotFoundException) { _culture = CultureInfo.InvariantCulture; }
                return _culture;
            }
        }

        /// <summary>Есть ли ключ (с <c>^</c> или без) хоть на каком-то языке.</summary>
        public static bool Has(string key)
        {
            if (string.IsNullOrEmpty(key) || !EnsureInitialized()) return false;
            return TryKeyId(KeyOf(key), out _);
        }

        /// <summary>Значение ключа с учётом фолбэков. False — нет нигде (заглушку не подставляет).</summary>
        public static bool TryGet(string key, out string value, string language = null, string form = null)
        {
            value = null;
            if (string.IsNullOrEmpty(key) || !EnsureInitialized()) return false;

            key = KeyOf(key);
            value = Find(key, language ?? _language, form);
            return value != null;
        }

        /// <summary>Значение ровно в этом слоте, без фолбэков. Для инструментов.</summary>
        public static string GetExact(string key, string language, string form = null)
        {
            if (!EnsureInitialized()) return null;
            if (!TryKeyId(KeyOf(key), out var id) || string.IsNullOrEmpty(language) || !LanguageIds.TryGetValue(language, out var lang)) return null;

            var formIndex = FormIndex(form);
            return formIndex >= 0 && TryGetSlot(_values[id], SlotOf(lang, formIndex), out var text) ? text : null;
        }

        /// <summary>Все ключи итоговой таблицы.</summary>
        public static IEnumerable<string> Keys
        {
            get
            {
                EnsureInitialized();
                return PresentKeys();
            }
        }

        /// <summary>Ключи без значения на языке (без учёта фолбэков).</summary>
        public static List<string> Untranslated(string language)
        {
            var list = new List<string>();
            if (!EnsureInitialized()) return list;

            var lang = 0;
            var hasLanguage = !string.IsNullOrEmpty(language) && LanguageIds.TryGetValue(language, out lang);
            for (var id = 0; id < KeyNames.Count; id++)
            {
                var values = _values[id];
                if (values == null) continue;
                if (!hasLanguage || !TryGetSlot(values, SlotOf(lang, 0), out _)) list.Add(KeyNames[id]);
            }

            list.Sort(StringComparer.Ordinal);
            return list;
        }

        /// <summary>Ключи, которые просили, а их нет ни на одном языке.</summary>
        public static IReadOnlyCollection<string> RequestedButMissing => RequestedMissing;

        // ================================================================ слои

        /// <summary>
        /// Добавляет слой поверх уже добавленных. Слой дополняет и заменяет значения; удалить
        /// ключ (<c>~</c>) может только не-мод, либо мод при <see cref="LocSettings.ModRemovals"/>.
        /// </summary>
        /// <param name="id">Уникальный id слоя (задаёт вызывающий). <c>appcore</c> и <c>base</c> заняты.</param>
        /// <param name="table">Таблица слоя. Хранится как есть — не меняйте её после добавления.</param>
        /// <param name="source">Кто добавляет: от этого зависят ограничения.</param>
        /// <param name="owner">Владелец — чтобы снять все его слои одним <see cref="RemoveLayers"/>.</param>
        /// <returns>False — локализация выключена, id занят или пуст, таблицы нет.</returns>
        public static bool AddLayer(string id, LocTable table, LocSource source = LocSource.Mod, object owner = null)
            => AddLayerInternal(id, table, source, owner, null);

        /// <summary>Добавляет слой из текста <c>.loc</c>. Текст с ошибками не принимается целиком.</summary>
        public static bool AddLayerFromText(string id, string text, LocSource source = LocSource.Mod, object owner = null)
        {
            if (!Enabled) return false;

            var parsed = LocFormat.Parse(text);
            if (!parsed.Ok)
            {
                Debug.LogError($"[Loc] Слой «{id}» не принят — ошибки в тексте:\n{parsed.ErrorText()}");
                return false;
            }

            return AddLayerInternal(id, parsed.Table, source, owner, null);
        }

        /// <summary>
        /// Добавляет слой из файла <c>.loc</c>. Путь запоминается: <see cref="Reload"/> перечитает файл.
        /// </summary>
        public static bool AddLayerFromFile(string id, string path, LocSource source = LocSource.Mod, object owner = null)
        {
            if (!Enabled) return false;

            var table = ReadFile(id, path);
            return table != null && AddLayerInternal(id, table, source, owner, path);
        }

        /// <summary>Снимает слой. Встроенные слои не снимаются.</summary>
        public static bool RemoveLayer(string id)
        {
            if (!_initialized || string.IsNullOrEmpty(id)) return false;

            var index = External.FindIndex(l => l.Id == id);
            if (index < 0) return false;

            External.RemoveAt(index);
            Invalidate();
            return true;
        }

        /// <summary>Снимает все слои владельца. Возвращает, сколько снято.</summary>
        public static int RemoveLayers(object owner)
        {
            if (!_initialized || owner == null) return 0;

            var removed = External.RemoveAll(l => ReferenceEquals(l.Owner, owner));
            if (removed > 0) Invalidate();
            return removed;
        }

        /// <summary>
        /// Пачка изменений: слои внутри <c>using (Loc.Batch())</c> применяются одной пересборкой
        /// и одним событием <see cref="Changed"/> на выходе.
        /// </summary>
        public static IDisposable Batch()
        {
            _batchDepth++;
            return new BatchScope(_batchSession);
        }

        // Номер сессии: пачка, которую прошлая сессия не закрыла (загрузчик завис на ожидании внутри using), после перезапуска
        // уже ничего не держит.
        private static int _batchSession;

        /// <summary>Перезапуск приложения: открытые пачки брошены, накопленное применяется.</summary>
        internal static void AbandonBatches()
        {
            if (_batchDepth == 0) return;
            _batchSession++;
            _batchDepth = 0;
            if (!_batchDirty) return;
            _batchDirty = false;
            Rebuild();
            RaiseChanged();
        }

        private sealed class BatchScope : IDisposable
        {
            private readonly int _session;
            private bool _done;

            public BatchScope(int session) => _session = session;

            public void Dispose()
            {
                if (_done) return;
                _done = true;
                if (_session != _batchSession) return;

                if (--_batchDepth > 0 || !_batchDirty) return;

                _batchDirty = false;
                Rebuild();
                RaiseChanged();
            }
        }

        /// <summary>Слои по порядку применения, включая встроенные.</summary>
        public static IReadOnlyList<LocLayerInfo> Layers
        {
            get
            {
                var list = new List<LocLayerInfo>();
                if (!EnsureInitialized()) return list;

                foreach (var layer in AllLayers())
                    list.Add(new LocLayerInfo(layer.Id, layer.Source, layer.Table.Count, layer.Path, layer.Rejected, layer.Package != null));
                return list;
            }
        }

        /// <summary>Таблица слоя как её добавили. Только для чтения.</summary>
        public static LocTable GetLayerTable(string id)
        {
            if (!EnsureInitialized()) return null;

            foreach (var layer in AllLayers())
                if (layer.Id == id) return layer.Table;
            return null;
        }

        /// <summary>Значения, которые писали несколько слоёв. Пусто, если трассировка выключена.</summary>
        public static List<LocOverride> Overrides()
        {
            var list = new List<LocOverride>();
            if (!EnsureInitialized()) return list;

            foreach (var key in Writers)
            foreach (var slot in key.Value)
                if (slot.Value.Count > 1)
                    list.Add(new LocOverride(key.Key, slot.Key, slot.Value.ToArray()));

            list.Sort((a, b) =>
            {
                var byKey = string.CompareOrdinal(a.Key, b.Key);
                return byKey != 0 ? byKey : string.CompareOrdinal(a.Slot, b.Slot);
            });
            return list;
        }

        /// <summary>Какой слой поставил показанное значение. <c>null</c> — значения в этом слоте нет или трассировка выключена.</summary>
        public static string WhereFrom(string key, string language = null, string form = null)
        {
            if (!EnsureInitialized()) return null;

            key = KeyOf(key);
            if (Writers.TryGetValue(key, out var slots) &&
                slots.TryGetValue(LocSlots.Make(language ?? _language, form), out var layers) && layers.Count > 0)
                return layers[layers.Count - 1];

            return ResolvedBy.TryGetValue(key, out var resolver) ? ResolverPrefix + resolver : null;
        }

        /// <summary>
        /// История ключа: какой слой что поставил, заменил, удалил, что отклонено и почему,
        /// и откуда в итоге берётся показанное. Пишется только при включённой трассировке
        /// (<see cref="LocSettings.Trace"/>) — иначе в истории только итог.
        /// </summary>
        /// <param name="language">Язык; <c>null</c> — все языки, итог — по текущему.</param>
        public static List<LocStep> History(string key, string language = null)
        {
            var list = new List<LocStep>();
            if (!EnsureInitialized() || string.IsNullOrEmpty(key)) return list;

            key = KeyOf(key);

            if (Trace.TryGetValue(key, out var steps))
            {
                foreach (var step in steps)
                    if (language == null || step.Language == null || LocSlots.Same(step.Language, language))
                        list.Add(step);
            }

            var target = language ?? _language;
            if (string.IsNullOrEmpty(target)) return list;

            var value = Resolve(key, target, null, out var usedLanguage);
            if (value == null && ResolvedBy.TryGetValue(key, out var resolver))
                list.Add(new LocStep { LayerId = resolver, Kind = LocStepKind.Resolved, Language = target, Value = TryResolvers(key, target, out _) });
            else if (value == null)
                list.Add(new LocStep { Kind = LocStepKind.Missing, Language = target });
            else if (!LocSlots.Same(usedLanguage, target))
                list.Add(new LocStep { Kind = LocStepKind.Fallback, Language = target, Value = value, Reason = usedLanguage });

            return list;
        }

        /// <summary>
        /// Защищает ключи от модов. Шаблон с <c>*</c> в конце — префикс. Действует со следующей
        /// пересборки (уже применённые слои пересобираются сразу).
        /// </summary>
        public static void Protect(string pattern)
        {
            if (string.IsNullOrEmpty(pattern) || RuntimeProtected.Contains(pattern)) return;

            RuntimeProtected.Add(pattern);
            if (_initialized) Invalidate();
        }

        /// <summary>Перечитывает базовую таблицу и слои из файлов, пересобирает и обновляет тексты.</summary>
        public static void Reload()
        {
            if (!_initialized)
            {
                if (EnsureInitialized()) RaiseChanged();
                return;
            }

            if (!Enabled) return;

            _baseLayer = LoadBase();
            LoadAutoPackages(false);
            ReloadPackages();

            foreach (var layer in External)
            {
                if (string.IsNullOrEmpty(layer.Path)) continue;

                var table = ReadFile(layer.Id, layer.Path);
                if (table != null) layer.Table = table;
            }

            Rebuild();
            RaiseChanged();
        }

        /// <summary>Настройки изменились (инспектор в Play Mode).</summary>
        internal static void SettingsChanged()
        {
            if (!_initialized) return;

            _active = Enabled;
            if (!_active)
            {
                ClearResolved();
                RaiseChanged();
                return;
            }

            LoadAutoPackages(false);
            Rebuild();
            RaiseChanged();
        }

        // ================================================================ внутреннее: сборка

        /// <summary>Поднимает таблицу при первом обращении. False — локализация выключена.</summary>
        private static bool EnsureInitialized()
        {
            if (_initialized) return _active;
            if (!Enabled) return false;

            _initialized = true;
            _active = true;
            _appCoreLayer = new Layer { Id = AppCoreLayerId, Source = LocSource.AppCore, Table = LocBuiltin.CreateTable() };

            // Сбой загрузки (битый ассет, маска, провайдер проекта) не вправе ни вылететь в первый же текст, ни оставить
            // локализацию «поднятой» и пустой: чего нет — нет, остальное работает.
            try { _baseLayer = LoadBase(); }
            catch (Exception e)
            {
                Debug.LogException(e);
                _baseLayer = new Layer { Id = BaseLayerId, Source = LocSource.Base, Table = new LocTable() };
            }

            try { LoadAutoPackages(false); }
            catch (Exception e) { Debug.LogException(e); }

            Rebuild();
            return true;
        }

        private static Layer LoadBase()
        {
            var settings = Settings;
            var table = new LocTable();
            var asset = settings != null ? settings.BaseTable : null;

            if (asset == null)
            {
                Debug.LogWarning("[Loc] Базовая таблица не задана в LocalizationSettings — работают только встроенные строки AppCore.");
            }
            else
            {
                var parsed = LocFormat.Parse(asset.text);
                table = parsed.Table;

                // Своя таблица с ошибками всё равно грузится: лучше половина текстов, чем ни одного.
                if (!parsed.Ok) Debug.LogError($"[Loc] Ошибки в базовой таблице:\n{parsed.ErrorText(asset.name)}");
            }

            return new Layer { Id = BaseLayerId, Source = LocSource.Base, Table = table };
        }

        private static LocTable ReadFile(string id, string path)
        {
            string text;
            try
            {
                text = File.ReadAllText(path);
            }
            catch (Exception e)
            {
                Debug.LogError($"[Loc] Слой «{id}»: не читается файл {path} — {e.Message}");
                return null;
            }

            var parsed = LocFormat.Parse(text);
            if (parsed.Ok) return parsed.Table;

            Debug.LogError($"[Loc] Слой «{id}» не принят — ошибки в файле:\n{parsed.ErrorText(Path.GetFileName(path))}");
            return null;
        }

        private static bool AddLayerInternal(string id, LocTable table, LocSource source, object owner, string path)
        {
            if (!EnsureInitialized()) return false;

            if (table == null)
            {
                Debug.LogError($"[Loc] Слой «{id}»: таблицы нет.");
                return false;
            }

            if (string.IsNullOrWhiteSpace(id))
            {
                Debug.LogError("[Loc] У слоя должен быть id — по нему видно в истории, кто что изменил.");
                return false;
            }

            if (id == AppCoreLayerId || id == BaseLayerId)
            {
                Debug.LogError($"[Loc] Id «{id}» занят встроенным слоем.");
                return false;
            }

            if (External.Exists(l => l.Id == id) || IsLayerIdTaken(id, null))
            {
                Debug.LogError($"[Loc] Слой «{id}» уже добавлен (слоем или пакетом): id слоёв должны быть уникальными.");
                return false;
            }

            if (source == LocSource.AppCore || source == LocSource.Base)
            {
                Debug.LogError($"[Loc] Слой «{id}»: источник {source} зарезервирован, используйте Project или Mod.");
                return false;
            }

            External.Add(new Layer { Id = id, Source = source, Owner = owner, Table = table, Path = path });
            Invalidate();
            return true;
        }

        private static void Invalidate()
        {
            if (_batchDepth > 0)
            {
                _batchDirty = true;
                return;
            }

            Rebuild();
            RaiseChanged();
        }

        private static IEnumerable<Layer> AllLayers()
        {
            if (_appCoreLayer != null) yield return _appCoreLayer;
            if (_baseLayer != null) yield return _baseLayer;
            foreach (var layer in PackageLayers()) yield return layer;
            foreach (var layer in External) yield return layer;
        }

        private static void Rebuild()
        {
            var settings = Settings;
            _traceActive = settings != null && settings.TraceActive;

            ClearValues();
            Writers.Clear();
            Trace.Clear();
            LanguageList.Clear();
            ReportedMissing.Clear();
            RequestedMissing.Clear();
            ClearResolved();

            foreach (var layer in AllLayers())
            {
                layer.Rejected = 0;
                layer.FirstReject = null;

                // Сбойный слой не уносит с собой таблицу: остальные применяются, виновник назван в логе.
                try
                {
                    ApplyLanguages(layer);
                    ApplyEntries(layer, settings);
                }
                catch (Exception e)
                {
                    Debug.LogError($"[Loc] Слой «{layer.Id}» применён не целиком. Причина ниже.");
                    Debug.LogException(e);
                }

                // Метод добавления слоя возвращает true, хотя часть правок не действует: без записи в логе причину не найти.
                if (layer.Rejected > 0 && ReportedRejects.Add(layer.Id))
                    Debug.LogWarning($"[Loc] Слой «{layer.Id}» (источник {layer.Source}): отклонено правок — {layer.Rejected}. Первая: {layer.FirstReject}. " +
                                     "Свой патч добавляйте с source: LocSource.Project — по умолчанию слой считается модом.");
            }

            // Основной язык: из настроек, иначе первый объявленный.
            var primary = settings != null ? FindLanguage(settings.PrimaryLanguage) : null;
            if (primary == null && LanguageList.Count > 0) primary = LanguageList[0];
            _primary = primary?.Code;

            // Желаемый язык мог появиться только сейчас — его объявил пакет или слой, добавленный после старта: выбор игрока
            // (или системный язык) применяется, как только такой язык есть.
            _language = (FindLanguage(_wantedLanguage) ?? FindLanguage(PickStartLanguage(settings)))?.Code;
        }

        // Слои, об отклонённых правках которых уже сказано: пересборка повторяется при каждом новом слое.
        private static readonly HashSet<string> ReportedRejects = new(StringComparer.Ordinal);
        private static readonly HashSet<string> ReportedRules = new(StringComparer.Ordinal);

        private static void ApplyLanguages(Layer layer)
        {
            var isMod = layer.Source == LocSource.Mod;
            foreach (var header in layer.Table.Languages)
            {
                if (!string.IsNullOrEmpty(header.Plural) && !PluralRules.Has(header.Plural) && ReportedRules.Add(header.Plural))
                    Debug.LogWarning($"[Loc] Слой «{layer.Id}», @language {header.Code}: правила окончаний «{header.Plural}» нет — берётся правило по коду языка. " +
                                     "Своё регистрируют до первого обращения к Loc: PluralRules.Register.");

                var existing = FindLanguage(header.Code);
                if (existing == null)
                {
                    LanguageList.Add(header.Clone());
                    continue;
                }

                // Мод добавляет языки, но не меняет правила игры: чужое plural= сломало бы окончания всех ключей. Пустой plural= в
                // заголовке игры — тоже правило: по коду языка.
                if (isMod)
                {
                    if (Conflicts(existing.Name, header.Name) || Conflicts(PluralRules.RuleFor(existing), header.Plural) ||
                        Conflicts(existing.Fallback ?? string.Empty, header.Fallback, true))
                        Reject(layer, null, null, null, $"@language {header.Code}: моду нельзя менять заголовок языка");
                    if (string.IsNullOrEmpty(existing.Name)) existing.Name = header.Name;
                    continue;
                }

                // Поздний слой уточняет заголовок: имя, правило окончаний, фолбэк.
                if (!string.IsNullOrEmpty(header.Name)) existing.Name = header.Name;
                if (!string.IsNullOrEmpty(header.Plural)) existing.Plural = header.Plural;
                if (!string.IsNullOrEmpty(header.Fallback)) existing.Fallback = header.Fallback;
            }
        }

        private static bool Conflicts(string current, string incoming, bool emptyToo = false) =>
            (emptyToo || !string.IsNullOrEmpty(current)) && !string.IsNullOrEmpty(incoming) && !string.Equals(current, incoming, StringComparison.Ordinal);

        private static void ApplyEntries(Layer layer, LocSettings settings)
        {
            var isMod = layer.Source == LocSource.Mod;
            var modRemovals = settings != null && settings.ModRemovals;

            foreach (var entry in layer.Table.Entries)
            {
                var key = entry.Key;

                if (isMod && IsProtected(key, settings))
                {
                    Reject(layer, key, null, null, "ключ защищён от модов");
                    continue;
                }

                if (entry.RemoveKey)
                {
                    if (isMod && !modRemovals)
                    {
                        Reject(layer, key, null, null, "модам нельзя удалять ключи (LocSettings → Моды → Mod Removals)");
                        continue;
                    }

                    RemoveKey(layer, key);
                    continue;
                }

                foreach (var value in entry.Values)
                {
                    if (value.IsRemove)
                    {
                        if (isMod && !modRemovals)
                        {
                            Reject(layer, key, value.Language, value.Form, "модам нельзя удалять значения (LocSettings → Моды → Mod Removals)");
                            continue;
                        }

                        RemoveValue(layer, key, value.Language, value.Form);
                        continue;
                    }

                    var text = value.Text;
                    if (isMod && !PassRichText(ref text, settings, out var reason))
                    {
                        Reject(layer, key, value.Language, value.Form, reason);
                        continue;
                    }

                    SetValue(layer, key, value.Language, value.Form, text, entry.Values.Count);
                }
            }
        }

        private static void SetValue(Layer layer, string key, string language, string form, string text, int expected)
        {
            var formIndex = FormIndex(form);
            if (formIndex < 0)
            {
                Reject(layer, key, language, form, $"неизвестная форма «{form}»");
                return;
            }

            var id = Intern(key);
            var previous = SetSlot(id, SlotOf(InternLanguage(language), formIndex), text, expected);

            // Кто писал значение — для WhereFrom и Overrides. Только при трассировке: в релизе это
            // удвоило бы память таблицы ради отладочного инструмента.
            if (!_traceActive) return;

            var slot = LocSlots.Make(language, form);
            if (!Writers.TryGetValue(key, out var writerSlots))
            {
                writerSlots = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
                Writers.Add(key, writerSlots);
            }

            if (!writerSlots.TryGetValue(slot, out var layers))
            {
                layers = new List<string>(1);
                writerSlots.Add(slot, layers);
            }

            layers.Add(layer.Id);

            AddStep(key, new LocStep
                {
                    LayerId = layer.Id, Source = layer.Source, Language = language, Form = form, Value = text, Previous = previous,
                    Kind = previous == null ? LocStepKind.Set : LocStepKind.Replace,
                });
        }

        private static void RemoveValue(Layer layer, string key, string language, string form)
        {
            if (!TryKeyId(key, out var id) || !LanguageIds.TryGetValue(language, out var lang)) return;

            var formIndex = FormIndex(form);
            if (formIndex < 0) return;

            var previous = RemoveSlot(id, SlotOf(lang, formIndex));
            if (previous == null) return;

            if (Writers.Count > 0 && Writers.TryGetValue(key, out var writerSlots)) writerSlots.Remove(LocSlots.Make(language, form));

            if (_traceActive)
                AddStep(key, new LocStep { LayerId = layer.Id, Source = layer.Source, Kind = LocStepKind.Remove, Language = language, Form = form, Previous = previous });
        }

        private static void RemoveKey(Layer layer, string key)
        {
            if (!TryKeyId(key, out var id)) return;

            if (_traceActive)
            {
                foreach (var value in _values[id])
                {
                    if (value.Slot == EmptySlot) continue;
                    SplitSlot(value.Slot, out var language, out var form);
                    AddStep(key, new LocStep { LayerId = layer.Id, Source = layer.Source, Kind = LocStepKind.Remove, Language = language, Form = form, Previous = value.Text });
                }
            }

            _values[id] = null;
            Writers.Remove(key);
        }

        private static void Reject(Layer layer, string key, string language, string form, string reason)
        {
            layer.Rejected++;
            layer.FirstReject ??= (key ?? "@language") + (language != null ? " / " + LocSlots.Make(language, form) : string.Empty) + " — " + reason;
            if (!_traceActive || key == null) return;

            AddStep(key, new LocStep { LayerId = layer.Id, Source = layer.Source, Kind = LocStepKind.Rejected, Language = language, Form = form, Reason = reason });
        }

        private static void AddStep(string key, LocStep step)
        {
            if (!Trace.TryGetValue(key, out var steps))
            {
                steps = new List<LocStep>(2);
                Trace.Add(key, steps);
            }

            steps.Add(step);
        }

        private static void SplitSlot(string slot, out string language, out string form)
        {
            var dot = slot.IndexOf('.');
            language = dot > 0 ? slot.Substring(0, dot) : slot;
            form = dot > 0 ? slot.Substring(dot + 1) : null;
        }

        private static bool IsProtected(string key, LocSettings settings)
        {
            if (settings != null)
                foreach (var pattern in settings.ProtectedKeys)
                    if (Matches(key, pattern)) return true;

            foreach (var pattern in RuntimeProtected)
                if (Matches(key, pattern)) return true;

            return false;
        }

        private static bool Matches(string key, string pattern)
        {
            if (string.IsNullOrEmpty(pattern)) return false;
            if (pattern[pattern.Length - 1] == '*') return key.Length >= pattern.Length - 1 && string.CompareOrdinal(key, 0, pattern, 0, pattern.Length - 1) == 0;
            return string.Equals(key, pattern, StringComparison.Ordinal);
        }

        // Теги rich text, включая краткий цвет <#RRGGBB>. Токены вида <x:id> — не разметка (их разбирает процессор проекта), пропускаются.
        private static readonly Regex TagPattern = new(@"<(/?)([A-Za-z][A-Za-z0-9\-]*)([^<>]*)>|<#[0-9A-Fa-f]{3,8}>", RegexOptions.Compiled);

        private static readonly HashSet<string> SafeTags = new(StringComparer.OrdinalIgnoreCase)
        {
            "b", "i", "u", "s", "color", "size", "sup", "sub", "mark", "br", "alpha", "noparse",
            "lowercase", "uppercase", "smallcaps", "nobr",
        };

        private static bool PassRichText(ref string text, LocSettings settings, out string reason) =>
            PassRichText(ref text, settings != null ? settings.ModRichText : LocModRichText.Validate, out reason);

        private static bool PassRichText(ref string text, LocModRichText mode, out string reason)
        {
            reason = null;
            if (mode == LocModRichText.Allow || text.IndexOf('<') < 0) return true;

            if (mode == LocModRichText.Strip)
            {
                // Вырезанный тег мог склеить соседние куски в новый (<<b>link>) — пока есть что вырезать.
                for (var pass = 0; pass < MaxStripPasses; pass++)
                {
                    var stripped = TagPattern.Replace(text, m => IsToken(m) ? m.Value : string.Empty);
                    if (stripped == text) return true;
                    text = stripped;
                }

                reason = "вложенные друг в друга теги";
                return false;
            }

            foreach (Match match in TagPattern.Matches(text))
            {
                if (IsToken(match) || !match.Groups[2].Success || SafeTags.Contains(match.Groups[2].Value)) continue;

                reason = $"тег <{match.Groups[2].Value}> не разрешён модам (LocSettings → Моды → Mod Rich Text)";
                return false;
            }

            return true;
        }

        private const int MaxStripPasses = 8;

        private static bool IsToken(Match match) => match.Groups[1].Length == 0 && match.Groups[3].Value.StartsWith(":");

        // ================================================================ внутреннее: чтение

        private static LocLanguage FindLanguage(string code)
        {
            if (string.IsNullOrEmpty(code)) return null;
            for (var i = 0; i < LanguageList.Count; i++)
                if (LocSlots.Same(LanguageList[i].Code, code)) return LanguageList[i];
            return null;
        }

        private static string PickStartLanguage(LocSettings settings)
        {
            if (LanguageList.Count == 0) return null;

            if (settings != null && settings.RememberChoice)
            {
                var saved = FindLanguage(PlayerPrefs.GetString(settings.PrefsKey, string.Empty));
                if (saved != null) return saved.Code;
            }

            var mode = settings != null ? settings.StartLanguage : LocStartLanguage.System;
            var picked = mode switch
            {
                LocStartLanguage.System => FindSystemLanguage(SystemLanguageCode()),
                LocStartLanguage.Fixed => FindLanguage(settings.FixedLanguage),
                _ => null,
            };

            return picked?.Code ?? _primary;
        }

        /// <summary>
        /// Язык системы в таблице: точный код, иначе тот же язык другого региона (pt → pt-BR, zh-TW → zh). Китайская письменность
        /// важнее региона: упрощённому не достанется традиционный, пока есть другой.
        /// </summary>
        private static LocLanguage FindSystemLanguage(string code)
        {
            var exact = FindLanguage(code);
            if (exact != null) return exact;

            var chinese = BaseOf(code) == "zh";
            var traditional = chinese && IsTraditional(code);
            LocLanguage near = null;
            for (var i = 0; i < LanguageList.Count; i++)
            {
                var language = LanguageList[i];
                if (!string.Equals(BaseOf(language.Code), BaseOf(code), StringComparison.OrdinalIgnoreCase)) continue;
                if (!chinese || IsTraditional(language.Code) == traditional) return language;
                near ??= language;
            }

            if (near != null) return near;

            // Язык, у которого раньше своего кода не было, и дальше начинает с английского, а не с основного.
            return RareSystemLanguage(code) ? FindLanguage("en") : null;
        }

        private static readonly char[] RegionMarks = { '-', '_' };

        private static string BaseOf(string code)
        {
            var dash = code != null ? code.IndexOfAny(RegionMarks) : -1;
            return dash > 0 ? code.Substring(0, dash) : code;
        }

        private static bool IsTraditional(string code) =>
            code.EndsWith("TW", StringComparison.OrdinalIgnoreCase) || code.EndsWith("HK", StringComparison.OrdinalIgnoreCase)
            || code.IndexOf("Hant", StringComparison.OrdinalIgnoreCase) >= 0;

        private static bool RareSystemLanguage(string code) => code is "ar" or "bg" or "ca" or "el" or "et" or "eu" or "fo" or "he" or "hi"
            or "hu" or "is" or "lt" or "lv" or "ro" or "sl" or "sr" or "af";

        /// <summary>Код языка системы (ISO 639-1).</summary>
        public static string SystemLanguageCode() => Application.systemLanguage switch
        {
            SystemLanguage.Russian => "ru",
            SystemLanguage.Ukrainian => "uk",
            SystemLanguage.Belarusian => "be",
            SystemLanguage.English => "en",
            SystemLanguage.German => "de",
            SystemLanguage.French => "fr",
            SystemLanguage.Spanish => "es",
            SystemLanguage.Italian => "it",
            SystemLanguage.Portuguese => "pt",
            SystemLanguage.Polish => "pl",
            SystemLanguage.Czech => "cs",
            SystemLanguage.Slovak => "sk",
            SystemLanguage.Turkish => "tr",
            SystemLanguage.Dutch => "nl",
            SystemLanguage.Swedish => "sv",
            SystemLanguage.Finnish => "fi",
            SystemLanguage.Norwegian => "no",
            SystemLanguage.Danish => "da",
            SystemLanguage.Japanese => "ja",
            SystemLanguage.Korean => "ko",
            SystemLanguage.Chinese => "zh",
            SystemLanguage.ChineseSimplified => "zh",
            SystemLanguage.ChineseTraditional => "zh-TW",
            SystemLanguage.Vietnamese => "vi",
            SystemLanguage.Thai => "th",
            SystemLanguage.Indonesian => "id",
            SystemLanguage.Afrikaans => "af",
            SystemLanguage.Arabic => "ar",
            SystemLanguage.Basque => "eu",
            SystemLanguage.Bulgarian => "bg",
            SystemLanguage.Catalan => "ca",
            SystemLanguage.Estonian => "et",
            SystemLanguage.Faroese => "fo",
            SystemLanguage.Greek => "el",
            SystemLanguage.Hebrew => "he",
            SystemLanguage.Hindi => "hi",
            SystemLanguage.Hungarian => "hu",
            SystemLanguage.Icelandic => "is",
            SystemLanguage.Latvian => "lv",
            SystemLanguage.Lithuanian => "lt",
            SystemLanguage.Romanian => "ro",
            SystemLanguage.SerboCroatian => "sr",
            SystemLanguage.Slovenian => "sl",
            _ => "en",
        };

        private static string ResolveOrMissing(string key, string language, string form)
        {
            return Find(key, language, form) ?? Missing(key);
        }

        private static string Find(string key, string language, string form)
        {
            var value = Resolve(key, language, form, out _);
            if (value != null) return value;

            var epoch = _epoch;
            value = TryResolvers(key, language, out _);

            // Резолвер мог догрузить слой с этим ключом и отказаться сам.
            return value ?? (epoch != _epoch ? Resolve(key, language, form, out _) : null);
        }

        private static string Missing(string key)
        {
            var settings = Settings;
            if (RequestedMissing.Count < MaxMisses) RequestedMissing.Add(key);

            if (settings == null || settings.WarnMissing)
                if (ReportedMissing.Count < MaxMisses && ReportedMissing.Add(key))
                    Debug.LogWarning(string.IsNullOrEmpty(key) ? "[Loc] Пустой ключ: один знак '^' без имени." : $"[Loc] Нет ключа «{key}».");

            return MissingText();
        }

        private static string MissingText()
        {
            var settings = Settings;
            return settings != null ? settings.MissingText : "???";
        }

        /// <summary>
        /// Значение по цепочке: язык → его fallback (и дальше по цепочке) → основной язык →
        /// английский. На каждом языке — сначала форма, потом основное значение.
        /// </summary>
        private static string Resolve(string key, string language, string form, out string usedLanguage)
        {
            usedLanguage = null;
            if (string.IsNullOrEmpty(key) || !TryKeyId(key, out var id)) return null;

            var slots = _values[id];
            var formIndex = FormIndex(form);
            if (formIndex < 0) formIndex = 0;

            var visited = 0;
            var current = language;

            while (!string.IsNullOrEmpty(current) && visited++ < 8)
            {
                if (TryLanguage(slots, current, formIndex, out var text))
                {
                    usedLanguage = current;
                    return text;
                }

                var next = FindLanguage(current)?.Fallback;
                if (string.IsNullOrEmpty(next) || LocSlots.Same(next, current)) break;
                current = next;
            }

            if (!string.IsNullOrEmpty(_primary) && TryLanguage(slots, _primary, formIndex, out var primary))
            {
                usedLanguage = _primary;
                return primary;
            }

            if (TryLanguage(slots, "en", formIndex, out var english))
            {
                usedLanguage = "en";
                return english;
            }

            return null;
        }

        private static void RaiseChanged() => ChangedListeners.Invoke();
    }
}
