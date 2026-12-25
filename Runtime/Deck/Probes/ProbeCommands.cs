using System;
using System.Collections.Generic;
using System.Text;

namespace Exerussus.AppCore.Deck
{
    /// <summary>
    /// Команда <c>probe</c>: список, включение и выключение, вывод записей.
    /// <code>
    /// probe                      список
    /// probe combat.hits          переключить
    /// probe combat.hits on|off   явно
    /// probe ai.bot me aggr=0.7   включить с аргументами (включена — перезапуск)
    /// probe combat.*             маска: переключить группу (on|off — явно)
    /// probe off                  выключить всё и забыть
    /// probe dump | probe copy    записи запуска: в консоль (путь к файлу) | в буфер обмена
    /// </code>
    /// </summary>
    internal static class ProbeCommands
    {
        private static readonly string[] Specials = { "off", "dump", "copy" };

        public static void Register()
        {
            object owner = AppDeck.BuiltinOwner;

            AppDeck.RegisterSuggestions("probe", CollectIds, owner);

            AppDeck.Command("probe")
                   .Summary("Пробы: список, вкл/выкл, записи")
                   .Arg("id", ArgKind.String, "Проба, маска group.* или off / dump / copy", optional: true, source: "probe")
                   .Arg("args", ArgKind.Rest, "on, off или аргументы пробы", optional: true)
                   .PositionalOnly()   // «probe ai.bot id=5»: id — аргумент пробы, а не команды
                   .Run(Run)
                   .Register(owner);
        }

        private static void Run(CommandContext ctx)
        {
            string id = ctx.GetString(0);
            string rest = ctx.GetString(1)?.Trim();
            if (rest != null && rest.Length == 0) rest = null;

            if (string.IsNullOrEmpty(id))
            {
                List(ctx);
                return;
            }

            if (rest == null)
            {
                switch (id.ToLowerInvariant())
                {
                    case "off":
                        ProbeRegistry.DisableAll();
                        return;
                    case "dump":
                        Dump(ctx);
                        return;
                    case "copy":
                        Copy(ctx);
                        return;
                }
            }

            if (id.IndexOf('*') >= 0)
            {
                Mask(ctx, id, rest);
                return;
            }

            ProbeRegistry.Entry entry = ProbeRegistry.Find(id);
            if (entry == null)
            {
                ctx.Error($"Нет пробы «{id}». Список — probe.");
                return;
            }

            bool ok;
            if (rest == null)
            {
                ok = ProbeRegistry.IsActive(entry) ? Off(entry) : ProbeRegistry.EnableById(entry.Id, null, echo: true);
            }
            else if (Is(rest, "off"))
            {
                ok = Off(entry);
            }
            else if (Is(rest, "on"))
            {
                ok = ProbeRegistry.EnableById(entry.Id, null, echo: true);
            }
            else if (rest.StartsWith("on ", StringComparison.OrdinalIgnoreCase))
            {
                ok = ProbeRegistry.EnableById(entry.Id, rest.Substring(3), echo: true);
            }
            else
            {
                ok = ProbeRegistry.EnableById(entry.Id, rest, echo: true);
            }

            if (!ok) ctx.Error($"{entry.Id}: не включилась.");
        }

        private static bool Off(ProbeRegistry.Entry entry)
        {
            bool wasEnabled = entry.Enabled;
            ProbeRegistry.DisableById(entry.Id);
            if (!wasEnabled) AppDeck.Print(entry.Id + ": off");
            return true;
        }

        private static void Mask(CommandContext ctx, string mask, string rest)
        {
            var matched = new List<ProbeRegistry.Entry>();
            IReadOnlyList<ProbeRegistry.Entry> entries = ProbeRegistry.Entries;
            for (var i = 0; i < entries.Count; i++)
            {
                if (Glob(mask, entries[i].Id)) matched.Add(entries[i]);
            }

            if (matched.Count == 0)
            {
                ctx.Error($"Нет проб по маске «{mask}».");
                return;
            }

            bool on;
            if (rest == null)
            {
                on = true;
                foreach (ProbeRegistry.Entry entry in matched)
                {
                    if (ProbeRegistry.IsActive(entry)) on = false;
                }
            }
            else if (Is(rest, "on")) on = true;
            else if (Is(rest, "off")) on = false;
            else
            {
                ctx.Error("Маска принимает только on или off.");
                return;
            }

            foreach (ProbeRegistry.Entry entry in matched)
            {
                if (on) ProbeRegistry.EnableById(entry.Id, null, echo: true);
                else Off(entry);
            }
        }

        private static void List(CommandContext ctx)
        {
            IReadOnlyList<ProbeRegistry.Entry> entries = ProbeRegistry.Entries;
            if (entries.Count == 0)
            {
                ctx.Print("Проб нет.");
                return;
            }

            var width = 0;
            for (var i = 0; i < entries.Count; i++) width = Math.Max(width, entries[i].Id.Length);

            var sb = new StringBuilder();
            for (var i = 0; i < entries.Count; i++)
            {
                ProbeRegistry.Entry entry = entries[i];
                bool available = ProbeRegistry.IsAvailable(entry);

                string state = entry.Enabled ? "on"
                    : entry.Waiting ? "wait"
                    : available ? "off"
                    : ProbeRegistry.IsRemembered(entry.Id) ? "wait"
                    : "-";

                if (i > 0) sb.Append('\n');
                sb.Append(state.PadRight(6)).Append(entry.Id.PadRight(width + 2)).Append(entry.Purpose);

                ArgSpec[] args = entry.Spec.Args;
                for (var a = 0; a < args.Length; a++) sb.Append(a == 0 ? "  " : " ").Append(args[a].Display);

                if (!available) sb.Append("  (").Append(entry.Scope).Append(')');
            }

            ctx.Print(sb.ToString());
        }

        private static void Dump(CommandContext ctx)
        {
            string path = ProbeLog.FilePath;
            if (path != null)
            {
                ProbeLog.Flush();
                ctx.Print(path);
                return;
            }

            string text = ProbeLog.ReadAll();
            if (string.IsNullOrEmpty(text)) ctx.Print("Записей нет.");
            else ctx.Print(text);
        }

        private static void Copy(CommandContext ctx)
        {
            string text = ProbeLog.ReadAll();
            if (string.IsNullOrEmpty(text))
            {
                ctx.Print("Записей нет.");
                return;
            }

            if (!DeckClipboard.Copy(text))
            {
                ctx.Warn("Буфер обмена недоступен на этой платформе.");
                return;
            }

            var lines = 0;
            for (var i = 0; i < text.Length; i++)
            {
                if (text[i] == '\n') lines++;
            }

            ctx.Print($"Скопировано строк: {lines}.");
        }

        private static void CollectIds(ReadOnlySpan<char> prefix, List<string> results, int max)
        {
            IReadOnlyList<ProbeRegistry.Entry> entries = ProbeRegistry.Entries;
            for (var i = 0; i < entries.Count && results.Count < max; i++)
            {
                if (entries[i].Id.AsSpan().StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) results.Add(entries[i].Id);
            }

            foreach (string special in Specials)
            {
                if (results.Count >= max) break;
                if (special.AsSpan().StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) results.Add(special);
            }
        }

        private static bool Is(string value, string word) => string.Equals(value, word, StringComparison.OrdinalIgnoreCase);

        /// <summary>Маска со «*» в любом месте, без учёта регистра.</summary>
        internal static bool Glob(string mask, string text)
        {
            int m = 0, t = 0, star = -1, mark = 0;
            while (t < text.Length)
            {
                if (m < mask.Length && mask[m] == '*')
                {
                    star = m++;
                    mark = t;
                }
                else if (m < mask.Length && char.ToLowerInvariant(mask[m]) == char.ToLowerInvariant(text[t]))
                {
                    m++;
                    t++;
                }
                else if (star >= 0)
                {
                    m = star + 1;
                    t = ++mark;
                }
                else
                {
                    return false;
                }
            }

            while (m < mask.Length && mask[m] == '*') m++;
            return m == mask.Length;
        }
    }
}
