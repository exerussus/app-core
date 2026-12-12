using System;
using System.Collections.Generic;

namespace Exerussus.AppCore.Localization
{
    /// <summary>
    /// Хранилище итоговой таблицы: ключи интернированы в индексы, значения ключа — маленький массив (слот, текст).
    /// </summary>
    /// <remarks>
    /// <para>
    /// Слот — пара «язык, форма», свёрнутая в число: <c>язык × 7 + форма</c> (0 — основное значение, 1..6 — формы
    /// <see cref="LocSlots.Forms"/>). Строки слотов вида <c>ru.few</c> не собираются ни при сборке таблицы, ни при чтении.
    /// </para>
    /// <para>
    /// Таблица ключей и языков только растёт и переживает перезапуск Play Mode без перезагрузки домена: индекс
    /// <see cref="LocKey"/> в статическом поле остаётся верным. При пересборке сбрасываются только значения.
    /// </para>
    /// </remarks>
    public static partial class Loc
    {
        private const int FormsPerLanguage = 7;

        private struct SlotValue
        {
            public int Slot;
            public string Text;
        }

        private static readonly Dictionary<string, int> KeyIds = new(StringComparer.Ordinal);
        private static readonly Dictionary<string, int> TemplateIds = new(StringComparer.Ordinal);
        private static readonly List<string> KeyNames = new();
        private static readonly List<string> KeyTemplates = new();
        private static SlotValue[][] _values = new SlotValue[256][];

        private static readonly Dictionary<string, int> LanguageIds = new(StringComparer.OrdinalIgnoreCase);
        private static readonly List<string> LanguageCodes = new();

        /// <summary>Индекс ключа (без «^»). Новый ключ получает следующий индекс.</summary>
        /// <remarks>
        /// Под замком: статический инициализатор <c>L</c> интернирует все ключи при первом обращении, а оно может
        /// случиться и не на главном потоке. Замок без соперника — десятки наносекунд, и берётся он только здесь.
        /// </remarks>
        internal static int Intern(string key)
        {
            lock (KeyIds)
            {
                if (KeyIds.TryGetValue(key, out var id)) return id;

                id = KeyNames.Count;
                KeyTemplates.Add(Prefix + key);
                KeyNames.Add(key);
                if (id >= _values.Length) Array.Resize(ref _values, _values.Length * 2);

                // Словари — последними: индекс виден другим только когда имя и шаблон уже на месте.
                TemplateIds.Add(KeyTemplates[id], id);
                KeyIds.Add(key, id);
                return id;
            }
        }

        /// <summary>
        /// Ключ без «^» для шаблона «^KEY». Известный ключ — интернированная строка без аллокации, неизвестный —
        /// подстрока.
        /// </summary>
        internal static string KeyOfTemplate(string prefixed)
        {
            lock (KeyIds)
            {
                if (TemplateIds.TryGetValue(prefixed, out var id)) return KeyNames[id];
            }

            return prefixed.Substring(1);
        }

        internal static string KeyNameOf(int id) => id >= 0 && id < KeyNames.Count ? KeyNames[id] : null;

        internal static string TemplateOf(int id) => id >= 0 && id < KeyTemplates.Count ? KeyTemplates[id] : null;

        private static int InternLanguage(string code)
        {
            if (LanguageIds.TryGetValue(code, out var id)) return id;

            id = LanguageCodes.Count;
            LanguageIds.Add(code, id);
            LanguageCodes.Add(code);
            return id;
        }

        /// <summary>Номер формы: 0 — основное значение, 1..6 — форма, -1 — неизвестная форма.</summary>
        private static int FormIndex(string form)
        {
            if (string.IsNullOrEmpty(form)) return 0;

            var order = LocSlots.FormOrder(form);
            return order < LocSlots.Forms.Length ? order + 1 : -1;
        }

        private static int SlotOf(int language, int form) => language * FormsPerLanguage + form;

        private static void SplitSlot(int slot, out string language, out string form)
        {
            var lang = slot / FormsPerLanguage;
            var f = slot % FormsPerLanguage;
            language = lang < LanguageCodes.Count ? LanguageCodes[lang] : null;
            form = f == 0 ? null : LocSlots.Forms[f - 1];
        }

        private static void ClearValues() => Array.Clear(_values, 0, _values.Length);

        /// <summary>Есть ли у ключа хоть одно значение.</summary>
        private static bool TryKeyId(string key, out int id) =>
            KeyIds.TryGetValue(key, out id) && _values[id] != null;

        private static bool TryGetSlot(SlotValue[] values, int slot, out string text)
        {
            for (var i = 0; i < values.Length; i++)
            {
                if (values[i].Slot != slot) continue;
                text = values[i].Text;
                return true;
            }

            text = null;
            return false;
        }

        /// <summary>Ставит значение слота; возвращает прежнее. Только сборка таблицы — массив растёт на один.</summary>
        private static string SetSlot(int id, int slot, string text)
        {
            var values = _values[id];
            if (values == null)
            {
                _values[id] = new[] { new SlotValue { Slot = slot, Text = text } };
                return null;
            }

            for (var i = 0; i < values.Length; i++)
            {
                if (values[i].Slot != slot) continue;
                var previous = values[i].Text;
                values[i].Text = text;
                return previous;
            }

            Array.Resize(ref values, values.Length + 1);
            values[values.Length - 1] = new SlotValue { Slot = slot, Text = text };
            _values[id] = values;
            return null;
        }

        /// <summary>Снимает значение слота; возвращает снятое или null.</summary>
        private static string RemoveSlot(int id, int slot)
        {
            var values = _values[id];
            if (values == null) return null;

            for (var i = 0; i < values.Length; i++)
            {
                if (values[i].Slot != slot) continue;

                var removed = values[i].Text;
                if (values.Length == 1)
                {
                    _values[id] = null;
                    return removed;
                }

                var next = new SlotValue[values.Length - 1];
                if (i > 0) Array.Copy(values, 0, next, 0, i);
                if (i < values.Length - 1) Array.Copy(values, i + 1, next, i, values.Length - i - 1);
                _values[id] = next;
                return removed;
            }

            return null;
        }

        private static IEnumerable<string> PresentKeys()
        {
            for (var id = 0; id < KeyNames.Count; id++)
                if (_values[id] != null) yield return KeyNames[id];
        }

        /// <summary>Значение на языке: сначала форма, потом основное.</summary>
        private static bool TryLanguage(SlotValue[] values, string language, int form, out string text)
        {
            text = null;
            if (string.IsNullOrEmpty(language) || !LanguageIds.TryGetValue(language, out var lang)) return false;
            if (form > 0 && TryGetSlot(values, SlotOf(lang, form), out text)) return true;
            return TryGetSlot(values, SlotOf(lang, 0), out text);
        }
    }
}
