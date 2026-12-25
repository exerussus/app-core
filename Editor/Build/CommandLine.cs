using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace Exerussus.AppCore.Editor.Build
{
    /// <summary>
    /// Склейка аргументов процесса в строку. Правила зависят от того, кто её разберёт: Windows и CoreCLR — по
    /// CommandLineToArgvW, Mono на macOS и Linux — как оболочка (апостроф открывает строку, косая экранирует).
    /// </summary>
    public static class CommandLine
    {
        public static string Join(IEnumerable<string> args)
        {
            var shell = Path.DirectorySeparatorChar == '/' && Type.GetType("Mono.Runtime") != null;
            var sb = new StringBuilder();
            foreach (var arg in args)
            {
                if (sb.Length > 0) sb.Append(' ');
                sb.Append(shell ? QuoteShell(arg) : Quote(arg));
            }

            return sb.ToString();
        }

        /// <summary>По правилам Windows: обратные косые перед кавычкой удваиваются.</summary>
        public static string Quote(string arg)
        {
            arg ??= "";
            if (arg.Length > 0 && arg.IndexOfAny(new[] { ' ', '\t', '"' }) < 0) return arg;
            var sb = new StringBuilder("\"");
            var slashes = 0;
            foreach (var ch in arg)
            {
                if (ch == '\\')
                {
                    slashes++;
                    continue;
                }

                sb.Append('\\', ch == '"' ? slashes * 2 + 1 : slashes).Append(ch);
                slashes = 0;
            }

            return sb.Append('\\', slashes * 2).Append('"').ToString();
        }

        /// <summary>По правилам оболочки: в одинарных кавычках ничего не раскрывается.</summary>
        public static string QuoteShell(string arg) => "'" + (arg ?? "").Replace("'", "'\\''") + "'";
    }
}
