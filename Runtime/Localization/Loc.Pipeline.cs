using System;
using System.Collections.Generic;
using System.Globalization;
using UnityEngine;

namespace Exerussus.AppCore.Localization
{
    // Путь строки: перевод слоя (или резолвер) → проходы Pattern (кэш) → аргументы → проходы Text.
    public static partial class Loc
    {
        /// <summary>Префикс в <see cref="WhereFrom"/> для значения, которое дал резолвер.</summary>
        public const string ResolverPrefix = "resolver:";

        // ================================================================ кэш переводов

        // Готовый перевод ключа на текущем языке: текст после проходов Pattern, разобранный шаблон
        // и список проходов Text, которым строка нужна. Сбрасывается при пересборке таблицы, изменении проходов
        // или резолверов. Смена языка только поднимает эпоху: слот остаётся в словарях и перезаполняется
        // на месте при первом обращении — без новых объектов и без подстроки ключа.
        private sealed class Slot
        {
            public string Key;
            public string Form;
            public int Epoch;
            public string Text;
            /// <summary>Text с раскрытыми <c>{{ }}</c> — для показа без аргументов. <c>null</c> — раскрывать нечего.</summary>
            public string Plain;
            /// <summary>С какого языка начинать поиск. <c>null</c> — с текущего.</summary>
            public string From;
            public string Language;
            public bool Missing;

            public string Shown => Plain ?? Text;
            public LocTemplate Template;
            public int[] TextPasses;
            public bool Stale;            // просили обновить посреди заполнения
            public bool Shared;           // спросили изнутри его же заполнения: слот уже у кого-то на руках
            public bool Stub;             // Text — заглушка для вложенного запроса, а не ответ
        }

        // Один и тот же слот по «^KEY» и по «KEY»: Get и GetKey не склеивают строк.
        private static readonly Dictionary<string, Slot> ByPrefixed = new(StringComparer.Ordinal);
        private static readonly Dictionary<string, Slot> ByKey = new(StringComparer.Ordinal);

        private const int CategoryCount = (int)PluralCategory.Other + 1;

        /// <summary>Язык цепочки, на котором у ключа есть хоть одно значение: его правило окончаний и его формы.</summary>
        private struct PluralLanguage
        {
            public string Code;
            public string Rule;
            public int Forms;   // бит FormIndex: 0 — основное значение
        }

        // Окончания: языки по цепочке фолбэков и слоты «язык × форма».
        private sealed class PluralEntry
        {
            public string Key;
            public int Epoch;
            public int Count;
            public PluralLanguage[] Languages = new PluralLanguage[2];
            public Slot[] Slots = new Slot[2 * CategoryCount];
        }

        private static readonly Dictionary<string, PluralEntry> PluralByPrefixed = new(StringComparer.Ordinal);
        private static readonly Dictionary<string, PluralEntry> PluralByKey = new(StringComparer.Ordinal);

        // Ключи, которых не нашёл TryGetKey: повторный вызов — один поиск в множестве.
        private static readonly HashSet<string> TryMisses = new(StringComparer.Ordinal);

        // Разобранные шаблоны по тексту: одинаковый перевод под разными ключами разбирается один раз.
        private static readonly Dictionary<string, LocTemplate> Templates = new(StringComparer.Ordinal);

        // Предупреждения раз на ключ (и на токен).
        private static readonly HashSet<string> ReportedFormat = new(StringComparer.Ordinal);
        private static readonly HashSet<string> ReportedTokens = new(StringComparer.Ordinal);

        private static CultureInfo _culture;

        /// <summary>
        /// Ключи пересчитаны проходом (<see cref="RefreshPass(string,string)"/>): строки с ними пора обновить.
        /// <see cref="LocBinder"/> подписан сам; ключи — без <c>^</c>.
        /// </summary>
        public static event Action<IReadOnlyCollection<string>> KeysRefreshed
        {
            add => KeysRefreshedListeners.Add(value);
            remove => KeysRefreshedListeners.Remove(value);
        }

        private static readonly Internal.ListenerList<IReadOnlyCollection<string>> KeysRefreshedListeners = new();

        /// <summary>Подписчиков <see cref="KeysRefreshed"/> — для проверки утечек после перезапуска.</summary>
        internal static int KeysRefreshedListenerCount => KeysRefreshedListeners.Count;

        // Тот же слот по индексу ключа: Get(LocKey) — без словаря и без хэша строки.
        private static Slot[] _slotsById = new Slot[256];

        // Эпоха кэша: слот другой эпохи перезаполняется при обращении.
        private static int _epoch = 1;

        /// <summary>
        /// Сброс кэша при смене языка: слоты и разобранные шаблоны остаются (шаблон зависит только от текста),
        /// переводы перезаполняются лениво. Аллокаций с нашей стороны нет — кроме текстов, которых раньше не было.
        /// </summary>
        private static void ExpireResolved()
        {
            _culture = null;
            _epoch++;
            ReportedFormat.Clear();
            ReportedTokens.Clear();
            ResolverMisses.Clear();
            Refused.Clear();
            TryMisses.Clear();
            ResolvedBy.Clear();
            TracedPasses.Clear();
            for (var i = 0; i < PatternPasses.Count; i++) Forget(PatternPasses[i]);
            for (var i = 0; i < TextPasses.Count; i++) Forget(TextPasses[i]);
        }

        private static void Forget(PassReg reg)
        {
            reg.Index.Clear();
            reg.Failed.Clear();
        }

        private static void ClearResolved()
        {
            _culture = null;

            // Слот, который заполняется прямо сейчас (сброс пришёл из резолвера или прохода), после этого устарел: внешний
            // вызов положит его в уже очищенный кэш, и без новой эпохи он считался бы свежим.
            _epoch++;
            Array.Clear(_slotsById, 0, _slotsById.Length);
            Array.Clear(RefKeys, 0, RefKeys.Length);
            Array.Clear(RefSlots, 0, RefSlots.Length);
            ByPrefixed.Clear();
            ByKey.Clear();
            PluralByPrefixed.Clear();
            PluralByKey.Clear();
            _looseKeys = 0;
            Templates.Clear();
            ReportedFormat.Clear();
            ReportedTokens.Clear();
            ResolverMisses.Clear();
            Refused.Clear();
            TryMisses.Clear();
            ResolvedBy.Clear();
            TracedPasses.Clear();
            for (var i = 0; i < PatternPasses.Count; i++) Forget(PatternPasses[i]);
            for (var i = 0; i < TextPasses.Count; i++) Forget(TextPasses[i]);
        }

        // ================================================================ поток (отладка)

        // Кэш слотов — обычные словари: Loc работает только на главном потоке. В редакторе и dev-сборке
        // вызов с другого потока даёт одну ошибку в лог (сравнение id потока, без аллокаций).
        private static int _mainThreadId;
        private static bool _threadReported;

        // Главный поток помечен своим флагом: проверка в каждом Get — одно чтение, без запроса текущего потока.
        [ThreadStatic] private static bool _onMainThread;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void CaptureMainThread()
        {
            _mainThreadId = System.Threading.Thread.CurrentThread.ManagedThreadId;
            _onMainThread = true;
            _threadReported = false;
        }

#if UNITY_EDITOR
        [UnityEditor.InitializeOnLoadMethod]
        private static void CaptureMainThreadInEditor()
        {
            _mainThreadId = System.Threading.Thread.CurrentThread.ManagedThreadId;
            _onMainThread = true;
        }
#endif

        [System.Diagnostics.Conditional("UNITY_EDITOR"), System.Diagnostics.Conditional("APPCORE_DEV")]
        private static void CheckThread()
        {
            if (_onMainThread || _mainThreadId == 0 || _threadReported) return;
            if (System.Threading.Thread.CurrentThread.ManagedThreadId == _mainThreadId)
            {
                _onMainThread = true;
                return;
            }

            _threadReported = true;
            Debug.LogError("[Loc] Вызов не с главного потока: Loc работает только на главном потоке, кэш переводов не потокобезопасен.");
        }

        private static void ResetPipeline()
        {
            PatternPasses.Clear();
            TextPasses.Clear();
            Resolvers.Clear();
            ReportedPassFailures.Clear();
            KeysRefreshedListeners.Clear();
            Filling.Clear();
            Resolving.Clear();
            Refused.Clear();
            _fillCalls = _resolveCalls = 0;
            _cutAt = int.MaxValue;
            _resolveCycle = false;
            Incomplete.Clear();
            Applying.Clear();
            _fillCycle = _applyCycle = false;
        }

        // Кэш по ссылке на строку перед словарём: шаблоны из вёрстки и L.X почти всегда одни и те же экземпляры,
        // и хэш содержимого строки не считается. Прямое отображение, без вытеснения по возрасту.
        private const int RefCacheSize = 1024;
        private static readonly string[] RefKeys = new string[RefCacheSize];
        private static readonly Slot[] RefSlots = new Slot[RefCacheSize];

        private static Slot SlotOf(string prefixed)
        {
            CheckThread();

            // Две ячейки на хэш: соседние ключи с одним хэшем не вытесняют друг друга по кругу.
            var at = System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(prefixed) & (RefCacheSize - 2);
            if (ReferenceEquals(RefKeys[at], prefixed)) return Fresh(RefSlots[at], true);
            if (ReferenceEquals(RefKeys[at + 1], prefixed)) return Fresh(RefSlots[at + 1], true);

            if (!ByPrefixed.TryGetValue(prefixed, out var slot))
            {
                slot = SlotOfKey(KeyOfTemplate(prefixed));
                ByPrefixed[prefixed] = slot;
            }
            else
            {
                Fresh(slot, true);
            }

            // Новое — в первую ячейку, прежнее из неё — во вторую.
            RefKeys[at + 1] = RefKeys[at];
            RefSlots[at + 1] = RefSlots[at];
            RefKeys[at] = prefixed;
            RefSlots[at] = slot;
            return slot;
        }

        // Слотов у ключей, которых в таблице нет (их дал резолвер или не дал никто), — не больше предела: ключи, собранные из id
        // объектов, иначе копились бы всю сессию. У ключей таблицы предела нет — их число конечно.
        private const int MaxLooseKeys = 4096;
        private static int _looseKeys;

        private static void CountLoose(string key)
        {
            if (TryKeyId(key, out _)) return;

            // Посреди заполнения слоты на руках у внешних вызовов: уборка подождёт следующего запроса.
            if (++_looseKeys <= MaxLooseKeys || Filling.Count > 0) return;
            _looseKeys = 1;

            // Слот убирается отовсюду сразу: у ключа он один, второй не нашёл бы RefreshPass. Показанные тексты слота не держат и
            // при обновлении заведут новый.
            DropLoose(ByKey);
            DropLoose(ByPrefixed);
            DropLoose(PluralByKey);
            DropLoose(PluralByPrefixed);
            Array.Clear(RefKeys, 0, RefKeys.Length);
            Array.Clear(RefSlots, 0, RefSlots.Length);
            Array.Clear(_slotsById, 0, _slotsById.Length);   // слоты ключей таблицы вернутся из ByKey
            ResolvedBy.Clear();
        }

        private static readonly List<string> LooseBuffer = new();

        private static void DropLoose<T>(Dictionary<string, T> cache)
        {
            LooseBuffer.Clear();
            foreach (var pair in cache)
                if (!TryKeyId(KeyOf(pair.Key), out _)) LooseBuffer.Add(pair.Key);
            for (var i = 0; i < LooseBuffer.Count; i++) cache.Remove(LooseBuffer[i]);
            LooseBuffer.Clear();
        }

        private static Slot SlotOfKey(string key)
        {
            CheckThread();
            if (ByKey.TryGetValue(key, out var slot)) return Fresh(slot, true);

            // В словарь — до заполнения: запрос того же ключа изнутри найдёт этот же слот.
            CountLoose(key);
            slot = new Slot { Key = key };
            ByKey[key] = slot;
            Fill(slot, true);

            // Резолвер мог сбросить кэш посреди заполнения, а надпись с тем же ключом — тут же завести новый слот. У ключа он
            // должен быть один: второй не нашёл бы RefreshPass.
            if (!ByKey.TryGetValue(key, out var kept)) ByKey[key] = slot;
            else if (!ReferenceEquals(kept, slot)) return Fresh(kept, true);
            return slot;
        }

        private static Slot Fresh(Slot slot, bool reportMissing)
        {
            // Пропавший ключ, спрошенный через TryGetKey, заглушки ещё не получил: её (и предупреждение) даёт первый Get.
            if (slot.Epoch != _epoch || (reportMissing && slot.Missing && slot.Text == null)) Fill(slot, reportMissing);

            // Слот заполняется прямо сейчас, а его просят изнутри: полного текста ещё нет. Отдаём то, что готово.
            else if (Filling.Count > 0 && Filling.Contains(slot))
            {
                ReportCycle(slot.Key);
                _fillCycle = true;
                slot.Shared = true;
                if (reportMissing && slot.Text == null)
                {
                    slot.Text = Missing(slot.Key);
                    slot.Stub = true;
                }
            }

            return slot;
        }

        // Ключи, чьи слоты заполняются прямо сейчас. Проход или резолвер, который при заполнении ключа (прямо или по
        // кругу) снова просит его же, получил бы бесконечную рекурсию — и переполнение стека уронило бы приложение.
        private static readonly List<Slot> Filling = new();

        // Нашёлся круг: слоты, собранные внутри внешнего заполнения, могли получить недособранного соседа. До конца внешнего
        // заполнения они помнятся (иначе N взаимно ссылающихся ключей перебирались бы N! раз), потом собираются заново.
        private static bool _fillCycle;
        private static readonly List<Slot> Incomplete = new();

        // Ключи, которые каждый раз просят новый ключ, круга не дают, но стек кончился бы и на них; два таких резолвера —
        // это ещё и 2^глубина вызовов. Глубже второго уровня вызовов не больше этого на один внешний запрос.
        private const int MaxNestedCalls = 1024;
        private static int _fillCalls;
        private static int _resolveCalls;

        private static int FillingIndex(string key, string form)
        {
            for (var i = 0; i < Filling.Count; i++)
                if (Filling[i].Key == key && Filling[i].Form == form) return i;
            return -1;
        }

        private static void ReportDeep(string key)
        {
            if (ReportedPassFailures.Add(("deep", string.Empty, 0)))
                Debug.LogError($"[Loc] Проходы и резолверы просят друг у друга всё новые ключи (сейчас «{key}») — перебор прерван, часть строк без перевода.");
        }

        private static void ReportCycle(string key)
        {
            if (ReportedPassFailures.Add(("cycle", key, 0)))
                Debug.LogError($"[Loc] Ключ «{key}» просит сам себя через проход или резолвер — вложенный запрос получил неполный перевод.");
        }

        private static void Fill(Slot slot, bool reportMissing)
        {
            // Без проходов и резолверов чужого кода внутри нет — и круга быть не может.
            if (PatternPasses.Count == 0 && TextPasses.Count == 0 && Resolvers.Count == 0)
            {
                FillCore(slot, true);
                if (slot.Missing && reportMissing) slot.Text = Missing(slot.Key);
                return;
            }

            // Предел — на каждый запрос верхнего уровня: сотни надписей, которые обновляет один сброс, делить его не должны.
            if (Filling.Count <= 2) _fillCalls = 0;
            var outer = FillingIndex(slot.Key, slot.Form);
            var deep = outer < 0 && (Filling.Count >= MaxResolveDepth || (Filling.Count > 2 && ++_fillCalls > MaxNestedCalls));
            if (outer >= 0 || deep)
            {
                // Круг через новый слот того же ключа: отдаём перевод без проходов. Полный соберёт внешний вызов. Кэш с тех пор
                // сбросили (резолвер догрузил таблицу, надпись обновляется) — это не круг: перевод уже есть.
                var reloaded = outer >= 0 && Filling[outer].Epoch != _epoch;
                _fillCycle = true;
                FillCore(slot, false);
                if (deep) ReportDeep(slot.Key);
                else if (!reloaded) ReportCycle(slot.Key);

                // После сброса окончательный ответ даст внешний вызов: ни предупреждать, ни записывать ключ в пропавшие рано.
                if (slot.Missing && reportMissing) slot.Text = reloaded ? MissingText() : Missing(slot.Key);
                Incomplete.Add(slot);
                return;
            }

            Filling.Add(slot);
            try
            {
                FillCore(slot, true);

                // Резолвер догрузил каталог (AddLayer, RefreshResolvers) и сбросил кэш: ключ теперь может быть в таблице.
                // Проход сменил своё состояние и позвал RefreshPass — готовая строка уже старая. Повтор — один.
                if (slot.Stale && Filling.Count > 1)
                {
                    slot.Stale = false;
                    slot.Epoch = 0;
                }
                else if (slot.Stale || (Filling.Count == 1 && slot.Epoch != _epoch))
                {
                    // Про кого уже известно, что он сбрасывает кэш каждый раз, второй раз не спрашиваем: на экране надписей каждый
                    // сброс обновляет все остальные. Ключ, которого не нашлось, — исключение: сброс мог принести его в таблицу.
                    if (slot.Missing || !ReportedPassFailures.Contains(("reset", slot.Key, 0))) FillCore(slot, true);
                    slot.Stale = false;
                    if (slot.Epoch != _epoch)
                    {
                        // Сбрасывает при каждом вызове: кэша у такого ключа не было бы вовсе, а каждый показ пересобирал бы всё.
                        slot.Epoch = _epoch;
                        if (ReportedPassFailures.Add(("reset", slot.Key, 0)))
                            Debug.LogError($"[Loc] Ключ «{slot.Key}»: проход или резолвер сбрасывает кэш переводов при каждом вызове — он закреплён с последним результатом.");
                    }
                }

                // Только теперь: в первый раз ключа могло не быть, а загруженная резолвером таблица его принесла.
                if (slot.Missing && reportMissing) slot.Text = Missing(slot.Key);
            }
            finally
            {
                Filling.RemoveAt(Filling.Count - 1);
                if (Filling.Count == 0) _fillCalls = 0;
                if (_fillCycle)
                {
                    if (Filling.Count > 0) Incomplete.Add(slot);
                    else
                    {
                        for (var i = 0; i < Incomplete.Count; i++)
                            if (!ReferenceEquals(Incomplete[i], slot)) Incomplete[i].Epoch = 0;
                        Incomplete.Clear();
                        _fillCycle = false;
                    }
                }
            }
        }

        // Ключа нет — Missing без текста: заглушку и предупреждение ставит тот, кто знает, окончательный ли это ответ.
        private static void FillCore(Slot slot, bool passes)
        {
            var key = slot.Key;
            var form = slot.Form;
            slot.Epoch = _epoch;
            slot.Text = null;
            slot.Plain = null;
            slot.Language = null;
            slot.Missing = false;
            slot.Stub = false;
            slot.Template = null;
            slot.TextPasses = null;

            var text = Resolve(key, slot.From ?? _language, form, out var used) ?? (passes ? TryResolvers(key, _language, out _) : null);

            if (text == null)
            {
                slot.Missing = true;
                slot.Text = null;   // могла остаться заглушка вложенного запроса
                slot.Stub = false;
                return;
            }

            slot.Text = text;
            slot.Stub = false;   // её мог поставить вложенный запрос, пока резолвер искал ответ
            slot.Language = used ?? _language;
            if (passes && PatternPasses.Count > 0) ApplyPatternPasses(slot);
            slot.Plain = Unbrace(slot.Text);
            if (!passes) return;
            if (TextPasses.Count > 0) PlanTextPasses(slot);
        }

        /// <summary>«{{» и «}}» — буквальные скобки. Токены остаются как есть: значений для них нет. <c>null</c> — удвоенных нет.</summary>
        private static string Unbrace(string text)
        {
            if (text == null || (text.IndexOf("{{", StringComparison.Ordinal) < 0 && text.IndexOf("}}", StringComparison.Ordinal) < 0)) return null;

            // Тем же разбором, что и подстановка: в «{cost:{0}}» две закрывающие скобки — разные, а не одна удвоенная.
            var template = LocTemplate.Parse(text);
            if (!template.HasArguments) return ReferenceEquals(template.Plain, text) ? null : template.Plain;

            var sb = new System.Text.StringBuilder(text.Length);
            foreach (var segment in template.Segments) sb.Append(segment.Kind == LocSegmentKind.Literal ? segment.Text : segment.Raw);
            return sb.Length == text.Length ? null : sb.ToString();
        }

        /// <summary>Текст, собранный оформлением из шаблона: удвоенные скобки, которые остались, — буквальные.</summary>
        internal static string Unescape(string text) => Unbrace(text) ?? text;

        /// <summary>
        /// Шаблон перевода как записан: с <c>{0}</c>, <c>{имя}</c> и удвоенными скобками — для своей подстановки
        /// (<c>string.Format(Loc.Pattern(key), …)</c>, <see cref="FormatPattern(string,string,object[])"/>). <see cref="Get(string)"/> отдаёт текст
        /// для показа: в нём <c>{{ }}</c> уже одинарные. Проходы стадии Text не применяются.
        /// </summary>
        public static string Pattern(string text)
        {
            if (!IsKey(text) || !EnsureInitialized()) return text;
            return SlotOf(text).Text;
        }


        private static PluralEntry PluralOf(string prefixed)
        {
            if (PluralByPrefixed.TryGetValue(prefixed, out var entry)) return FreshPlural(entry);

            entry = PluralOfKey(KeyOfTemplate(prefixed));
            PluralByPrefixed[prefixed] = entry;
            return entry;
        }

        private static PluralEntry PluralOfKey(string key)
        {
            if (PluralByKey.TryGetValue(key, out var entry)) return FreshPlural(entry);

            CountLoose(key);
            entry = new PluralEntry { Key = key };
            FreshPlural(entry);
            PluralByKey[key] = entry;
            return entry;
        }

        // Языки — та же цепочка, что у Resolve; после смены языка пересчитываются. Язык, у которого заданы только формы,
        // переведён: раньше он уступал место фолбэку, и рядом с готовыми русскими формами показывался английский.
        private static PluralEntry FreshPlural(PluralEntry entry)
        {
            if (entry.Epoch == _epoch) return entry;
            entry.Epoch = _epoch;
            entry.Count = 0;

            var values = TryKeyId(entry.Key, out var id) ? _values[id] : null;
            if (values != null)
            {
                var visited = 0;
                var current = _language;
                while (!string.IsNullOrEmpty(current) && visited++ < 8)
                {
                    AddPluralLanguage(entry, values, current);
                    var next = FindLanguage(current)?.Fallback;
                    if (string.IsNullOrEmpty(next) || LocSlots.Same(next, current)) break;
                    current = next;
                }

                AddPluralLanguage(entry, values, _primary);
                AddPluralLanguage(entry, values, "en");
            }

            // Ключа нет ни на одном языке: форма — по текущему, текст даст резолвер или заглушка.
            if (entry.Count == 0) SetPluralLanguage(entry, _language, 0);
            return entry;
        }

        private static void AddPluralLanguage(PluralEntry entry, SlotValue[] values, string code)
        {
            if (string.IsNullOrEmpty(code) || !LanguageIds.TryGetValue(code, out var language)) return;
            for (var i = 0; i < entry.Count; i++)
                if (LocSlots.Same(entry.Languages[i].Code, code)) return;

            var forms = 0;
            for (var form = 0; form <= CategoryCount; form++)
                if (TryGetSlot(values, SlotOf(language, form), out _)) forms |= 1 << form;
            if (forms != 0) SetPluralLanguage(entry, code, forms);
        }

        private static void SetPluralLanguage(PluralEntry entry, string code, int forms)
        {
            var at = entry.Count++;
            if (at == entry.Languages.Length)
            {
                Array.Resize(ref entry.Languages, at * 2);
                Array.Resize(ref entry.Slots, at * 2 * CategoryCount);
            }

            var found = FindLanguage(code);
            entry.Languages[at] = new PluralLanguage { Code = code, Rule = found != null ? PluralRules.RuleFor(found) : PluralRules.RuleFor(code), Forms = forms };

            // Слоты места переходят новому языку: их эпоха уже прошла, текст заполнится заново.
            for (var i = at * CategoryCount; i < (at + 1) * CategoryCount; i++)
                if (entry.Slots[i] != null) entry.Slots[i].From = code;
        }

        private static Slot PluralSlot(PluralEntry entry, double count)
        {
            // Первый язык цепочки, у которого есть форма для этого числа или основное значение, — каждый по своему правилу.
            var at = 0;
            var category = PluralRules.Select(entry.Languages[0].Rule, count);
            for (var i = 0; i < entry.Count; i++)
            {
                var own = i == 0 ? category : PluralRules.Select(entry.Languages[i].Rule, count);
                var bit = own == PluralCategory.Other ? 0 : (int)own + 1;
                if ((entry.Languages[i].Forms & ((1 << bit) | 1)) == 0) continue;
                at = i;
                category = own;
                break;
            }

            var index = at * CategoryCount + (int)category;
            var slot = entry.Slots[index];
            if (slot != null) return Fresh(slot, true);

            var form = category == PluralCategory.Other ? null : LocSlots.FormOf(category);

            // Место занимается до заполнения: проход, сменивший своё состояние, найдёт этот слот и пометит его устаревшим.
            slot = new Slot { Key = entry.Key, Form = form, From = entry.Languages[at].Code };
            entry.Slots[index] = slot;
            Fill(slot, true);
            return slot;
        }

        private const int MaxTemplates = 4096;

        // Запомненных промахов не больше: ключи, собранные из id объектов, иначе копились бы всю сессию.
        private const int MaxMisses = 4096;

        private static LocTemplate TemplateOf(string pattern)
        {
            if (Templates.TryGetValue(pattern, out var template)) return template;

            // Текст с живым значением (проход Pattern, FormatPattern) каждый раз новый: кэш, доросший до предела, начинается
            // заново, а не растёт всю сессию.
            if (Templates.Count >= MaxTemplates) Templates.Clear();
            template = LocTemplate.Parse(pattern);
            Templates[pattern] = template;
            return template;
        }

        // ================================================================ чтение

        /// <summary>
        /// Перевод ключа на текущем языке. Строка без <c>^</c> — как есть. Повторный вызов —
        /// поиск в словаре без аллокаций (если строку не хочет проход стадии Text).
        /// </summary>
        public static string Get(string text)
        {
            if (!IsKey(text) || !EnsureInitialized()) return text;
            var slot = SlotOf(text);
            return slot.TextPasses == null ? slot.Shown : ApplyTextPasses(slot, slot.Shown, null);
        }

        /// <summary>
        /// Перевод по сгенерированной константе <c>L.X</c>: обращение по индексу ключа, без поиска строки.
        /// Локализация выключена — возвращает шаблон с «^», как <c>Get("^X")</c>.
        /// </summary>
        public static string Get(LocKey key)
        {
            if (key.IsEmpty) return string.Empty;
            if (!EnsureInitialized()) return key.Template;

            var slot = SlotOfId(key.Id - 1);
            return slot.TextPasses == null ? slot.Shown : ApplyTextPasses(slot, slot.Shown, null);
        }

        private static Slot SlotOfId(int id)
        {
            CheckThread();
            if (id >= _slotsById.Length) Array.Resize(ref _slotsById, Math.Max(_slotsById.Length * 2, id + 1));
            var slot = _slotsById[id];
            return slot != null ? Fresh(slot, true) : _slotsById[id] = SlotOfKey(KeyNameOf(id));
        }

        /// <summary>
        /// Как <c>Get("^" + key)</c>, без склейки строк: ключ без префикса, тот же кэш. Локализация
        /// выключена — возвращает сам ключ (без «^» и без аллокаций).
        /// </summary>
        public static string GetKey(string key)
        {
            if (string.IsNullOrEmpty(key)) return key;
            if (!EnsureInitialized()) return key;

            var slot = SlotOfKey(key);
            return slot.TextPasses == null ? slot.Shown : ApplyTextPasses(slot, slot.Shown, null);
        }

        /// <summary>Перевод ключа без префикса. False — нет нигде и резолвер не дал (заглушка не подставляется).</summary>
        public static bool TryGetKey(string key, out string text)
        {
            text = null;
            if (string.IsNullOrEmpty(key) || !EnsureInitialized()) return false;

            if (ByKey.TryGetValue(key, out var slot))
            {
                Fresh(slot, false);
            }
            else
            {
                // «Необязательный ключ, иначе id» — частый путь: промах запоминается отдельно от слотов
                // (без заглушки и без предупреждения — их даст Get, если ключ всё же попросят).
                if (TryMisses.Contains(key)) return false;

                CountLoose(key);
                slot = new Slot { Key = key };
                ByKey[key] = slot;
                Fill(slot, false);

                if (ByKey.TryGetValue(key, out var kept) && !ReferenceEquals(kept, slot))
                {
                    slot = kept;   // кэш сбросили посреди заполнения, и ключ уже спросили заново
                    Fresh(slot, false);
                }
                else if (slot.Missing)
                {
                    if (!slot.Shared) ByKey.Remove(key);

                    // Внутри круга «нет» ещё не окончательное, а после сброса кэша — уже устаревшее.
                    if (!_fillCycle && !_resolveCycle && slot.Epoch == _epoch)
                    {
                        if (TryMisses.Count >= MaxMisses) TryMisses.Clear();
                        TryMisses.Add(key);
                    }

                    return false;
                }
                else
                {
                    ByKey[key] = slot;
                }
            }

            // Без текста — ключ спросили изнутри его же заполнения; заглушку этот метод не подставляет.
            if (slot.Missing || slot.Stub || slot.Text == null) return false;

            text = slot.TextPasses == null ? slot.Shown : ApplyTextPasses(slot, slot.Shown, null);
            return true;
        }

        /// <summary>
        /// Шаблон окончания для числа, без подстановки и без проходов Text. Правило — того языка, с которого
        /// строка на деле берётся (ключ без перевода показывается с фолбэка — и склоняется по его правилу).
        /// </summary>
        public static string PluralPattern(string text, double count)
        {
            if (!IsKey(text) || !EnsureInitialized()) return text;
            return PluralSlot(PluralOf(text), count).Text;
        }

        // ================================================================ подстановка

        /// <summary>Перевод без аргументов (то же, что <see cref="Get(string)"/>).</summary>
        public static string Format(string text) => Get(text);

        /// <summary>Перевод с одним позиционным аргументом <c>{0}</c> — без массива.</summary>
        public static string Format(string text, object arg0)
        {
            var args = new ObjectArg(arg0);
            return Compose(text, ref args);
        }

        /// <summary>Перевод с позиционными аргументами <c>{0}</c>, <c>{1}</c>…</summary>
        public static string Format(string text, params object[] args)
        {
            if (args == null || args.Length == 0) return Get(text);
            var source = new ObjectArgs(args);
            return Compose(text, ref source);
        }

        /// <summary>Перевод с именованным аргументом: <c>Format("^POINTS", ("count", 3))</c>. Без упаковки чисел.</summary>
        public static string Format<T0>(string text, (string name, T0 value) a0)
        {
            var args = new NamedArg<T0>(a0);
            return Compose(text, ref args);
        }

        public static string Format<T0, T1>(string text, (string name, T0 value) a0, (string name, T1 value) a1)
        {
            var args = new NamedArg<T0, T1>(a0, a1);
            return Compose(text, ref args);
        }

        public static string Format<T0, T1, T2>(string text, (string name, T0 value) a0, (string name, T1 value) a1, (string name, T2 value) a2)
        {
            var args = new NamedArg<T0, T1, T2>(a0, a1, a2);
            return Compose(text, ref args);
        }

        /// <summary>Перевод с именованными аргументами (четыре и больше).</summary>
        public static string Format(string text, params (string name, object value)[] args)
        {
            if (args == null || args.Length == 0) return Get(text);
            var source = new NamedArgs(args);
            return Compose(text, ref source);
        }

        /// <summary>Ключ без <c>^</c> с именованными аргументами.</summary>
        public static string FormatKey(string key) => GetKey(key);

        public static string FormatKey<T0>(string key, (string name, T0 value) a0)
        {
            var args = new NamedArg<T0>(a0);
            return ComposeKey(key, ref args);
        }

        public static string FormatKey<T0, T1>(string key, (string name, T0 value) a0, (string name, T1 value) a1)
        {
            var args = new NamedArg<T0, T1>(a0, a1);
            return ComposeKey(key, ref args);
        }

        public static string FormatKey<T0, T1, T2>(string key, (string name, T0 value) a0, (string name, T1 value) a1, (string name, T2 value) a2)
        {
            var args = new NamedArg<T0, T1, T2>(a0, a1, a2);
            return ComposeKey(key, ref args);
        }

        public static string FormatKey(string key, params (string name, object value)[] args)
        {
            if (args == null || args.Length == 0) return GetKey(key);
            var source = new NamedArgs(args);
            return ComposeKey(key, ref source);
        }

        /// <summary>Подставляет позиционные аргументы в уже переведённый шаблон (культура языка, предупреждение раз на ключ).</summary>
        public static string FormatPattern(string key, string pattern, object[] args)
        {
            if (args == null || args.Length == 0 || string.IsNullOrEmpty(pattern)) return pattern;
            var source = new ObjectArgs(args);
            return Render(TemplateOf(pattern), ref source, key);
        }

        /// <summary>Подставляет именованные аргументы в уже переведённый шаблон.</summary>
        public static string FormatPattern(string key, string pattern, params (string name, object value)[] args)
        {
            if (args == null || args.Length == 0 || string.IsNullOrEmpty(pattern)) return pattern;
            var source = new NamedArgs(args);
            return Render(TemplateOf(pattern), ref source, key);
        }

        /// <summary>Шаблон окончаний: число — <c>{0}</c>, остальные аргументы — <c>{1}</c> и дальше.</summary>
        public static string FormatPattern(string key, string pattern, double count, object[] args)
        {
            if (string.IsNullOrEmpty(pattern)) return pattern;
            var source = new PluralArgs<ObjectArgs>(count, new ObjectArgs(args));
            return Render(TemplateOf(pattern), ref source, key);
        }

        // ================================================================ окончания

        /// <summary>Перевод с окончанием по числу: число — <c>{0}</c>.</summary>
        public static string Plural(string text, double count)
        {
            var args = new PluralArgs<NoArgs>(count, default);
            return ComposePlural(text, ref args, count, null);
        }

        /// <summary>Окончание по целому числу без массива параметров.</summary>
        public static string Plural(string text, int count) => Plural(text, (double)count);

        /// <summary>
        /// Перевод с окончанием по числу. Форма выбирается правилом языка строки; число подставляется
        /// как <c>{0}</c>, остальные аргументы — <c>{1}</c> и дальше. Нет нужной формы — основное значение.
        /// </summary>
        public static string Plural(string text, double count, params object[] args)
        {
            var source = new PluralArgs<ObjectArgs>(count, new ObjectArgs(args));
            return ComposePlural(text, ref source, count, null);
        }

        /// <inheritdoc cref="Plural(string,double,object[])"/>
        public static string Plural(string text, int count, params object[] args) => Plural(text, (double)count, args);

        /// <summary>Окончание по числу (<c>{0}</c>) и именованные аргументы.</summary>
        public static string Plural(string text, double count, params (string name, object value)[] args)
        {
            var source = new PluralArgs<NamedArgs>(count, new NamedArgs(args));
            return ComposePlural(text, ref source, count, null);
        }

        /// <summary>Окончание по целому числу и именованные аргументы.</summary>
        public static string Plural(string text, int count, params (string name, object value)[] args) => Plural(text, (double)count, args);

        /// <summary>Окончание по ключу без <c>^</c>.</summary>
        public static string PluralKey(string key, double count)
        {
            var args = new PluralArgs<NoArgs>(count, default);
            return ComposePluralKey(key, ref args, count);
        }

        public static string PluralKey<T0>(string key, double count, (string name, T0 value) a0)
        {
            var args = new PluralArgs<NamedArg<T0>>(count, new NamedArg<T0>(a0));
            return ComposePluralKey(key, ref args, count);
        }

        public static string PluralKey<T0, T1>(string key, double count, (string name, T0 value) a0, (string name, T1 value) a1)
        {
            var args = new PluralArgs<NamedArg<T0, T1>>(count, new NamedArg<T0, T1>(a0, a1));
            return ComposePluralKey(key, ref args, count);
        }

        public static string PluralKey(string key, double count, params (string name, object value)[] args)
        {
            var source = new PluralArgs<NamedArgs>(count, new NamedArgs(args));
            return ComposePluralKey(key, ref source, count);
        }

        /// <summary>Удваивает <c>{</c> и <c>}</c>: данные игры, вставленные в шаблон, не разберутся как токены.</summary>
        public static string Escape(string text)
        {
            if (string.IsNullOrEmpty(text) || (text.IndexOf('{') < 0 && text.IndexOf('}') < 0)) return text;
            return text.Replace("{", "{{").Replace("}", "}}");
        }

        // ================================================================ внутреннее: сборка строки

        private static string Compose<TArgs>(string text, ref TArgs args) where TArgs : struct, ILocArgs
        {
            if (!IsKey(text) || !EnsureInitialized()) return RenderLoose(text, ref args);
            return Finish(SlotOf(text), ref args, null);
        }

        private static string ComposeKey<TArgs>(string key, ref TArgs args) where TArgs : struct, ILocArgs
        {
            if (string.IsNullOrEmpty(key)) return key;
            if (!EnsureInitialized()) return key;
            return Finish(SlotOfKey(key), ref args, null);
        }

        private static string ComposePlural<TArgs>(string text, ref TArgs args, double count, object owner) where TArgs : struct, ILocArgs
        {
            if (!IsKey(text) || !EnsureInitialized()) return RenderLoose(text, ref args);
            return Finish(PluralSlot(PluralOf(text), count), ref args, owner);
        }

        private static string ComposePluralKey<TArgs>(string key, ref TArgs args, double count) where TArgs : struct, ILocArgs
        {
            if (string.IsNullOrEmpty(key)) return key;
            if (!EnsureInitialized()) return key;
            return Finish(PluralSlot(PluralOfKey(key), count), ref args, null);
        }

        /// <summary>Сборка для <see cref="LocBinder"/>: позиционные и именованные аргументы, окончания, владелец.</summary>
        internal static string ComposeBinding(string template, object[] args, (string name, object value)[] named, bool plural, double count, object owner)
        {
            LocTemplate parsed = null;
            return ComposeBinding(template, args, named, plural, count, owner, ref parsed);
        }

        /// <param name="raw">Без аргументов отдать шаблон с «{{ }}»: значения в него подставит оформление (<see cref="LocBinder.Args"/>).</param>
        /// <param name="parsed">Разобранный литерал (не ключ) — хранит его запись биндера: строка у неё постоянна.</param>
        internal static string ComposeBinding(string template, object[] args, (string name, object value)[] named, bool plural, double count,
                                              object owner, ref LocTemplate parsed, bool raw = false)
        {
            var source = new MixedArgs(args, named);
            var hasArgs = (args != null && args.Length > 0) || (named != null && named.Length > 0);

            if (plural)
            {
                var pluralArgs = new PluralArgs<MixedArgs>(count, source);
                if (!IsKey(template)) return RenderLoose(template, ref pluralArgs, ref parsed);
                return ComposePlural(template, ref pluralArgs, count, owner);
            }

            if (!IsKey(template) || !EnsureInitialized()) return hasArgs ? RenderLoose(template, ref source, ref parsed) : template;

            var slot = SlotOf(template);
            if (!hasArgs)
            {
                var shown = raw ? slot.Text : slot.Shown;
                return slot.TextPasses == null ? shown : ApplyTextPasses(slot, shown, owner);
            }

            return Finish(slot, ref source, owner);
        }

        private static string Finish<TArgs>(Slot slot, ref TArgs args, object owner) where TArgs : struct, ILocArgs
        {
            if (slot.Missing) return slot.Text;

            slot.Template ??= TemplateOf(slot.Text);
            var text = slot.Template.NeedsRender ? Render(slot.Template, ref args, slot.Key) : slot.Text;
            return slot.TextPasses == null ? text : ApplyTextPasses(slot, text, owner);
        }

        // Строка без ключа (или локализация выключена): подстановка без кэша шаблона — такие строки
        // бывают собраны на лету, и кэш по ним рос бы без конца.
        private static string RenderLoose<TArgs>(string text, ref TArgs args) where TArgs : struct, ILocArgs
        {
            if (string.IsNullOrEmpty(text) || text.IndexOf('{') < 0) return text;
            return Render(LocTemplate.Parse(text), ref args, null);
        }

        private static string RenderLoose<TArgs>(string text, ref TArgs args, ref LocTemplate parsed) where TArgs : struct, ILocArgs
        {
            if (string.IsNullOrEmpty(text) || text.IndexOf('{') < 0) return text;
            return Render(parsed ??= LocTemplate.Parse(text), ref args, null);
        }

        private static string Render<TArgs>(LocTemplate template, ref TArgs args, string key) where TArgs : struct, ILocArgs
        {
            string result;
            bool missingPositional;
            string unknownName;
            try
            {
                result = template.Render(ref args, Culture, out missingPositional, out unknownName);
            }
            catch (Exception e)
            {
                if (ReportedFormat.Add(key ?? string.Empty))
                    Debug.LogWarning($"[Loc] Перевод «{key}» не собрался: {e.Message}. Шаблон: «{template.Source}».");
                return template.Source;
            }

            if (missingPositional && ReportedFormat.Add(key ?? string.Empty))
                Debug.LogWarning($"[Loc] Перевод «{key}» не подходит под аргументы: «{template.Source}».");

            if (unknownName != null)
            {
                var settings = Settings;
                if (settings != null && settings.WarnUnknownTokens && ReportedTokens.Add((key ?? string.Empty) + "\n" + unknownName))
                    Debug.LogWarning($"[Loc] «{key}»: токен {{{unknownName}}} без аргумента — остался в строке.");
            }

            return result;
        }

        // ================================================================ проходы

        private sealed class PassReg
        {
            public string Id;
            public ILocPass Pass;
            public LocPassStage Stage;
            public object Owner;
            public LocSource Source;

            // зависимость → ключи, которым она нужна
            public readonly Dictionary<string, HashSet<string>> Index = new(StringComparer.Ordinal);

            // ключи, на которых Wants упал: их переспросит полное обновление
            public readonly HashSet<string> Failed = new(StringComparer.Ordinal);
        }

        private static readonly List<PassReg> PatternPasses = new();
        private static readonly List<PassReg> TextPasses = new();
        private static List<string> _dependencies;
        private static readonly HashSet<(string, string, int)> ReportedPassFailures = new();
        private static readonly HashSet<string> TracedPasses = new(StringComparer.Ordinal);

        /// <summary>
        /// Подключает проход. Порядок применения — порядок добавления (отдельно по стадиям), приоритетов нет.
        /// Строки, которые проход хочет, пересобираются.
        /// </summary>
        /// <param name="id">Уникальный id прохода (задаёт вызывающий).</param>
        /// <param name="source">Проход мода (<see cref="LocSource.Mod"/>) подчиняется тем же правилам, что слои модов.</param>
        /// <returns>False — локализация выключена, id занят или пуст, прохода нет.</returns>
        public static bool AddPass(string id, ILocPass pass, LocPassStage stage, object owner = null, LocSource source = LocSource.Project)
        {
            if (!EnsureInitialized()) return false;

            if (pass == null || string.IsNullOrWhiteSpace(id))
            {
                Debug.LogError("[Loc] У прохода должны быть id и реализация.");
                return false;
            }

            if (FindPass(id) != null)
            {
                Debug.LogError($"[Loc] Проход «{id}» уже добавлен: id проходов должны быть уникальными.");
                return false;
            }

            if (source != LocSource.Mod) source = LocSource.Project;

            var reg = new PassReg { Id = id, Pass = pass, Stage = stage, Owner = owner, Source = source };
            (stage == LocPassStage.Pattern ? PatternPasses : TextPasses).Add(reg);
            InvalidateResolved();
            return true;
        }

        /// <summary>Снимает проход.</summary>
        public static bool RemovePass(string id)
        {
            if (!_initialized || string.IsNullOrEmpty(id)) return false;

            var removed = PatternPasses.RemoveAll(p => p.Id == id) + TextPasses.RemoveAll(p => p.Id == id);
            if (removed > 0) InvalidateResolved();
            return removed > 0;
        }

        /// <summary>Снимает все проходы владельца. Возвращает, сколько снято.</summary>
        public static int RemovePasses(object owner)
        {
            if (!_initialized || owner == null) return 0;

            var removed = PatternPasses.RemoveAll(p => ReferenceEquals(p.Owner, owner)) +
                          TextPasses.RemoveAll(p => ReferenceEquals(p.Owner, owner));
            if (removed > 0) InvalidateResolved();
            return removed;
        }

        /// <summary>Состояние прохода сменилось: пересчитать всё, что он хочет.</summary>
        public static void RefreshPass(string id) => RefreshPassCore(id, null);

        /// <summary>Сменилось одно значение: пересчитать только строки с этой зависимостью.</summary>
        public static void RefreshPass(string id, string dependency) => RefreshPassCore(id, dependency ?? string.Empty);

        private static void RefreshPassCore(string id, string dependency)
        {
            if (!_initialized || !_active) return;

            var reg = FindPass(id);
            if (reg == null || (reg.Index.Count == 0 && reg.Failed.Count == 0)) return;

            // Набор ключей переиспользуется; слушатель, который сам зовёт RefreshPass, получит новый.
            var keys = _refreshBusy ? new HashSet<string>(StringComparer.Ordinal) : RefreshKeys;
            keys.Clear();
            if (dependency == null)
            {
                foreach (var set in reg.Index.Values) keys.UnionWith(set);

                // Состояние сменилось целиком: проход заново решает, нужна ли ему строка и от чего она зависит, — и те ключи, на
                // которых он в прошлый раз упал (спросили раньше, чем он был готов).
                keys.UnionWith(reg.Failed);
                reg.Index.Clear();
                reg.Failed.Clear();
            }
            else
            {
                if (!reg.Index.TryGetValue(dependency, out var set)) return;
                keys.UnionWith(set);
            }

            if (keys.Count == 0) return;

            // Pattern — результат лежит в кэше перевода: слот устаревает и пересоберётся при показе на том же месте, кэши по
            // ссылке и по индексу остаются верными. Text — только при полном обновлении: там переспрашивается и Wants.
            if (reg.Stage == LocPassStage.Pattern || dependency == null)
                foreach (var key in keys) ForgetKey(key);

            if (KeysRefreshedListeners.IsEmpty) return;

            var owner = !_refreshBusy;
            _refreshBusy = true;
            try { KeysRefreshedListeners.Invoke(keys); }
            finally
            {
                if (owner) _refreshBusy = false;
            }
        }

        private static readonly HashSet<string> RefreshKeys = new(StringComparer.Ordinal);
        private static bool _refreshBusy;

        private static void ForgetKey(string key)
        {
            // Слот, который заполняется прямо сейчас, только помечаем: его соберёт заново тот, кто начал.
            if (ByKey.TryGetValue(key, out var slot)) Expire(slot);
            if (!PluralByKey.TryGetValue(key, out var plural)) return;
            for (var i = 0; i < plural.Slots.Length; i++)
                if (plural.Slots[i] != null) Expire(plural.Slots[i]);
        }

        private static void Expire(Slot slot)
        {
            if (Filling.Contains(slot)) slot.Stale = true;
            else slot.Epoch = 0;
        }

        /// <summary>Подключённые проходы: сначала стадии Pattern, затем Text, по порядку применения.</summary>
        public static IReadOnlyList<LocPassInfo> Passes
        {
            get
            {
                var list = new List<LocPassInfo>();
                if (!EnsureInitialized()) return list;

                foreach (var reg in PatternPasses) list.Add(Info(reg));
                foreach (var reg in TextPasses) list.Add(Info(reg));
                return list;
            }
        }

        private static LocPassInfo Info(PassReg reg)
        {
            var keys = new HashSet<string>(StringComparer.Ordinal);
            foreach (var set in reg.Index.Values) keys.UnionWith(set);
            return new LocPassInfo(reg.Id, reg.Stage, reg.Owner, reg.Source, reg.Pass.GetType().Assembly.GetName().Name, keys.Count);
        }

        private static PassReg FindPass(string id)
        {
            for (var i = 0; i < PatternPasses.Count; i++) if (PatternPasses[i].Id == id) return PatternPasses[i];
            for (var i = 0; i < TextPasses.Count; i++) if (TextPasses[i].Id == id) return TextPasses[i];
            return null;
        }

        /// <summary>Проходы, резолверы — изменились: кэш переводов устарел, тексты пересобираются.</summary>
        private static void InvalidateResolved()
        {
            // кэш сбрасывается сразу и внутри Batch: слоты хранят номера в TextPasses, после снятия прохода
            // они указывают на чужой проход; откладывается только событие
            ClearResolved();

            if (_batchDepth > 0)
            {
                _batchDirty = true;
                return;
            }

            RaiseChanged();
        }

        private static bool Wants(PassReg reg, Slot slot)
        {
            // Буфер на время вызова забирается: проход может сам обратиться к Loc, и вложенный Wants чистил бы его.
            var dependencies = _dependencies ?? new List<string>();
            _dependencies = null;
            dependencies.Clear();
            try { return CollectDependencies(reg, slot, dependencies); }
            finally { _dependencies = dependencies; }
        }

        private static bool CollectDependencies(PassReg reg, Slot slot, List<string> dependencies)
        {
            try { reg.Pass.Wants(slot.Key, slot.Text, dependencies); }
            catch (Exception e)
            {
                ReportPassFailure(reg, slot.Key, e);
                reg.Failed.Add(slot.Key);
                return false;
            }

            if (dependencies.Count == 0) return false;

            for (var i = 0; i < dependencies.Count; i++)
            {
                var dependency = dependencies[i] ?? string.Empty;
                if (!reg.Index.TryGetValue(dependency, out var keys))
                {
                    keys = new HashSet<string>(StringComparer.Ordinal);
                    reg.Index.Add(dependency, keys);
                }

                keys.Add(slot.Key);
            }

            return true;
        }

        private static void ApplyPatternPasses(Slot slot)
        {
            for (var i = 0; i < PatternPasses.Count; i++)
            {
                var reg = PatternPasses[i];
                if (!Wants(reg, slot)) continue;

                slot.Text = RunPass(reg, slot, slot.Text, null, LocPassStage.Pattern);
            }
        }

        private static void PlanTextPasses(Slot slot)
        {
            List<int> plan = null;
            for (var i = 0; i < TextPasses.Count; i++)
            {
                if (!Wants(TextPasses[i], slot)) continue;
                (plan ??= new List<int>(2)).Add(i);
            }

            slot.TextPasses = plan?.ToArray();
        }

        private static string ApplyTextPasses(Slot slot, string text, object owner)
        {
            // Проход, который сам просит переводы, мог прийти сюда по кругу. После первого круга вложенные строки до конца
            // внешней отдаются без проходов: иначе взаимные ссылки N ключей дали бы N! вызовов.
            if (_applyCycle || Applying.Contains(slot))
            {
                if (!_applyCycle) ReportCycle(slot.Key);
                _applyCycle = true;
                return text;
            }

            Applying.Add(slot);
            try
            {
                var plan = slot.TextPasses;
                for (var i = 0; i < plan.Length; i++)
                {
                    if (plan[i] >= TextPasses.Count) break;
                    text = RunPass(TextPasses[plan[i]], slot, text, owner, LocPassStage.Text);
                }
            }
            finally
            {
                Applying.RemoveAt(Applying.Count - 1);
                if (Applying.Count == 0) _applyCycle = false;
            }

            return text;
        }

        // Слоты, чьи проходы стадии Text исполняются прямо сейчас.
        private static readonly List<Slot> Applying = new();
        private static bool _applyCycle;

        private static string RunPass(PassReg reg, Slot slot, string text, object owner, LocPassStage stage)
        {
            var settings = Settings;
            var isMod = reg.Source == LocSource.Mod;

            if (isMod && IsProtected(slot.Key, settings))
            {
                ReportPassRejected(reg, slot.Key, "ключ защищён от модов");
                return text;
            }

            string result;
            try { result = reg.Pass.Apply(new LocPassContext(slot.Key, slot.Language, owner, stage), text); }
            catch (Exception e)
            {
                ReportPassFailure(reg, slot.Key, e);
                return text;
            }

            if (result == null || ReferenceEquals(result, text) || result == text) return text;

            // Проход мода — те же правила разметки, что у слоёв модов: недопустимое изменение отбрасывается.
            if (isMod && !ModPassMarkupOk(result, settings, out var reason))
            {
                ReportPassRejected(reg, slot.Key, reason);
                return text;
            }

            if (_traceActive && TracedPasses.Add(reg.Id + "\n" + slot.Key + "\n" + slot.Language))
                AddStep(slot.Key, new LocStep
                {
                    LayerId = reg.Id, Source = reg.Source, Kind = LocStepKind.Pass, Language = slot.Language,
                    Previous = text, Value = result, Reason = stage == LocPassStage.Pattern ? "Pattern" : "Text",
                });

            return result;
        }

        private static bool ModPassMarkupOk(string text, LocSettings settings, out string reason)
        {
            reason = null;
            var mode = settings != null ? settings.ModRichText : LocModRichText.Validate;
            if (mode == LocModRichText.Allow) return true;

            // Strip для прохода — то же, что Validate: вырезать разметку из готовой строки нельзя, она могла
            // прийти из слоёв проекта. Изменение с запрещённым тегом отбрасывается целиком.
            var copy = text;
            return PassRichText(ref copy, LocModRichText.Validate, out reason);
        }

        private static void ReportPassFailure(PassReg reg, string key, Exception e)
        {
            if (ReportedPassFailures.Add((reg.Id, key, 1)))
                Debug.LogError($"[Loc] Проход «{reg.Id}» упал на ключе «{key}» — строка показана без него.\n{e}");
        }

        private static void ReportPassRejected(PassReg reg, string key, string reason)
        {
            if (!ReportedPassFailures.Add((reg.Id, key, 2))) return;

            Debug.LogWarning($"[Loc] Проход мода «{reg.Id}», ключ «{key}»: изменение отклонено — {reason}.");
            if (_traceActive)
                AddStep(key, new LocStep { LayerId = reg.Id, Source = reg.Source, Kind = LocStepKind.Rejected, Reason = reason });
        }

        // ================================================================ тесты

        /// <summary>Полный сброс состояния (тесты). Подписчики <see cref="Changed"/> тоже снимаются.</summary>
        internal static void ResetForTests() => ResetStatics();

        /// <summary>Язык без записи выбора в PlayerPrefs (тесты).</summary>
        internal static void UseLanguageForTests(string code)
        {
            if (!EnsureInitialized()) return;
            _language = _wantedLanguage = FindLanguage(code)?.Code ?? code;
            ClearResolved();
            RaiseChanged();
        }

        // ================================================================ резолверы

        private sealed class ResolverReg
        {
            public string Id;
            public LocResolver Resolver;
            public object Owner;
        }

        private static readonly List<ResolverReg> Resolvers = new();

        // Промахи: ни один резолвер не дал — не спрашиваем снова до сброса.
        private static readonly HashSet<(string key, string language)> ResolverMisses = new();

        // Что резолверы ищут прямо сейчас. Резолвер вправе сам обратиться к Loc (алиас, запасной язык, ключ с суффиксом), и по
        // кругу или по всё удлиняющемуся ключу это была бы бесконечная рекурсия: переполнение стека уронило бы приложение.
        private static readonly List<(string key, string language)> Resolving = new();

        // Отказы внутри идущего запроса: ключ → уровень Resolving, на котором замкнулся круг. Уровень завершился — отказ забыт.
        private static readonly Dictionary<(string key, string language), int> Refused = new();
        private static readonly List<(string key, string language)> RefusedDone = new();
        private static int _cutAt = int.MaxValue;
        private static bool _resolveCycle;
        private const int MaxResolveDepth = 32;

        // Ключ → резолвер, который дал значение (для WhereFrom и History).
        private static readonly Dictionary<string, string> ResolvedBy = new(StringComparer.Ordinal);

        /// <summary>
        /// Подключает резолвер ключей, которых нет ни в одном слое ни на одном языке цепочки фолбэков.
        /// Первый вернувший true побеждает; порядок — порядок добавления.
        /// </summary>
        public static bool AddResolver(string id, LocResolver resolver, object owner = null)
        {
            if (!EnsureInitialized()) return false;

            if (resolver == null || string.IsNullOrWhiteSpace(id))
            {
                Debug.LogError("[Loc] У резолвера должны быть id и функция.");
                return false;
            }

            if (Resolvers.Exists(r => r.Id == id))
            {
                Debug.LogError($"[Loc] Резолвер «{id}» уже добавлен: id резолверов должны быть уникальными.");
                return false;
            }

            Resolvers.Add(new ResolverReg { Id = id, Resolver = resolver, Owner = owner });
            InvalidateResolved();
            return true;
        }

        public static bool RemoveResolver(string id)
        {
            if (!_initialized || string.IsNullOrEmpty(id)) return false;

            var removed = Resolvers.RemoveAll(r => r.Id == id) > 0;
            if (removed) InvalidateResolved();
            return removed;
        }

        public static int RemoveResolvers(object owner)
        {
            if (!_initialized || owner == null) return 0;

            var removed = Resolvers.RemoveAll(r => ReferenceEquals(r.Owner, owner));
            if (removed > 0) InvalidateResolved();
            return removed;
        }

        /// <summary>
        /// Данные резолверов изменились (каталог загружен, мод включён): забыть промахи и пересобрать тексты.
        /// </summary>
        public static void RefreshResolvers()
        {
            if (!_initialized || !_active || Resolvers.Count == 0) return;
            InvalidateResolved();
        }

        /// <summary>Подключённые резолверы по порядку.</summary>
        public static IReadOnlyList<string> ResolverIds
        {
            get
            {
                var list = new List<string>(Resolvers.Count);
                foreach (var reg in Resolvers) list.Add(reg.Id);
                return list;
            }
        }

        /// <summary>Ключи, которые закрыл резолвер (среди уже показанных): ключ → id резолвера.</summary>
        public static IReadOnlyDictionary<string, string> ResolvedKeys => ResolvedBy;

        private static string TryResolvers(string key, string language, out string resolverId)
        {
            resolverId = null;
            if (Resolvers.Count == 0 || string.IsNullOrEmpty(key)) return null;

            var request = (key, language);
            if (ResolverMisses.Contains(request)) return null;

            // Внутри этого же запроса уже отказали: перебирать соседей в другом порядке незачем (у N синонимов порядков N!).
            if (Refused.TryGetValue(request, out var cutAt))
            {
                _resolveCycle = true;
                _cutAt = Math.Min(_cutAt, cutAt);
                return null;
            }

            var above = Resolving.IndexOf(request);
            if (above >= 0)
            {
                ReportCycle(key);
                _resolveCycle = true;
                _cutAt = Math.Min(_cutAt, above);
                return null;
            }

            if (Resolving.Count <= 2) _resolveCalls = 0;
            if (Resolving.Count >= MaxResolveDepth || (Resolving.Count > 2 && ++_resolveCalls > MaxNestedCalls))
            {
                ReportDeep(key);
                _resolveCycle = true;
                _cutAt = 0;
                return null;
            }

            var epoch = _epoch;
            var depth = Resolving.Count;
            var outerCut = _cutAt;
            _cutAt = int.MaxValue;
            Resolving.Add(request);
            try
            {
                var text = AskResolvers(key, language, out resolverId);
                if (text != null) return text;

                // Отказ, полученный внутри круга, — не окончательный: снаружи тот же ключ может найтись.
                var outermost = Resolving.Count == 1 && Filling.Count <= 1;
                if (_epoch == epoch && (outermost || (!_resolveCycle && !_fillCycle)))
                {
                    if (ResolverMisses.Count >= MaxMisses) ResolverMisses.Clear();
                    ResolverMisses.Add(request);
                }
                else if (_epoch == epoch)
                {
                    Refused[request] = Math.Min(_cutAt, depth);
                }

                return null;
            }
            finally
            {
                Resolving.RemoveAt(Resolving.Count - 1);
                _cutAt = Math.Min(outerCut, _cutAt >= depth ? int.MaxValue : _cutAt);
                if (Refused.Count > 0) ForgetRefused(request, depth);
                if (Resolving.Count == 0)
                {
                    _resolveCycle = false;
                    _resolveCalls = 0;
                    _cutAt = int.MaxValue;
                    Refused.Clear();
                }
            }
        }

        // Ответ на этом уровне получен: отказы, причиной которых был круг через него, больше ничего не значат.
        private static void ForgetRefused((string key, string language) own, int depth)
        {
            RefusedDone.Clear();
            foreach (var pair in Refused)
                if (pair.Value >= depth && pair.Key != own) RefusedDone.Add(pair.Key);
            for (var i = 0; i < RefusedDone.Count; i++) Refused.Remove(RefusedDone[i]);
        }

        private static string AskResolvers(string key, string language, out string resolverId)
        {
            resolverId = null;
            for (var i = 0; i < Resolvers.Count; i++)
            {
                var reg = Resolvers[i];
                string text;
                bool found;
                try { found = reg.Resolver(key, language, out text); }
                catch (Exception e)
                {
                    if (ReportedPassFailures.Add((reg.Id, key, 3)))
                        Debug.LogError($"[Loc] Резолвер «{reg.Id}» упал на ключе «{key}».\n{e}");
                    continue;
                }

                if (!found || text == null) continue;

                resolverId = reg.Id;
                ResolvedBy[key] = reg.Id;
                return text;
            }

            return null;
        }
    }
}
