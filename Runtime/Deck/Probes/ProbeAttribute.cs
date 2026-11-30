using System;

namespace Exerussus.AppCore.Deck
{
    /// <summary>
    /// Проба, которую AppCore находит сам: один раз при старте (редактор, dev-сборка, APPCORE_PROBES) создаёт
    /// экземпляр через конструктор без параметров. Без скоупа проба есть всегда; со скоупом — только пока игра
    /// держит его открытым (<see cref="Probes.Enter"/>).
    /// </summary>
    [AttributeUsage(AttributeTargets.Class, Inherited = false)]
    public sealed class ProbeAttribute : Attribute
    {
        /// <summary>Скоуп: <c>battle</c>, <c>lobby</c>. null — проба доступна всегда.</summary>
        public readonly string Scope;

        public ProbeAttribute(string scope = null)
        {
            Scope = string.IsNullOrWhiteSpace(scope) ? null : scope;
        }
    }
}
