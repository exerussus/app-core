using System;

namespace Exerussus.AppCore.Localization
{
    /// <summary>
    /// Ключ локализации, интернированный в индекс. Генерируется в <c>Assets/App/Generated/LocKeys.cs</c> как
    /// <c>L.X</c>; <see cref="Loc.Get(LocKey)"/> берёт перевод по индексу, без поиска строки.
    /// </summary>
    /// <remarks>
    /// Неявно приводится к строке-шаблону <c>"^X"</c> (без аллокаций), поэтому годится везде, где ждут ключ строкой:
    /// <c>Text.Set(label, L.X)</c>, <c>Loc.Format(L.X, ...)</c>. Не годится в константных контекстах (<c>case</c>,
    /// аргументы атрибутов, значения параметров по умолчанию) — там пишется литерал <c>"^X"</c>. Членов строки у
    /// него нет: <c>L.X.Length</c> → <c>L.X.Template.Length</c>; в тернарном операторе и инициализаторе массива
    /// строк нужен явный <c>(string)L.X</c>.
    /// </remarks>
    public readonly struct LocKey : IEquatable<LocKey>
    {
        /// <summary>Индекс ключа + 1; 0 — пусто.</summary>
        internal readonly int Id;

        /// <summary>Ключ без «^». Для сгенерированного кода.</summary>
        public LocKey(string key) => Id = string.IsNullOrEmpty(key) ? 0 : Loc.Intern(Loc.KeyOf(key)) + 1;

        public bool IsEmpty => Id == 0;

        /// <summary>Ключ без «^».</summary>
        public string Key => Id > 0 ? Loc.KeyNameOf(Id - 1) : null;

        /// <summary>Шаблон с «^» — то, что пишется в вёрстку и передаётся в строковые перегрузки.</summary>
        public string Template => Id > 0 ? Loc.TemplateOf(Id - 1) : null;

        public static implicit operator string(LocKey key) => key.Template;

        public bool Equals(LocKey other) => Id == other.Id;
        /// <summary>
        /// Равен другому <see cref="LocKey"/> с тем же ключом или строке-шаблону <c>"^X"</c> — как <c>const string</c>
        /// в 6.x (<c>L.X.Equals(label.text)</c>).
        /// </summary>
        public override bool Equals(object obj) => obj switch
        {
            LocKey other => Id == other.Id,
            string text => Id > 0 && text == Template,
            _ => false,
        };
        public override int GetHashCode() => Id;
        public static bool operator ==(LocKey a, LocKey b) => a.Id == b.Id;
        public static bool operator !=(LocKey a, LocKey b) => a.Id != b.Id;
        public override string ToString() => Template ?? string.Empty;
    }
}
