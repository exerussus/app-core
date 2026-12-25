using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace Exerussus.AppCore.Analytics.Reports
{
    /// <summary>
    /// Сборка отчёта из пакетов AppCore Analytics (JSONL: строка-заголовок + события). Без Unity: на входе
    /// пути к файлам или папкам и каталог, на выходе <see cref="ReportData"/>.
    /// </summary>
    /// <remarks>
    /// Пакет может прийти дважды (доставлен, но подтверждение не успело) — дубли отбрасываются по id пакета,
    /// события — по (сессия, номер). Битые строки (оборванный файл) пропускаются и считаются.
    /// </remarks>
    public static class ReportBuilder
    {
        /// <summary>Итог прогона без app.run.end (вылет, закрыли вкладку).</summary>
        public const string Unfinished = "unfinished";
        /// <summary>Итог прогона, прерванного новым BeginRun (пишет AppAnalytics).</summary>
        public const string Interrupted = "interrupted";
        /// <summary>Прогон закончен без итога (EndRun()).</summary>
        public const string NoResult = "—";

        /// <summary>Больше — испорченное время (около 30 лет в секундах).</summary>
        public const double MaxSeconds = 1e9;

        private static double Sane(double v) => double.IsNaN(v) || Math.Abs(v) < MaxSeconds ? v : double.NaN;

        public static ReportData Build(IEnumerable<string> sources, ReportCatalog catalog, ReportOptions options = null)
        {
            options ??= new ReportOptions();
            catalog ??= new ReportCatalog();
            var list = new List<string>();
            foreach (var s in sources ?? Array.Empty<string>()) list.Add(s);

            var data = BuildCore(list, catalog, options, true);

            // «сравнить с прошлым периодом»: тот же расчёт на периоде той же длины перед выбранным
            if (!options.SkipViews && NeedsPrevious(catalog, options) && options.Filter.From != null && options.Filter.To != null)
            {
                var length = options.Filter.To.Value - options.Filter.From.Value;
                var prev = Clone(options);
                prev.Filter.From = options.Filter.From.Value - length - TimeSpan.FromTicks(1);
                prev.Filter.To = options.Filter.From.Value - TimeSpan.FromTicks(1);
                var previous = BuildCore(list, catalog, prev, false);
                if (previous.Sessions.Count > 0)
                {
                    data.Previous = previous;
                    previous.PeriodFrom = prev.Filter.From;
                    previous.PeriodTo = prev.Filter.To;
                }
            }

            // профили уже обезличены в BuildCore — представления считаются по хэшам
            if (!options.SkipViews) ReportViews.Compute(data);

            return data;
        }

        private static bool NeedsPrevious(ReportCatalog catalog, ReportOptions options)
        {
            foreach (var v in (catalog.Config ?? new ReportConfig()).EffectiveViews())
                if (v.ComparePrevious && (options.Views.Count == 0 || options.Views.Contains(v.Id))) return true;
            return false;
        }

        private static ReportOptions Clone(ReportOptions o)
        {
            var c = new ReportOptions { Anonymize = o.Anonymize, Title = o.Title, TimeZone = o.TimeZone, Compare = o.Compare, Where = o.Where };
            c.Views.UnionWith(o.Views);
            c.GroupBy.AddRange(o.GroupBy);
            c.Aggs.AddRange(o.Aggs);
            c.Filter.Builds.UnionWith(o.Filter.Builds);
            c.Filter.Platforms.UnionWith(o.Filter.Platforms);
            c.Filter.Tags.UnionWith(o.Filter.Tags);
            c.Filter.Profiles.UnionWith(o.Filter.Profiles);
            return c;
        }

        private static ReportData BuildCore(List<string> sources, ReportCatalog catalog, ReportOptions options, bool main)
        {

            var data = new ReportData
            {
                Catalog = catalog,
                Options = options,
                Generated = DateTime.UtcNow,
            };

            var files = new List<string>();
            foreach (var source in sources)
            {
                if (string.IsNullOrWhiteSpace(source)) continue;
                data.Sources.Add(source);
                Collect(source, files, data);
            }

            files.Sort(StringComparer.Ordinal);
            data.Files = files.Count;

            var reading = new Reading();
            foreach (var file in files)
            {
                string[] lines;
                try
                {
                    lines = File.ReadAllLines(file);
                }
                catch (Exception e)
                {
                    data.Warnings.Add($"{file}: не читается ({e.Message})");
                    continue;
                }

                ReadPacket(lines, file, data, reading);
            }

            Join(data, reading);
            DropWrongDates(data);
            data.Sessions.Sort((a, b) => Nullable.Compare(a.StartTime, b.StartTime));
            foreach (var s in data.Sessions)
            {
                s.Runs.Sort((a, b) => a.Start.CompareTo(b.Start));
                data.Runs.AddRange(s.Runs);
            }

            Digest(data);
            foreach (var s in data.Sessions)
                if (s.StartTime != null && (!data.FirstSeen.TryGetValue(s.Profile, out var f) || s.StartTime < f)) data.FirstSeen[s.Profile] = s.StartTime.Value;
            foreach (var s in data.Sessions)
            {
                data.KnownProfiles.Add(s.Profile);
                if (s.StartTime == null) continue;
                if (data.LastStart == null || s.StartTime > data.LastStart) data.LastStart = s.StartTime;
                var end = ReportSession.SafeAdd(s.StartTime, s.LastTime) ?? s.StartTime.Value;
                if (data.LastData == null || end > data.LastData) data.LastData = end;
            }

            ApplyFilter(data, options.Filter);
            CollectFieldNames(data);
            BuildProfiles(data);
            BuildTags(data);
            Period(data);

            if (options.Anonymize) Anonymize(data);
            if (!main && !options.SkipViews) ReportViews.Compute(data, false);
            return data;
        }

        private static void Period(ReportData data)
        {
            var starts = new List<DateTime>();
            foreach (var s in data.Sessions)
            {
                if (s.StartTime == null) continue;
                starts.Add(s.StartTime.Value);
                var end = ReportSession.SafeAdd(s.StartTime, s.LastTime) ?? s.StartTime.Value;
                if (data.PeriodTo == null || end > data.PeriodTo) data.PeriodTo = end;
            }

            if (starts.Count == 0) return;
            starts.Sort();
            data.PeriodFrom = starts[0];
            if (data.Options.Filter?.From != null) return;

            // Горстка сессий больше чем за год до остальных — сбитые часы или давняя проба: на оси времени остались бы пустые
            // годы, и средние обнулились бы. Сами сессии и даты остаются — период можно задать явно.
            var cut = 0;
            for (var i = 1; i < starts.Count; i++)
            {
                if ((starts[i] - starts[i - 1]).TotalDays <= 365) continue;
                if (i * 100L <= starts.Count || (i - cut == 1 && starts.Count >= 10 * i))
                {
                    cut = i;
                    continue;
                }

                data.Warnings.Add($"Между сессиями {starts[i - 1]:yyyy-MM-dd} и {starts[i]:yyyy-MM-dd} — больше года без данных: средние по дням считаются и за это время. Если дата неверна (часы устройства), задайте период.");
                break;
            }

            if (cut == 0) return;
            data.PeriodFrom = starts[cut];
            data.AxisCut = true;
            data.Warnings.Add($"Сессий до {starts[cut - 1]:yyyy-MM-dd}: {cut}, следующие — больше чем через год. По дням отчёт начинается с {starts[cut]:yyyy-MM-dd}; ранние видны, если задать период.");
        }

        // ============================================================ чтение

        private static void Collect(string source, List<string> files, ReportData data)
        {
            try
            {
                if (Directory.Exists(source))
                    files.AddRange(Directory.GetFiles(source, "*.jsonl", SearchOption.AllDirectories));
                else if (File.Exists(source))
                    files.Add(source);
                else
                    data.Warnings.Add($"{source}: нет такого файла или папки");
            }
            catch (Exception e)
            {
                data.Warnings.Add($"{source}: {e.Message}");
            }
        }

        /// <summary>Что собрано при чтении, до склейки сессий.</summary>
        private sealed class Reading
        {
            public readonly Dictionary<string, ReportSession> Sessions = new Dictionary<string, ReportSession>(StringComparer.Ordinal);
            public readonly Dictionary<string, ReportRun> Runs = new Dictionary<string, ReportRun>(StringComparer.Ordinal);
            /// <summary>Id сессии → заголовки её пакетов: профиль, билд и свойства меняются от пакета к пакету.</summary>
            public readonly Dictionary<string, List<ReportPacket>> Packets = new Dictionary<string, List<ReportPacket>>(StringComparer.Ordinal);
            public readonly HashSet<string> Seen = new HashSet<string>(StringComparer.Ordinal);
            public readonly List<KeyValuePair<string, JsonValue>> Fields = new List<KeyValuePair<string, JsonValue>>();
        }

        private static readonly System.Text.RegularExpressions.Regex HeaderRx =
            new(@"\{\s*""type""\s*:\s*""header""", System.Text.RegularExpressions.RegexOptions.Compiled);

        private static void ReadPacket(string[] lines, string file, ReportData data, Reading reading)
        {
            // в файле может быть несколько пакетов подряд (склеенный JSONL, выгрузка с сервера):
            // каждая строка-заголовок открывает новый пакет
            ReportSession session = null;
            ReportRun run = null;
            ReportPacket packet = null;
            string duplicate = null;   // заголовок повторного пакета: в JSONL — только если в нём есть новые события
            var props = ReportSession.NoProps;
            var skip = false;
            var headers = 0;
            var fields = reading.Fields;

            void Take(string raw)
            {
                if (Get(fields, "type").AsText() == "header")
                {
                    headers++;
                    var packetId = Get(fields, "packet").AsText() ?? Path.GetFileNameWithoutExtension(file) + "#" + headers;
                    var known = !reading.Seen.Add(packetId);
                    if (known) data.DuplicatePackets++;
                    else
                    {
                        data.Packets++;
                        data.RawLines.Add(raw);
                    }

                    // Повторный пакет тоже читается: первой могла попасться оборванная копия, а дубли событий отсеет их номер.
                    duplicate = known ? raw : null;
                    skip = false;
                    session = SessionOf(fields, reading, data, known, out packet);
                    run = RunOf(fields, session, reading.Runs);
                    props = packet.Props ?? ReportSession.NoProps;
                    return;
                }

                if (skip) return;
                if (session == null)
                {
                    data.Warnings.Add($"{Path.GetFileName(file)}: события до заголовка пакета — пропущены");
                    skip = true;
                    return;
                }

                var seq = Get(fields, "s").AsNumber();
                if (double.IsNaN(seq) || Math.Abs(seq) > 9e15) return;
                var s = (long)seq;
                if (!session.Seqs.Add(s)) return; // дубль события — и в JSONL не попадает

                // испорченное время (переполнение, мусор) — событие считается битым: иначе даты отчёта не строятся
                var t = Get(fields, "t").AsNumber();
                if (!double.IsNaN(t) && !(Math.Abs(t) < MaxSeconds))
                {
                    data.BrokenLines++;
                    return;
                }

                if (duplicate != null)
                {
                    data.RawLines.Add(duplicate);
                    duplicate = null;
                }

                data.RawLines.Add(raw);

                var e = new ReportEvent
                {
                    Session = session,
                    Run = run,
                    Seq = s,
                    T = t,
                    G = Sane(Get(fields, "g").AsNumber()),
                    Key = Get(fields, "e").AsText() ?? "?",
                    Props = props,
                };
                if (double.IsNaN(e.T)) e.T = 0;
                e.Info = data.Catalog.Find(e.Key);

                foreach (var f in fields)
                {
                    if (f.Key == "s" || f.Key == "t" || f.Key == "g" || f.Key == "e") continue;
                    e.Fields.Add(f);
                }

                // свойство изменилось внутри пакета: следующие события пакета — уже с новым значением
                if (e.Key == "app.property")
                {
                    var name = e.Field("name").AsText();
                    if (!string.IsNullOrEmpty(name))
                    {
                        var value = e.Field("value").AsText();
                        var next = new Dictionary<string, string>(props, StringComparer.Ordinal);
                        if (value == null) next.Remove(name);
                        else next[name] = value;
                        props = next;
                        packet.Props = next;
                    }
                }

                session.Events.Add(e);
                run?.Events.Add(e);
                data.EventCount++;
            }

            foreach (var raw in lines)
            {
                // На стыке файлов, склеенных без перевода строки, в одной строке оказываются два объекта.
                var at = JsonLine.SkipSpaces(raw, 0);
                while (raw != null && at < raw.Length)
                {
                    if (JsonLine.TryParse(raw, fields, at, out var end))
                    {
                        Take(at == 0 && end == raw.Length ? raw : raw.Substring(at, end - at));
                        at = JsonLine.SkipSpaces(raw, end);
                        continue;
                    }

                    if (IsArrayTail(raw, at, raw.Length)) break;
                    var brace = raw.IndexOf('{', at + 1);
                    if (brace > 0 && IsArrayTail(raw, at, brace))
                    {
                        at = brace;
                        continue;
                    }

                    data.BrokenLines++;

                    // Оборванный хвост мог слипнуться с заголовком следующего пакета. Заголовок цел — читаем с него; испорчен —
                    // его события чужие, приписать их прежнему игроку нельзя.
                    var header = HeaderRx.Match(raw, at);
                    if (header.Success && header.Index == at) header = HeaderRx.Match(raw, at + 1);
                    if (header.Success)
                    {
                        at = header.Index;
                        continue;
                    }

                    if (HeaderRx.IsMatch(raw, at))
                    {
                        session = null;
                        run = null;
                        skip = true;
                    }

                    break;
                }
            }
        }

        /// <summary>Остаток строки — разделители построчного массива («{…},», «]»), а не повреждение.</summary>
        private static bool IsArrayTail(string raw, int at, int end)
        {
            for (var i = at; i < end; i++)
                if (raw[i] != ',' && raw[i] != '[' && raw[i] != ']' && !char.IsWhiteSpace(raw[i])) return false;
            return true;
        }

        private static ReportSession SessionOf(List<KeyValuePair<string, JsonValue>> header, Reading reading, ReportData data, bool known, out ReportPacket packet)
        {
            var id = Get(header, "session").AsText() ?? "?";
            var profile = Get(header, "profile").AsText() ?? "?";
            if (!reading.Packets.TryGetValue(id, out var packets)) reading.Packets[id] = packets = new List<ReportPacket>();

            var order = Get(header, "seq0").AsNumber();
            packet = new ReportPacket
            {
                Order = double.IsNaN(order) ? packets.Count : order,
                Profile = profile,
                Build = Get(header, "build").AsText(),
                Props = PropsOf(header),
            };

            // Профиль меняется посреди сессии (вход в аккаунт, новый игрок за тем же устройством), поэтому часть сессии — это
            // сессия и профиль. Прогон, начатый до смены, остаётся тому, кто его начал.
            var key = id + "\u0001" + profile;
            var runId = Get(header, "run").AsText();
            ReportSession s;
            if (!string.IsNullOrEmpty(runId) && reading.Runs.TryGetValue(runId, out var run) && run.Session.Id == id) s = run.Session;
            else if (!reading.Sessions.TryGetValue(key, out s))
            {
                s = new ReportSession
                {
                    Id = id,
                    Profile = profile,
                    StartUtc = Get(header, "sessionStartUtc").AsText(),
                    Platform = Get(header, "platform").AsText(),
                    Unity = Get(header, "unity").AsText(),
                };

                // номера событий — сквозные по сессии, какой бы профиль в ней ни был
                foreach (var other in packets)
                    if (other.Session != null) { s.Seqs = other.Session.Seqs; break; }

                if (DateTime.TryParse(s.StartUtc, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var start))
                    s.StartTime = start;

                reading.Sessions.Add(key, s);
            }

            packet.Session = s;
            if (!known) packets.Add(packet);

            var schema = Get(header, "schema").AsText();
            if (!string.IsNullOrEmpty(schema)) s.Schemas.Add(schema);
            return s;
        }

        /// <summary>Свойства пакета: поля заголовка «p.имя» (AppAnalytics.SetProperty). Без свойств — null.</summary>
        private static Dictionary<string, string> PropsOf(List<KeyValuePair<string, JsonValue>> header)
        {
            Dictionary<string, string> props = null;
            foreach (var f in header)
            {
                if (f.Key.Length < 3 || !f.Key.StartsWith("p.", StringComparison.Ordinal)) continue;
                var value = f.Value.AsText();
                if (value == null) continue;
                props ??= new Dictionary<string, string>(StringComparer.Ordinal);
                props[f.Key.Substring(2)] = value;
            }

            return props;
        }

        private static ReportRun RunOf(List<KeyValuePair<string, JsonValue>> header, ReportSession session, Dictionary<string, ReportRun> runs)
        {
            var id = Get(header, "run").AsText();
            if (string.IsNullOrEmpty(id)) return null;

            if (!runs.TryGetValue(id, out var run))
            {
                run = new ReportRun { Id = id, Session = session };
                runs.Add(id, run);
                session.Runs.Add(run);
            }

            var start = Sane(Get(header, "runStart").AsNumber());
            if (!double.IsNaN(start) && double.IsNaN(run.Start)) run.Start = start;
            return run;
        }

        // ============================================================ склейка сессий и игроков

        /// <summary>Id, который AppCore выдал сам: игрок ещё не назвался.</summary>
        private static bool IsAutoProfile(string id)
        {
            // Полный вид, а не один префикс: «player_42» проект мог назвать сам.
            if (id == null || id.Length != AutoProfilePrefix.Length + 32 || !id.StartsWith(AutoProfilePrefix, StringComparison.Ordinal)) return false;
            for (var i = AutoProfilePrefix.Length; i < id.Length; i++)
                if (!Uri.IsHexDigit(id[i])) return false;
            return true;
        }

        /// <summary>= AppAnalytics.ProfilePrefix: отчёт читает и чужие файлы и от рантайма не зависит.</summary>
        private const string AutoProfilePrefix = "player_";

        /// <summary>
        /// «Игрок назвался» (выданный id сменился на id проекта в той же сессии) — это один человек: всё под прежним id — его.
        /// Любая другая смена — другой игрок: <c>NewProfile</c> и выход из аккаунта пишут то же событие, и склейка по нему
        /// слила бы разных людей.
        /// </summary>
        private static void Join(ReportData data, Reading reading)
        {
            foreach (var packets in reading.Packets.Values)
            {
                Sort(packets, (a, b) => a.Order.CompareTo(b.Order));
                for (var i = 1; i < packets.Count; i++)
                {
                    var from = packets[i - 1].Profile;
                    var to = packets[i].Profile;
                    if (from != to && IsAutoProfile(from) && !IsAutoProfile(to) && !data.Aliases.ContainsKey(from)) data.Aliases[from] = to;
                }
            }

            foreach (var packets in reading.Packets.Values)
            {
                var parts = new List<ReportSession>();
                foreach (var p in packets)
                {
                    var part = p.Session;
                    if (parts.Contains(part)) continue;
                    part.Profile = data.PlayerOf(part.Profile);

                    ReportSession same = null;
                    foreach (var x in parts)
                        if (x.Profile == part.Profile) same = x;
                    if (same == null)
                    {
                        parts.Add(part);
                        continue;
                    }

                    foreach (var e in part.Events) e.Session = same;
                    foreach (var r in part.Runs) r.Session = same;
                    same.Events.AddRange(part.Events);
                    same.Runs.AddRange(part.Runs);
                    same.Schemas.UnionWith(part.Schemas);
                    foreach (var x in packets)
                        if (x.Session == part) x.Session = same;
                }

                // Первый пакет пишется раньше, чем известна полная версия билда, а свойства меняются по ходу: верно последнее.
                foreach (var p in packets)
                {
                    if (!string.IsNullOrEmpty(p.Build)) p.Session.Build = p.Build;
                    if (p.Props == null) continue;
                    foreach (var prop in p.Props) p.Session.Props[prop.Key] = prop.Value;
                }

                data.Sessions.AddRange(parts);
            }

            foreach (var s in data.Sessions)
            {
                s.Events.Sort((a, b) => a.Seq.CompareTo(b.Seq));
                foreach (var r in s.Runs) r.Events.Sort((a, b) => a.Seq.CompareTo(b.Seq));   // пакеты читаются не по порядку
            }
        }

        /// <summary>Устойчивая сортировка: у пакетов старых версий номера нет, их порядок — порядок чтения.</summary>
        private static void Sort<T>(List<T> list, Comparison<T> compare)
        {
            for (var i = 1; i < list.Count; i++)
            {
                var x = list[i];
                var k = i - 1;
                while (k >= 0 && compare(list[k], x) > 0)
                {
                    list[k + 1] = list[k];
                    k--;
                }

                list[k + 1] = x;
            }
        }

        /// <summary>
        /// Дата сессии — часы устройства. Невозможная дата (будущее, до 2015 года) растянула бы ось и обнулила средние: такие
        /// сессии считаются «без даты». Возможная, но далёкая от остальных не стирается — см. <see cref="Period"/>.
        /// </summary>
        private static void DropWrongDates(ReportData data)
        {
            var wrong = 0;
            var latest = data.Generated.AddDays(1);
            foreach (var s in data.Sessions)
            {
                if (s.StartTime == null) continue;
                if (s.StartTime <= latest && s.StartTime.Value.Year >= 2015) continue;
                s.StartTime = null;
                wrong++;
            }

            if (wrong > 0) data.Warnings.Add($"Сессий с неверной датой устройства: {wrong} — в отчёт по дням, период и удержание не входят");
        }

        private static JsonValue Get(List<KeyValuePair<string, JsonValue>> fields, string name)
        {
            foreach (var f in fields)
                if (f.Key == name) return f.Value;
            return JsonValue.Null;
        }

        private static void CollectFieldNames(ReportData data)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var info in data.Catalog.Events)
                foreach (var f in info.Fields)
                    if (!string.IsNullOrEmpty(f.Name) && seen.Add(f.Name)) data.FieldNames.Add(f.Name);

            foreach (var e in data.AllEvents())
                foreach (var f in e.Fields)
                    if (seen.Add(f.Key)) data.FieldNames.Add(f.Key);
        }

        // ============================================================ сессии и прогоны

        private static void Digest(ReportData data)
        {
            foreach (var s in data.Sessions)
            {
                // Часть сессии после смены игрока начинается не с нуля: её длина — от своего первого события.
                var offset = 0.0;
                if (s.Events.Count > 0 && s.Events[0].Seq > 0 && HasEarlierPart(data, s)) offset = Math.Max(0, s.Events[0].SessionTime);
                foreach (var e in s.Events)
                {
                    var at = e.SessionTime;
                    if (at > s.LastTime) s.LastTime = at;
                    if (at - offset > s.Duration) s.Duration = at - offset;

                    switch (e.Key)
                    {
                        case "app.run.begin":
                            if (e.Run != null && e.Run.Tag == null) e.Run.Tag = e.Field("tag").AsText();
                            break;

                        case "app.run.end":
                            if (e.Run != null)
                            {
                                e.Run.Finished = true;
                                e.Run.Result = e.Field("result").AsText();
                                var d = e.Field("duration").AsNumber();
                                if (!double.IsNaN(d)) e.Run.Duration = d;
                            }
                            break;

                        case "app.session.end":
                            s.Ended = true;
                            break;

                        case "app.analytics.dropped":
                            var count = e.Field("count").AsNumber();
                            if (!double.IsNaN(count)) s.Dropped += (long)count;
                            break;
                    }

                }

                // пропуски номеров: события между первым и последним, которых нет (потерянные пакеты)
                if (s.Events.Count > 1)
                {
                    var span = s.Events[s.Events.Count - 1].Seq - s.Events[0].Seq + 1;
                    long got = s.Events.Count;

                    // В сессии сменился игрок: номера между его событиями заняты событиями другого, а не потеряны.
                    if (s.Seqs.Count != s.Events.Count)
                    {
                        got = 0;
                        foreach (var n in s.Seqs)
                            if (n >= s.Events[0].Seq && n <= s.Events[s.Events.Count - 1].Seq) got++;
                    }

                    s.Missing = Math.Max(0, span - got);
                }

                foreach (var run in s.Runs)
                {
                    // игровые часы: событие без g в прогоне с часами (часы сняты перед EndRun, событие до SetGameClock)
                    // получает последнее известное g — иначе ось смешивает игровое и реальное время
                    var hasGame = false;
                    foreach (var e in run.Events)
                        if (!double.IsNaN(e.G)) hasGame = true;
                    if (hasGame)
                    {
                        var lastG = double.NaN;
                        foreach (var e in run.Events)
                            if (!double.IsNaN(e.G)) { lastG = e.G; break; }
                        foreach (var e in run.Events)
                        {
                            if (double.IsNaN(e.G)) e.G = lastG;
                            else lastG = e.G;
                        }
                    }

                    var lastT = 0.0;
                    foreach (var e in run.Events)
                    {
                        if (e.T > lastT) lastT = e.T;
                        if (!double.IsNaN(e.G) && (double.IsNaN(run.GameTime) || e.G > run.GameTime)) run.GameTime = e.G;
                    }

                    if (!run.Finished)
                    {
                        run.Duration = lastT;
                        run.Result = Unfinished;
                    }
                    else if (string.IsNullOrEmpty(run.Result))
                    {
                        run.Result = NoResult;
                    }
                }
            }
        }

        private static bool HasEarlierPart(ReportData data, ReportSession s)
        {
            // Seqs общий у частей одной сессии и только у них
            if (s.Seqs.Count == s.Events.Count) return false;
            foreach (var other in data.Sessions)
                if (other != s && ReferenceEquals(other.Seqs, s.Seqs) && other.Events.Count > 0 && other.Events[0].Seq < s.Events[0].Seq) return true;
            return false;
        }

        // ============================================================ фильтр

        /// <summary>
        /// После Digest: тег прогона уже известен. Сессия не прошла — уходит целиком; прогон не прошёл — уходит
        /// с событиями. Прогоны без событий (только заголовок) тоже уходят.
        /// </summary>
        private static void ApplyFilter(ReportData data, ReportFilter filter)
        {
            filter ??= new ReportFilter();
            data.Sessions.RemoveAll(s => !filter.Accepts(s));

            foreach (var s in data.Sessions)
            {
                s.Runs.RemoveAll(r => !filter.Accepts(r) || r.Events.Count == 0);
                if (filter.Tags.Count > 0)
                {
                    // фильтр по тегу: вне выбранных прогонов события сессии не нужны
                    s.Events.RemoveAll(e => e.Run == null ? true : !s.Runs.Contains(e.Run));
                }
                else
                {
                    s.Events.RemoveAll(e => e.Run != null && !s.Runs.Contains(e.Run));
                }
            }

            data.Sessions.RemoveAll(s => s.Events.Count == 0);
            data.Runs.Clear();
            foreach (var s in data.Sessions) data.Runs.AddRange(s.Runs);

            data.EventCount = 0;
            data.Builds.Clear();
            data.Platforms.Clear();
            data.Schemas.Clear();
            foreach (var s in data.Sessions)
            {
                data.EventCount += s.Events.Count;
                if (!string.IsNullOrEmpty(s.Build)) data.Builds.Add(s.Build);
                if (!string.IsNullOrEmpty(s.Platform)) data.Platforms.Add(s.Platform);
                foreach (var schema in s.Schemas) data.Schemas.Add(schema);
            }

            if (!filter.IsEmpty) FilterRawLines(data);
        }

        /// <summary>Сырые строки для JSONL — только пакеты оставшихся сессий и прогонов.</summary>
        private static void FilterRawLines(ReportData data)
        {
            var sessions = new HashSet<string>(StringComparer.Ordinal);
            var runs = new HashSet<string>(StringComparer.Ordinal);
            foreach (var s in data.Sessions) sessions.Add(s.Id + "\u0001" + s.Profile);
            foreach (var r in data.Runs) runs.Add(r.Id);
            var tagFilter = data.Options.Filter.Tags.Count > 0;

            var kept = new List<string>(data.RawLines.Count);
            var fields = new List<KeyValuePair<string, JsonValue>>();
            var keep = false;
            foreach (var line in data.RawLines)
            {
                if (JsonLine.TryParse(line, fields) && Get(fields, "type").AsText() == "header")
                {
                    var session = Get(fields, "session").AsText();
                    var run = Get(fields, "run").AsText();
                    keep = string.IsNullOrEmpty(run)
                        ? !tagFilter && sessions.Contains((session ?? "?") + "\u0001" + data.PlayerOf(Get(fields, "profile").AsText() ?? "?"))
                        : runs.Contains(run);
                }

                if (keep) kept.Add(line);
            }

            data.RawLines.Clear();
            data.RawLines.AddRange(kept);
        }

        // ============================================================ профили

        private static void BuildProfiles(ReportData data)
        {
            var map = new Dictionary<string, ReportProfile>(StringComparer.Ordinal);
            foreach (var s in data.Sessions)
            {
                if (!map.TryGetValue(s.Profile, out var p))
                {
                    p = new ReportProfile { Id = s.Profile };
                    map.Add(s.Profile, p);
                    data.Profiles.Add(p);
                }

                p.Sessions++;
                p.Time += s.Duration;
                foreach (var prop in s.Props) p.Props[prop.Key] = prop.Value;
                if (!string.IsNullOrEmpty(s.Platform)) p.Platform = s.Platform;
                if (!string.IsNullOrEmpty(s.Build)) p.Build = s.Build;

                if (s.StartTime != null)
                {
                    if (p.First == null || s.StartTime < p.First) p.First = s.StartTime;
                    var end = ReportSession.SafeAdd(s.StartTime, s.LastTime) ?? s.StartTime.Value;
                    if (p.Last == null || end > p.Last) p.Last = end;
                }

                foreach (var run in s.Runs)
                {
                    p.Runs++;
                    p.Results.TryGetValue(run.Result, out var n);
                    p.Results[run.Result] = n + 1;
                }
            }

            data.Profiles.Sort((a, b) => Nullable.Compare(b.Last, a.Last));
        }

        // ============================================================ теги

        private static void BuildTags(ReportData data)
        {
            var map = new Dictionary<string, ReportTag>(StringComparer.Ordinal);
            foreach (var run in data.Runs)
            {
                var tag = run.TagOrDash;
                if (!map.TryGetValue(tag, out var t))
                {
                    t = new ReportTag { Tag = tag };
                    map.Add(tag, t);
                    data.Tags.Add(t);
                }

                t.Runs.Add(run);
                t.Results.TryGetValue(run.Result, out var n);
                t.Results[run.Result] = n + 1;
            }

            data.Tags.Sort((a, b) => b.Runs.Count != a.Runs.Count ? b.Runs.Count.CompareTo(a.Runs.Count) : string.CompareOrdinal(a.Tag, b.Tag));
        }

        private static JsonValue Num(double v) => double.IsNaN(v) ? JsonValue.Null : JsonValue.Of(Math.Round(v, 3));

        // ============================================================ обезличивание

        private static void Anonymize(ReportData data)
        {
            var map = new Dictionary<string, string>(StringComparer.Ordinal);
            string Hash(string id)
            {
                if (id == null) return null;
                if (map.TryGetValue(id, out var h)) return h;
                using (var sha = SHA256.Create())
                {
                    var bytes = sha.ComputeHash(Encoding.UTF8.GetBytes(id));
                    var sb = new StringBuilder("p_");
                    for (var i = 0; i < 6; i++) sb.Append(bytes[i].ToString("x2", CultureInfo.InvariantCulture));
                    h = sb.ToString();
                }

                map[id] = h;
                return h;
            }

            // Id игроков, как они записаны в файлах, — до замены: событие проекта с полем profile выдало бы настоящий рядом с хэшем.
            var known = new HashSet<string>(data.Aliases.Keys, StringComparer.Ordinal);
            known.UnionWith(data.KnownProfiles);   // и отсечённых фильтром
            bool IsPlayer(string name, string value) => value != null && (name == "profile" || name == "previous") && known.Contains(value);

            foreach (var s in data.Sessions) s.Profile = Hash(s.Profile);
            var firstSeen = new List<KeyValuePair<string, DateTime>>(data.FirstSeen);
            data.FirstSeen.Clear();
            foreach (var pair in firstSeen) data.FirstSeen[Hash(pair.Key)] = pair.Value;
            foreach (var p in data.Profiles) p.Id = Hash(p.Id);

            // «previous» у app.profile.new — тоже профиль
            foreach (var e in data.AllEvents())
            {
                var renamed = e.Key == "app.profile.new";
                for (var i = 0; i < e.Fields.Count; i++)
                {
                    var f = e.Fields[i];
                    if (f.Value.Kind != JsonKind.String || (!(renamed && f.Key == "previous") && !IsPlayer(f.Key, f.Value.Text))) continue;
                    e.Fields[i] = new KeyValuePair<string, JsonValue>(f.Key, JsonValue.Of(Hash(data.PlayerOf(f.Value.Text))));
                }
            }

            // Сырые строки: профиль — поле заголовка, «previous» — поле app.profile.new. Одноимённые поля событий проекта
            // меняются, только если в них id игрока из этих же данных. Строка разбирается, а не ищется шаблоном: пробелы, короткий id или id, встреченный только в
            // заголовке, оставили бы в «обезличенном» файле настоящий.
            var fields = new List<KeyValuePair<string, JsonValue>>();
            for (var i = 0; i < data.RawLines.Count; i++)
            {
                var line = data.RawLines[i];
                if (!JsonLine.TryParse(line, fields)) continue;
                var name = Get(fields, "type").AsText() == "header" ? "profile" : Get(fields, "e").AsText() == "app.profile.new" ? "previous" : null;
                if (name != null) line = JsonLine.ReplaceText(line, name, id => Hash(data.PlayerOf(id)));
                foreach (var f in fields)
                    if (f.Key != name && f.Value.Kind == JsonKind.String && IsPlayer(f.Key, f.Value.Text))
                        line = JsonLine.ReplaceText(line, f.Key, id => Hash(data.PlayerOf(id)));
                data.RawLines[i] = line;
            }
        }
    }

    public static class Stats
    {
        public static double Median(List<double> values) => Percentile(values, 0.5);

        /// <summary>Перцентиль с линейной интерполяцией; пусто — NaN.</summary>
        public static double Percentile(List<double> values, double p)
        {
            if (values == null || values.Count == 0) return double.NaN;
            var sorted = new List<double>(values);
            sorted.Sort();
            var pos = (sorted.Count - 1) * p;
            var lo = (int)Math.Floor(pos);
            var hi = (int)Math.Ceiling(pos);
            return lo == hi ? sorted[lo] : sorted[lo] + (sorted[hi] - sorted[lo]) * (pos - lo);
        }
    }
}
