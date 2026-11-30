using System;
using System.Diagnostics;

namespace Exerussus.AppCore.Deck
{
    /// <summary>
    /// Пробы: скоупы, регистрация, включение. Управление — командой консоли <c>probe</c>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Вызовы со стороны игры (<see cref="Enter"/>, <see cref="Exit"/>, <see cref="Register"/>,
    /// <see cref="Unregister"/>) помечены <c>[Conditional]</c> на UNITY_EDITOR, DEVELOPMENT_BUILD и
    /// APPCORE_PROBES: в релизе их нет вместе с аргументами. Сами пробы держите в отдельной сборке
    /// <c>&lt;Game&gt;.Probes</c> с <c>defineConstraints: UNITY_EDITOR || DEVELOPMENT_BUILD || APPCORE_PROBES</c>.
    /// </para>
    /// <para>Только главный поток.</para>
    /// </remarks>
    public static class Probes
    {
        /// <summary>
        /// Игра вошла в скоуп (<c>battle</c>, <c>lobby</c>): пробы этого скоупа появляются, запомненные —
        /// включаются снова с прежними аргументами. Скоуп открыт, пока его держит хоть один владелец.
        /// </summary>
        /// <param name="owner">Кто держит. null — сам скоуп (тогда закрывает <c>Exit("battle")</c>).</param>
        [Conditional("UNITY_EDITOR"), Conditional("DEVELOPMENT_BUILD"), Conditional("APPCORE_PROBES")]
        public static void Enter(string scope, object owner = null) => ProbeRegistry.Enter(scope, owner);

        /// <summary>Владелец (или скоуп, открытый без владельца) отпускает скоупы. Закрытый скоуп выключает свои пробы.</summary>
        [Conditional("UNITY_EDITOR"), Conditional("DEVELOPMENT_BUILD"), Conditional("APPCORE_PROBES")]
        public static void Exit(object owner) => ProbeRegistry.Exit(owner);

        /// <summary>
        /// Зарегистрировать пробу вручную (разовые случаи; обычно — <see cref="ProbeAttribute"/>).
        /// Проба есть, пока владелец не снимет её <see cref="Unregister"/>; со скоупом — ещё и пока скоуп открыт.
        /// </summary>
        [Conditional("UNITY_EDITOR"), Conditional("DEVELOPMENT_BUILD"), Conditional("APPCORE_PROBES")]
        public static void Register(IProbe probe, object owner, string scope = null) => ProbeRegistry.Register(probe, owner, scope);

        /// <summary>Снять пробы владельца (включённые выключаются).</summary>
        [Conditional("UNITY_EDITOR"), Conditional("DEVELOPMENT_BUILD"), Conditional("APPCORE_PROBES")]
        public static void Unregister(object owner) => ProbeRegistry.Unregister(owner);

        /// <summary>
        /// Источник тика сети: тогда строки кадров PRB несут и тик. null — только кадры и миллисекунды.
        /// </summary>
        public static Func<long> TickSource
        {
            get => ProbeRegistry.TickSource;
            set => ProbeRegistry.TickSource = value;
        }

        /// <summary>Включить пробу, как <c>probe &lt;id&gt; on &lt;args&gt;</c>. Скоуп закрыт — включится, когда откроется.</summary>
        public static bool Enable(string id, string args = null) => ProbeRegistry.EnableById(id, args, echo: false);

        /// <summary>Выключить пробу и забыть её включение.</summary>
        public static bool Disable(string id) => ProbeRegistry.DisableById(id);

        public static bool IsEnabled(string id) => ProbeRegistry.IsEnabled(id);

        public static bool IsScopeOpen(string scope) => ProbeRegistry.IsScopeOpen(scope);

        /// <summary>Сколько проб включено сейчас.</summary>
        public static int EnabledCount => ProbeRegistry.EnabledCount;
    }
}
