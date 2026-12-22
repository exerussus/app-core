using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace Exerussus.AppCore.Editor
{
    /// <summary>
    /// Сборки проекта по файлам asmdef и asmref: чья папка в какую сборку компилируется и кто на кого ссылается. Читает
    /// файлы, а не итог компиляции: ответ верен сразу после правки, пока Unity ещё не пересобрала код.
    /// </summary>
    public sealed class AsmdefMap
    {
        public sealed class Entry
        {
            public string Name;
            public string Path;
            public readonly List<string> References = new();
            public readonly List<string> Constraints = new();

            /// <summary>Целевые платформы Unity (include и exclude) — тоже условие: один define при разных целях не совпадение.</summary>
            public string Targets = string.Empty;

            /// <summary>Условие, под которым сборка попадает в билд, без порядка записи.</summary>
            public string Gate => string.Join(";", Constraints
                .Select(c => string.Join("||", c.Split(new[] { "||" }, StringSplitOptions.RemoveEmptyEntries).Select(p => p.Trim()).OrderBy(p => p, StringComparer.Ordinal)))
                .OrderBy(c => c, StringComparer.Ordinal)) + "@" + Targets;

            public string Dir => System.IO.Path.GetDirectoryName(Path)?.Replace('\\', '/');
        }

        [Serializable]
        private sealed class AsmdefFile
        {
            public string name;
            public string[] references;
            public string[] defineConstraints;
            public string[] includePlatforms;
            public string[] excludePlatforms;
        }

        [Serializable]
        private sealed class AsmrefFile
        {
            public string reference;
        }

        private const string GuidPrefix = "GUID:";

        /// <summary>Asmdef, которые не прочитались (конфликт слияния): есть ли сборка, по ним не решить.</summary>
        public readonly List<string> Broken = new();

        private readonly Dictionary<string, Entry> _byName = new(StringComparer.Ordinal);
        private readonly Dictionary<string, string> _nameByPath = new(StringComparer.OrdinalIgnoreCase);

        // Карта — снимок на одну операцию: ответ по папке считается один раз.
        private readonly Dictionary<string, string> _byDir = new(StringComparer.OrdinalIgnoreCase);

        public static AsmdefMap Read()
        {
            var map = new AsmdefMap();
            var raw = new List<(Entry entry, string[] references)>();
            foreach (var guid in AssetDatabase.FindAssets("t:AssemblyDefinitionAsset"))
            {
                var path = AssetDatabase.GUIDToAssetPath(guid);
                if (!TryParse(path, out AsmdefFile file) || string.IsNullOrEmpty(file.name))
                {
                    map.Broken.Add(path);
                    continue;
                }

                var entry = new Entry { Name = file.name, Path = path };
                if (file.defineConstraints != null) entry.Constraints.AddRange(file.defineConstraints);
                string List(string[] names) => names == null ? string.Empty : string.Join(",", names.OrderBy(n => n, StringComparer.Ordinal));
                entry.Targets = List(file.includePlatforms) + "/" + List(file.excludePlatforms);
                map.Add(entry);
                raw.Add((entry, file.references));
            }

            foreach (var (entry, references) in raw)
            {
                if (references == null) continue;
                foreach (var reference in references)
                {
                    var name = map.Resolve(reference);
                    if (!string.IsNullOrEmpty(name)) entry.References.Add(name);
                }
            }

            return map;
        }

        internal void Add(Entry entry)
        {
            _byName[entry.Name] = entry;
            if (!string.IsNullOrEmpty(entry.Path)) _nameByPath[entry.Path] = entry.Name;
        }

        public Entry Find(string name) => !string.IsNullOrEmpty(name) && _byName.TryGetValue(name, out var entry) ? entry : null;

        /// <summary>Сборка <paramref name="from"/> — это <paramref name="to"/> или ссылается на неё, прямо или через другие.</summary>
        public bool Reaches(string from, string to)
        {
            if (string.IsNullOrEmpty(from) || string.IsNullOrEmpty(to)) return false;
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var queue = new Queue<string>();
            queue.Enqueue(from);
            while (queue.Count > 0)
            {
                var name = queue.Dequeue();
                if (!seen.Add(name)) continue;
                if (string.Equals(name, to, StringComparison.Ordinal)) return true;
                var entry = Find(name);
                if (entry == null) continue;
                foreach (var reference in entry.References) queue.Enqueue(reference);
            }

            return false;
        }

        /// <summary>
        /// Сборка, в которую компилируется файл: ближайший вверх по папкам asmdef или asmref. <c>null</c> — ни одного
        /// (Assembly-CSharp) или ссылка asmref никуда не ведёт.
        /// </summary>
        public string AssemblyOf(string path) => AssemblyOfDir(System.IO.Path.GetDirectoryName(path)?.Replace('\\', '/'));

        private string AssemblyOfDir(string dir)
        {
            if (string.IsNullOrEmpty(dir)) return null;
            if (_byDir.TryGetValue(dir, out var known)) return known;

            string result = null;
            var found = false;
            if (Directory.Exists(dir))
            {
                foreach (var file in Directory.GetFiles(dir, "*.asmdef"))
                {
                    if (!TryParse(file, out AsmdefFile asmdef) || string.IsNullOrEmpty(asmdef.name)) continue;
                    result = asmdef.name;
                    found = true;
                    break;
                }

                var asmref = found ? null : AsmrefIn(dir);
                if (asmref != null)
                {
                    result = ReferenceOf(asmref);
                    found = true;
                }
            }

            if (!found) result = AssemblyOfDir(System.IO.Path.GetDirectoryName(dir)?.Replace('\\', '/'));
            _byDir[dir] = result;
            return result;
        }

        /// <summary>Файл asmref в самой папке; <c>null</c> — нет.</summary>
        public static string AsmrefIn(string dir)
        {
            if (!Directory.Exists(dir)) return null;
            var files = Directory.GetFiles(dir, "*.asmref");
            return files.Length > 0 ? files[0].Replace('\\', '/') : null;
        }

        /// <summary>Сборка, на которую указывает asmref; <c>null</c> — никуда.</summary>
        public string ReferenceOf(string asmrefPath) =>
            TryParse(asmrefPath, out AsmrefFile file) ? Resolve(file.reference) : null;

        /// <summary>Имя сборки из ссылки: имя как есть или GUID файла asmdef.</summary>
        private string Resolve(string reference)
        {
            if (string.IsNullOrEmpty(reference)) return null;
            if (!reference.StartsWith(GuidPrefix, StringComparison.OrdinalIgnoreCase)) return reference;
            var path = AssetDatabase.GUIDToAssetPath(reference.Substring(GuidPrefix.Length));
            return !string.IsNullOrEmpty(path) && _nameByPath.TryGetValue(path, out var name) ? name : null;
        }

        private static bool TryParse<T>(string path, out T file) where T : class
        {
            file = null;
            try { file = JsonUtility.FromJson<T>(File.ReadAllText(path)); }
            catch (Exception) { return false; }
            return file != null;
        }
    }
}
