using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace Exerussus.AppCore.Deck
{
    /// <summary>Схема записи PRB: <c>@тег проба:запись колонки…</c>.</summary>
    public sealed class PrbSchema
    {
        public string Tag;
        public string Probe;
        public string Record;

        /// <summary>Имена колонок без суффикса точности.</summary>
        public string[] Columns;
    }

    /// <summary>Строка PRB с восстановленным временем. Свободная строка — тег «!» и одна колонка text.</summary>
    public sealed class PrbRow
    {
        public string Tag;
        public long Frame;
        public long Ms;

        /// <summary>Тик сети; -1 — источника тика не было.</summary>
        public long Tick = -1;

        /// <summary>Значения: словарь раскрыт, экранирование снято; null — пропуск.</summary>
        public string[] Values;

        public bool IsNote => Tag == "!";
    }

    /// <summary>
    /// Чтение PRB: строки с абсолютными кадром, миллисекундами и тиком, фильтры и вывод в PRB, JSON, CSV,
    /// сводку. Без Unity — годится и для инструментов вне игры. JSON и CSV — только на выходе.
    /// </summary>
    public sealed class PrbFile
    {
        public readonly Dictionary<string, string> Header = new Dictionary<string, string>(StringComparer.Ordinal);
        public readonly Dictionary<string, PrbSchema> Schemas = new Dictionary<string, PrbSchema>(StringComparer.Ordinal);
        public readonly List<PrbRow> Rows = new List<PrbRow>();

        /// <summary>Сколько строк отброшено памятью (<c>! dropped N</c>).</summary>
        public int Dropped;

        /// <summary>
        /// Последняя строка оборвана на полуслове (игру убили посреди записи). Без части колонок её нет в <see cref="Rows"/>, а у
        /// полной последнее значение может быть неполным.
        /// </summary>
        public bool Truncated;

        private static readonly string[] NoteColumns = { "text" };

        public static PrbFile Load(string path)
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var reader = new StreamReader(stream, Encoding.UTF8);
            string text = reader.ReadToEnd();
            PrbFile file = Parse(text);

            // Писатель каждую строку заканчивает переводом: файл без него оборван, даже если колонок в последней строке хватает.
            if (text.Length > 0 && text[text.Length - 1] != '\n') file.Truncated = true;
            return file;
        }

        public static PrbFile Parse(string text)
        {
            var file = new PrbFile();
            var symbols = new Dictionary<string, string>(StringComparer.Ordinal);
            long frame = 0, ms = 0, tick = -1;
            var anyFrame = false;

            using var reader = new StringReader(text ?? string.Empty);
            string line;
            while ((line = reader.ReadLine()) != null)
            {
                if (line.Length == 0) continue;

                switch (line[0])
                {
                    case '#':
                        foreach (string part in line.Split(' '))
                        {
                            int eq = part.IndexOf('=');
                            if (eq > 0) file.Header[part.Substring(0, eq)] = Unescape(part.Substring(eq + 1));
                        }

                        continue;

                    case '@':
                    {
                        string[] parts = line.Substring(1).Split(' ');
                        if (parts.Length < 2) continue;

                        string probe = Unescape(parts[1]);
                        string record = string.Empty;
                        int colon = probe.IndexOf(':');
                        if (colon >= 0)
                        {
                            record = probe.Substring(colon + 1);
                            probe = probe.Substring(0, colon);
                        }

                        var columns = new string[parts.Length - 2];
                        for (var i = 0; i < columns.Length; i++)
                        {
                            string name = Unescape(parts[i + 2]);
                            int dot = name.LastIndexOf('.');
                            if (dot > 0 && dot < name.Length - 1 && IsDigits(name, dot + 1)) name = name.Substring(0, dot);
                            columns[i] = name;
                        }

                        file.Schemas[parts[0]] = new PrbSchema { Tag = parts[0], Probe = probe, Record = record, Columns = columns };
                        continue;
                    }

                    case '>':
                    {
                        bool absolute = line.Length > 1 && line[1] == '=';
                        string[] parts = line.Substring(absolute ? 2 : 1).Split(' ');
                        long f = parts.Length > 0 ? ParseLong(parts[0]) : 0;
                        long m = parts.Length > 1 ? ParseLong(parts[1]) : 0;

                        // первая строка кадра — абсолютная, дальше — дельты
                        bool first = !anyFrame;
                        anyFrame = true;
                        if (absolute || first)
                        {
                            frame = f;
                            ms = m;
                            tick = parts.Length > 2 ? ParseLong(parts[2]) : -1;
                        }
                        else
                        {
                            frame += f;
                            ms += m;
                            if (parts.Length > 2) tick = tick < 0 ? ParseLong(parts[2]) : tick + ParseLong(parts[2]);
                        }

                        continue;
                    }

                    case '$':
                    {
                        int eq = line.IndexOf('=');
                        if (eq > 1) symbols[line.Substring(1, eq - 1)] = Unescape(line.Substring(eq + 1));
                        continue;
                    }

                    case '!':
                    {
                        string note = line.Length > 2 ? UnescapeNote(line.Substring(2)) : string.Empty;
                        // Служебная — только до первого кадра: времени у неё нет, строкой записи она не считается.
                        if (!anyFrame && note.StartsWith("dropped ", StringComparison.Ordinal) &&
                            int.TryParse(note.Substring(8), NumberStyles.Integer, CultureInfo.InvariantCulture, out int dropped))
                        {
                            file.Dropped += dropped;
                            continue;
                        }

                        file.Rows.Add(new PrbRow { Tag = "!", Frame = frame, Ms = ms, Tick = tick, Values = new[] { note } });
                        continue;
                    }

                    default:
                    {
                        string[] parts = line.Split(' ');

                        // Писатель каждую строку заканчивает переводом: последняя без него и без части колонок — обрывок.
                        if (reader.Peek() < 0 && text[text.Length - 1] != '\n' && file.Schemas.TryGetValue(parts[0], out PrbSchema own) &&
                            parts.Length - 1 < own.Columns.Length)
                        {
                            file.Truncated = true;
                            continue;
                        }

                        var values = new string[parts.Length - 1];
                        for (var i = 0; i < values.Length; i++)
                        {
                            string raw = parts[i + 1];
                            if (raw == "-") values[i] = null;
                            else if (raw.Length > 1 && raw[0] == '$') values[i] = symbols.TryGetValue(raw.Substring(1), out string s) ? s : raw;
                            else values[i] = Unescape(raw);
                        }

                        file.Rows.Add(new PrbRow { Tag = parts[0], Frame = frame, Ms = ms, Tick = tick, Values = values });
                        continue;
                    }
                }
            }

            return file;
        }

        /// <summary>Колонки строки: из схемы, для свободной строки — text.</summary>
        public string[] ColumnsOf(PrbRow row)
        {
            if (row.IsNote) return NoteColumns;
            return Schemas.TryGetValue(row.Tag, out PrbSchema schema) ? schema.Columns : Array.Empty<string>();
        }

        /// <summary>Тег по тегу, имени записи или пробе (<c>a</c>, <c>hit</c>, <c>combat.hits</c>, <c>combat.hits:hit</c>).</summary>
        public HashSet<string> ResolveTags(string spec)
        {
            var tags = new HashSet<string>(StringComparer.Ordinal);
            if (string.IsNullOrWhiteSpace(spec)) return tags;

            foreach (string raw in spec.Split(','))
            {
                string item = raw.Trim();
                if (item.Length == 0) continue;
                if (item == "!" || item == "note") tags.Add("!");

                foreach (PrbSchema schema in Schemas.Values)
                {
                    if (schema.Tag == item || schema.Record == item || schema.Probe == item || schema.Probe + ":" + schema.Record == item)
                        tags.Add(schema.Tag);
                }
            }

            return tags;
        }

        /// <summary>
        /// Строки по фильтрам: теги (пусто — все), условия <c>кол=знач</c> через запятую (строка без такой
        /// колонки не проходит), последние <paramref name="tail"/> (0 — все).
        /// </summary>
        public List<PrbRow> Select(HashSet<string> tags, string where, int tail)
        {
            List<(string column, string value)> conditions = ParseWhere(where);
            var result = new List<PrbRow>();

            foreach (PrbRow row in Rows)
            {
                if (tags != null && tags.Count > 0 && !tags.Contains(row.Tag)) continue;
                if (conditions.Count > 0 && !Matches(row, conditions)) continue;
                result.Add(row);
            }

            if (tail > 0 && result.Count > tail) result.RemoveRange(0, result.Count - tail);
            return result;
        }

        private bool Matches(PrbRow row, List<(string column, string value)> conditions)
        {
            string[] columns = ColumnsOf(row);
            foreach ((string column, string value) in conditions)
            {
                int index = Array.IndexOf(columns, column);
                if (index < 0 || index >= row.Values.Length || row.Values[index] != value) return false;
            }

            return true;
        }

        private static List<(string, string)> ParseWhere(string where)
        {
            var list = new List<(string, string)>();
            if (string.IsNullOrWhiteSpace(where)) return list;

            foreach (string raw in where.Split(','))
            {
                int eq = raw.IndexOf('=');
                if (eq > 0) list.Add((raw.Substring(0, eq).Trim(), raw.Substring(eq + 1).Trim()));
            }

            return list;
        }

        // ================================================================ вывод

        /// <summary>Снова PRB, только выбранные строки: шапка, нужные схемы, кадры дельтами, текст без словаря.</summary>
        public string ToPrb(List<PrbRow> rows)
        {
            var sb = new StringBuilder();
            sb.Append("#prb 1");
            foreach (KeyValuePair<string, string> pair in Header) sb.Append(' ').Append(pair.Key).Append('=').Append(Escape(pair.Value));
            sb.Append('\n');

            var written = new HashSet<string>(StringComparer.Ordinal);
            foreach (PrbRow row in rows)
            {
                if (row.IsNote || !written.Add(row.Tag) || !Schemas.TryGetValue(row.Tag, out PrbSchema schema)) continue;

                sb.Append('@').Append(schema.Tag).Append(' ').Append(Escape(schema.Probe)).Append(':').Append(Escape(schema.Record));
                foreach (string column in schema.Columns) sb.Append(' ').Append(Escape(column));
                sb.Append('\n');
            }

            if (Dropped > 0) sb.Append("! dropped ").Append(Dropped).Append('\n');

            var first = true;
            long frame = 0, ms = 0, tick = -1;
            foreach (PrbRow row in rows)
            {
                if (first || row.Frame != frame)
                {
                    // Тик пропал — кадр абсолютный: в дельте его отсутствие не записать.
                    bool absolute = !first && tick >= 0 && row.Tick < 0;
                    sb.Append(absolute ? ">=" : ">");
                    if (first || absolute) sb.Append(row.Frame).Append(' ').Append(row.Ms);
                    else sb.Append(row.Frame - frame).Append(' ').Append(row.Ms - ms);
                    if (row.Tick >= 0) sb.Append(' ').Append(first || tick < 0 ? row.Tick : row.Tick - tick);
                    sb.Append('\n');

                    first = false;
                    frame = row.Frame;
                    ms = row.Ms;
                    tick = row.Tick;
                }

                if (row.IsNote)
                {
                    sb.Append("! ").Append(EscapeNote(row.Values[0])).Append('\n');
                    continue;
                }

                sb.Append(row.Tag);
                foreach (string value in row.Values) sb.Append(' ').Append(value == null ? "-" : Escape(value));
                sb.Append('\n');
            }

            return sb.ToString();
        }

        /// <summary>JSON-массив: <c>{"t":"hit","f":812,"ms":13520,"src":7,…}</c>. Числа — числами.</summary>
        public string ToJson(List<PrbRow> rows)
        {
            var sb = new StringBuilder();
            sb.Append('[');

            for (var r = 0; r < rows.Count; r++)
            {
                PrbRow row = rows[r];
                string[] columns = ColumnsOf(row);
                string name = row.IsNote ? "note" : Schemas.TryGetValue(row.Tag, out PrbSchema schema) ? schema.Record : row.Tag;

                if (r > 0) sb.Append(',');
                sb.Append("\n{\"t\":");
                JsonString(sb, name);
                sb.Append(",\"f\":").Append(row.Frame).Append(",\"ms\":").Append(row.Ms);
                if (row.Tick >= 0) sb.Append(",\"tick\":").Append(row.Tick);

                for (var i = 0; i < row.Values.Length; i++)
                {
                    sb.Append(',');
                    JsonString(sb, i < columns.Length ? columns[i] : "c" + i);
                    sb.Append(':');
                    JsonValue(sb, row.Values[i], row.IsNote);
                }

                sb.Append('}');
            }

            sb.Append("\n]");
            return sb.ToString();
        }

        /// <summary>CSV: одна запись — её колонки; несколько — общий вид tag,f,ms,v1,v2…</summary>
        public string ToCsv(List<PrbRow> rows)
        {
            var tags = new HashSet<string>(StringComparer.Ordinal);
            foreach (PrbRow row in rows) tags.Add(row.Tag);

            var sb = new StringBuilder();
            bool single = tags.Count == 1;
            string[] header = null;

            if (single)
            {
                header = rows.Count > 0 ? ColumnsOf(rows[0]) : Array.Empty<string>();
                sb.Append("f,ms");
                foreach (string column in header) sb.Append(',').Append(Csv(column));
            }
            else
            {
                var max = 0;
                foreach (PrbRow row in rows) max = Math.Max(max, row.Values.Length);
                sb.Append("tag,f,ms");
                for (var i = 0; i < max; i++) sb.Append(",v").Append(i + 1);
            }

            sb.Append('\n');

            foreach (PrbRow row in rows)
            {
                if (!single) sb.Append(Csv(row.IsNote ? "!" : row.Tag)).Append(',');
                sb.Append(row.Frame).Append(',').Append(row.Ms);
                foreach (string value in row.Values) sb.Append(',').Append(Csv(value ?? string.Empty));
                sb.Append('\n');
            }

            return sb.ToString();
        }

        /// <summary>Сводка: длительность, кадры, строки по записям, свободные строки, отброшенное.</summary>
        public string Stats(List<PrbRow> rows)
        {
            var sb = new StringBuilder();
            if (rows.Count == 0) return "Строк нет.";

            PrbRow first = rows[0], last = rows[rows.Count - 1];
            sb.Append("кадры ").Append(first.Frame).Append("..").Append(last.Frame)
              .Append("  мс ").Append(first.Ms).Append("..").Append(last.Ms)
              .Append("  (").Append(((last.Ms - first.Ms) / 1000.0).ToString("0.0", CultureInfo.InvariantCulture)).Append(" с)  строк ").Append(rows.Count);
            if (Dropped > 0) sb.Append("  отброшено ").Append(Dropped);
            if (Truncated) sb.Append("  последняя строка оборвана");
            sb.Append('\n');

            var counts = new Dictionary<string, (int count, long firstFrame, long lastFrame)>(StringComparer.Ordinal);
            var order = new List<string>();
            foreach (PrbRow row in rows)
            {
                if (counts.TryGetValue(row.Tag, out var c)) counts[row.Tag] = (c.count + 1, c.firstFrame, row.Frame);
                else
                {
                    counts[row.Tag] = (1, row.Frame, row.Frame);
                    order.Add(row.Tag);
                }
            }

            foreach (string tag in order)
            {
                var c = counts[tag];
                string name = tag == "!" ? "! (свободные)" : Schemas.TryGetValue(tag, out PrbSchema schema) ? $"{tag} {schema.Probe}:{schema.Record}" : tag;
                sb.Append(name).Append("  ").Append(c.count).Append("  кадры ").Append(c.firstFrame).Append("..").Append(c.lastFrame).Append('\n');
            }

            return sb.ToString().TrimEnd('\n');
        }

        // ================================================================ экранирование

        /// <summary>Значение в токен PRB: <c>\s</c> пробел, <c>\\</c>, <c>\t \n \r</c>, ведущий <c>$</c> и одиночный <c>-</c> — через <c>\</c>.</summary>
        public static string Escape(string value)
        {
            if (string.IsNullOrEmpty(value)) return "-";

            var sb = new StringBuilder(value.Length + 4);
            if (value[0] == '$' || value == "-") sb.Append('\\');

            foreach (char c in value)
            {
                switch (c)
                {
                    case '\\': sb.Append("\\\\"); break;
                    case ' ': sb.Append("\\s"); break;
                    case '\t': sb.Append("\\t"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    default: sb.Append(c); break;
                }
            }

            return sb.ToString();
        }

        public static string Unescape(string token)
        {
            if (token.IndexOf('\\') < 0) return token;

            var sb = new StringBuilder(token.Length);
            for (var i = 0; i < token.Length; i++)
            {
                char c = token[i];
                if (c != '\\' || i + 1 >= token.Length)
                {
                    sb.Append(c);
                    continue;
                }

                char next = token[++i];
                switch (next)
                {
                    case 's': sb.Append(' '); break;
                    case 't': sb.Append('\t'); break;
                    case 'n': sb.Append('\n'); break;
                    case 'r': sb.Append('\r'); break;
                    default: sb.Append(next); break; // \\ \$ \-
                }
            }

            return sb.ToString();
        }

        private static string EscapeNote(string text) => (text ?? string.Empty).Replace("\\", "\\\\").Replace("\n", "\\n").Replace("\r", "\\r");

        private static string UnescapeNote(string text)
        {
            if (text.IndexOf('\\') < 0) return text;

            var sb = new StringBuilder(text.Length);
            for (var i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (c != '\\' || i + 1 >= text.Length)
                {
                    sb.Append(c);
                    continue;
                }

                char next = text[++i];
                sb.Append(next == 'n' ? '\n' : next == 'r' ? '\r' : next);
            }

            return sb.ToString();
        }

        private static long ParseLong(string text) =>
            long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out long value) ? value : 0;

        private static bool IsDigits(string text, int from)
        {
            for (int i = from; i < text.Length; i++)
            {
                if (text[i] < '0' || text[i] > '9') return false;
            }

            return true;
        }

        private static void JsonValue(StringBuilder sb, string value, bool forceString)
        {
            if (value == null)
            {
                sb.Append("null");
                return;
            }

            if (!forceString && IsJsonNumber(value))
            {
                sb.Append(value);
                return;
            }

            JsonString(sb, value);
        }

        /// <summary>Число в строгом виде JSON: -?(0|[1-9]\d*)(\.\d+)? — ровно то, что пишет PRB.</summary>
        private static bool IsJsonNumber(string value)
        {
            int i = 0, n = value.Length;
            if (i < n && value[i] == '-') i++;
            if (i >= n) return false;

            if (value[i] == '0') i++;
            else if (value[i] >= '1' && value[i] <= '9')
            {
                while (i < n && value[i] >= '0' && value[i] <= '9') i++;
            }
            else return false;

            if (i == n) return true;
            if (value[i] != '.' || ++i >= n) return false;

            while (i < n && value[i] >= '0' && value[i] <= '9') i++;
            return i == n;
        }

        private static void JsonString(StringBuilder sb, string value)
        {
            sb.Append('"');
            foreach (char c in value)
            {
                switch (c)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        if (c < 0x20) sb.Append("\\u").Append(((int)c).ToString("x4"));
                        else sb.Append(c);
                        break;
                }
            }

            sb.Append('"');
        }

        private static string Csv(string value)
        {
            if (value.IndexOfAny(new[] { ',', '"', '\n', '\r' }) < 0) return value;
            return "\"" + value.Replace("\"", "\"\"") + "\"";
        }
    }
}
