using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using UnityEngine;

namespace Exerussus.AppCore.Deck
{
    /// <summary>
    /// Поток PRB одного запуска: схемы, словарь строк, строки кадров, сборка строк в байты без аллокаций.
    /// Байты уходят в приёмник (<see cref="PrbFileSink"/> или <see cref="PrbMemorySink"/>) порциями.
    /// </summary>
    /// <remarks>
    /// Формат:
    /// <code>
    /// #prb 1 app=jopa v=0.4.2 plat=WindowsEditor run=20261201-0205
    /// @a combat.hits:hit src dst dmg.2 crit     схема: тег, проба:запись, колонки (.n — знаков)
    /// >1 16                                      кадр: Δкадров Δмс [Δтик]; строки кадра — без времени
    /// $1=fireball                                словарь: дальше $1
    /// a 7 12 34.5 1                              строка: тег и значения; 1/0, - пропуск, \s пробел
    /// ! bot lost target                          свободная строка
    /// >=812 13520                                абсолютный кадр (после обрезки памяти)
    /// </code>
    /// </remarks>
    internal sealed class PrbStream
    {
        private sealed class Record
        {
            public string Probe;
            public string Name;
            public string Tag;
            public string[] Columns;
            public int[] Precision;
            public bool SchemaWritten;
            public bool Warned;
        }

        private const int DefaultPrecision = 3;
        private const int ChunkSize = 32 * 1024;
        private const double FlushInterval = 0.5;

        private static readonly long[] Pow10 =
        {
            1, 10, 100, 1000, 10000, 100000, 1000000, 10000000, 100000000, 1000000000,
        };

        private readonly List<Record> _records = new List<Record> { null }; // 0 — пусто
        private readonly Dictionary<string, int> _recordByKey = new Dictionary<string, int>(StringComparer.Ordinal);
        private readonly Dictionary<string, int> _symbols = new Dictionary<string, int>(StringComparer.Ordinal);

        private readonly PrbBytes _row = new PrbBytes(256);
        private readonly PrbBytes _prelude = new PrbBytes(128);
        private readonly PrbBytes _line = new PrbBytes(256);
        private readonly PrbBytes _preamble = new PrbBytes(1024);

        private IPrbSink _sink;
        private byte[] _chunk;
        private int _used;
        private bool _opened;
        private bool _closed;

        private int _serial;
        private bool _rowOpen;
        private int _rowRecord;
        private int _rowColumn;

        private bool _anyFrame;
        private bool _forceAbsolute;
        private long _lastFrame;
        private long _lastMs;
        private long _lastTick;
        private bool _hadTick;
        private double _lastFlush;
        private bool _hasRows;

        public string FilePath => (_sink as PrbFileSink)?.Path;

        public bool InMemory => _sink is PrbMemorySink;

        public bool HasRows => _hasRows;

        // ================================================================ схема

        public int Define(string probe, string name, string columns)
        {
            string key = probe + ":" + name;
            if (_recordByKey.TryGetValue(key, out int existing)) return existing;

            string[] parts = string.IsNullOrWhiteSpace(columns)
                ? Array.Empty<string>()
                : columns.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
            var precision = new int[parts.Length];

            for (var i = 0; i < parts.Length; i++)
            {
                precision[i] = DefaultPrecision;
                int dot = parts[i].LastIndexOf('.');
                if (dot > 0 && dot < parts[i].Length - 1 && int.TryParse(parts[i].Substring(dot + 1), out int p))
                    precision[i] = Mathf.Clamp(p, 0, 9);
            }

            var record = new Record
            {
                Probe = probe,
                Name = name,
                Tag = TagOf(_records.Count - 1),
                Columns = parts,
                Precision = precision,
            };

            _records.Add(record);
            _recordByKey.Add(key, _records.Count - 1);
            return _records.Count - 1;
        }

        /// <summary>a…z, потом aa, ab… — теги коротки, пока записей мало.</summary>
        private static string TagOf(int index)
        {
            if (index < 26) return ((char)('a' + index)).ToString();

            var sb = new StringBuilder();
            index -= 26;
            sb.Append((char)('a' + index / 26 % 26)).Append((char)('a' + index % 26));
            if (index >= 26 * 26) sb.Append(index / (26 * 26));
            return sb.ToString();
        }

        // ================================================================ строка

        public int BeginRow(int record)
        {
            if (_closed || record <= 0 || record >= _records.Count) return 0;

            if (_rowOpen) Warn(_records[_rowRecord], "строка не закончена End() — отброшена");

            _serial = _serial == int.MaxValue ? 1 : _serial + 1;
            _rowOpen = true;
            _rowRecord = record;
            _rowColumn = 0;
            _row.Clear();

            // Объявления слов отброшенной строки остаются: слово уже получило номер, и дальше писался бы номер без текста.
            _row.Ascii(_records[record].Tag);
            return _serial;
        }

        private bool Accept(int serial) => _rowOpen && serial == _serial && serial != 0;

        public void Int(int serial, long value)
        {
            if (!Accept(serial)) return;

            _row.Add((byte)' ');
            _row.Long(value);
            _rowColumn++;
        }

        public void Float(int serial, double value)
        {
            if (!Accept(serial)) return;

            int[] precision = _records[_rowRecord].Precision;
            int p = _rowColumn < precision.Length ? precision[_rowColumn] : DefaultPrecision;

            _row.Add((byte)' ');
            WriteFixed(_row, value, p);
            _rowColumn++;
        }

        public void Bool(int serial, bool value)
        {
            if (!Accept(serial)) return;

            _row.Add((byte)' ');
            _row.Add(value ? (byte)'1' : (byte)'0');
            _rowColumn++;
        }

        public void Missing(int serial)
        {
            if (!Accept(serial)) return;

            _row.Add((byte)' ');
            _row.Add((byte)'-');
            _rowColumn++;
        }

        public void Text(int serial, string value)
        {
            if (!Accept(serial)) return;

            _row.Add((byte)' ');
            if (string.IsNullOrEmpty(value)) _row.Add((byte)'-');
            else _row.Token(value);
            _rowColumn++;
        }

        public void Sym(int serial, string value)
        {
            if (!Accept(serial)) return;

            _row.Add((byte)' ');
            _rowColumn++;

            if (string.IsNullOrEmpty(value))
            {
                _row.Add((byte)'-');
                return;
            }

            if (!_symbols.TryGetValue(value, out int id))
            {
                if (_symbols.Count >= (InMemory ? MaxMemorySymbols : MaxSymbols))
                {
                    _row.Token(value);
                    return;
                }

                id = _symbols.Count + 1;
                _symbols.Add(value, id);

                _prelude.Add((byte)'$');
                _prelude.Long(id);
                _prelude.Add((byte)'=');
                _prelude.Token(value);
                _prelude.Add((byte)'\n');
            }

            _row.Add((byte)'$');
            _row.Long(id);
        }

        // Больше разных слов в словарь не берём: строки вида «имя#номер» растили бы его всю сессию.
        private const int MaxSymbols = 65536;

        // В памяти словарь не вытесняется вместе со старыми порциями и в её предел не входит.
        private const int MaxMemorySymbols = 8192;

        // Кадр со временем и тиком — не длиннее этого.
        private const int FrameLineBytes = 96;

        /// <summary>
        /// Кадр и строка — в одной порции: в памяти старые порции отбрасываются, и строка, начавшая новую, осталась бы с чужим
        /// временем.
        /// </summary>
        private void Reserve(int bytes)
        {
            if (_used + FrameLineBytes + bytes <= _chunk.Length) return;
            FlushChunk();

            // Строка больше порции — своя порция вместе с кадром.
            if (FrameLineBytes + bytes > _chunk.Length) _chunk = new byte[FrameLineBytes + bytes];
        }

        public void EndRow(int serial)
        {
            if (!Accept(serial)) return;

            _rowOpen = false;
            Record record = _records[_rowRecord];
            if (_rowColumn != record.Columns.Length)
                Warn(record, $"колонок {record.Columns.Length}, записано {_rowColumn}");

            if (!EnsureOpen()) return;

            Reserve(_row.Length + 1);
            WriteFrame();

            if (!record.SchemaWritten)
            {
                record.SchemaWritten = true;
                _line.Clear();
                _line.Add((byte)'@');
                _line.Ascii(record.Tag);
                _line.Add((byte)' ');
                _line.Token(record.Probe);
                _line.Add((byte)':');
                _line.Token(record.Name);
                for (var i = 0; i < record.Columns.Length; i++)
                {
                    _line.Add((byte)' ');
                    _line.Token(record.Columns[i]);
                }

                _line.Add((byte)'\n');
                EmitMeta(_line);
            }

            if (_prelude.Length > 0)
            {
                EmitMeta(_prelude);
                _prelude.Clear();
            }

            _row.Add((byte)'\n');
            Emit(_row);
            Written();
        }

        public void Note(string text)
        {
            if (_closed || !EnsureOpen()) return;

            // Место — по байтам, а не по худшему случаю: он начинал бы новую порцию на каждой длинной заметке.
            WriteNote(text);
            Reserve(_line.Length);
            WriteFrame();
            WriteNote(text);   // кадр писал тем же буфером
            Emit(_line);
            Written();
        }

        private void Written()
        {
            _hasRows = true;
            if (!_quitting) return;
            FlushChunk();
            (_sink as PrbFileSink)?.WaitWritten(500);
        }

        private bool _quitting;

        /// <summary>Процесс уходит: сбросить накопленное, дальше каждая строка — сразу на диск.</summary>
        public void Quit()
        {
            _quitting = true;
            Flush();
            (_sink as PrbFileSink)?.WaitWritten(2000);
        }

        private void WriteNote(string text)
        {
            _line.Clear();
            _line.Add((byte)'!');
            _line.Add((byte)' ');
            _line.NoteText(text ?? string.Empty);
            _line.Add((byte)'\n');
        }

        private void Warn(Record record, string message)
        {
            if (record == null || record.Warned) return;

            record.Warned = true;
            Debug.LogWarning($"[Probes] {record.Probe}:{record.Name} — {message}.");
        }

        /// <summary>Номер тика от проекта. Упавший источник снимается: запись пробы идёт из игровых методов.</summary>
        private static bool ReadTick(out long tick)
        {
            tick = 0;
            Func<long> source = ProbeRegistry.TickSource;
            if (source == null) return false;

            try
            {
                tick = source();
                return true;
            }
            catch (Exception e)
            {
                ProbeRegistry.TickSource = null;
                AppDeck.Print($"Probes.TickSource упал и снят: {e.GetType().Name}: {e.Message}", DeckLogType.Error, e.ToString());
                return false;
            }
        }

        // ================================================================ кадр

        private void WriteFrame()
        {
            long frame = Time.frameCount;
            if (_anyFrame && frame == _lastFrame && !_forceAbsolute) return;

            long ms = (long)Math.Round(Time.realtimeSinceStartupAsDouble * 1000.0);
            bool hasTick = ReadTick(out long tick);

            // Источник тика появился или пропал — кадр абсолютный: дельте не от чего считаться, а прежний тик строкам не принадлежит.
            if (_anyFrame && hasTick != _hadTick) _forceAbsolute = true;
            _hadTick = hasTick;

            _line.Clear();
            _line.Add((byte)'>');

            if (_forceAbsolute || !_anyFrame)
            {
                if (_forceAbsolute) _line.Add((byte)'=');
                _line.Long(frame);
                _line.Add((byte)' ');
                _line.Long(ms);
                if (hasTick)
                {
                    _line.Add((byte)' ');
                    _line.Long(tick);
                    _lastTick = tick;
                }
            }
            else
            {
                _line.Long(frame - _lastFrame);
                _line.Add((byte)' ');
                _line.Long(ms - _lastMs);
                if (hasTick)
                {
                    _line.Add((byte)' ');
                    _line.Long(tick - _lastTick);
                    _lastTick = tick;
                }
            }

            _line.Add((byte)'\n');
            Emit(_line);

            _anyFrame = true;
            _forceAbsolute = false;
            _lastFrame = frame;
            _lastMs = ms;
        }

        // ================================================================ вывод

        private bool EnsureOpen()
        {
            if (_opened)
            {
                if (_sink is PrbFileSink file && file.Failed) MoveToMemory(file);
                return _sink != null;
            }

            _opened = true;
            _runId = DateTime.Now.ToString("yyyyMMdd-HHmmss");
            try
            {
                string dir = ProbePaths.ResolveDirectory();
                if (dir != null) _sink = PrbFileSink.Open(dir, _runId);
            }
            catch (Exception e)
            {
                Debug.LogWarning($"[Probes] Файл записей не открылся ({e.Message}) — пишу в память.");
            }

            _sink ??= new PrbMemorySink(ProbeLog.MemoryLimit);
            _chunk = _sink.Rent(ChunkSize);
            _used = 0;
            _lastFlush = Time.realtimeSinceStartupAsDouble;
            WriteHeader();
            return true;
        }

        private string _runId;

        private void WriteHeader()
        {
            _line.Clear();
            _line.Ascii("#prb 1 app=");
            _line.Token(Application.productName);
            _line.Ascii(" v=");
            _line.Token(Application.version);
            _line.Ascii(" plat=");
            _line.Ascii(Application.platform.ToString());
            _line.Ascii(" run=");
            _line.Ascii(_runId);
            _line.Add((byte)'\n');
            EmitMeta(_line);
        }

        /// <summary>
        /// Файл перестал писаться (кончился диск): дальше — память. Она читается сама по себе, поэтому шапка, схемы и словарь
        /// начинаются заново.
        /// </summary>
        private void MoveToMemory(PrbFileSink file)
        {
            file.Close();
            _sink = new PrbMemorySink(ProbeLog.MemoryLimit);
            _chunk = _sink.Rent(ChunkSize);
            _used = 0;
            _forceAbsolute = true;

            _preamble.Clear();
            WriteHeader();
            foreach (KeyValuePair<string, int> pair in _symbols)
            {
                _preamble.Add((byte)'$');
                _preamble.Long(pair.Value);
                _preamble.Add((byte)'=');
                _preamble.Token(pair.Key);
                _preamble.Add((byte)'\n');
            }

            _prelude.Clear();   // слова этой строки уже в словаре
            for (var i = 1; i < _records.Count; i++) _records[i].SchemaWritten = false;
        }

        /// <summary>
        /// Шапка, схемы, словарь: в файл — по ходу, а в памяти — только в преамбулу, которая целиком идёт
        /// первой при выводе (обрезка кольца их не теряет).
        /// </summary>
        private void EmitMeta(PrbBytes bytes)
        {
            if (_sink is PrbMemorySink) _preamble.Append(bytes);
            else Emit(bytes);
        }

        private void Emit(PrbBytes bytes)
        {
            int length = bytes.Length;
            if (length == 0) return;

            if (_used + length > _chunk.Length)
            {
                FlushChunk();

                if (length > _chunk.Length)
                {
                    // строка больше порции — отдельной порцией своего размера
                    byte[] big = new byte[length];
                    Buffer.BlockCopy(bytes.Data, 0, big, 0, length);
                    _sink.Write(big, length);
                    return;
                }
            }

            Buffer.BlockCopy(bytes.Data, 0, _chunk, _used, length);
            _used += length;
        }

        private void FlushChunk()
        {
            if (_sink == null || _used == 0) return;

            _sink.Write(_chunk, _used);
            _chunk = _sink.Rent(ChunkSize);
            _used = 0;
            _lastFlush = Time.realtimeSinceStartupAsDouble;

            // память может отбросить старые порции — следующий кадр абсолютным, строки не потеряют время
            if (_sink is PrbMemorySink) _forceAbsolute = true;
        }

        public void Update()
        {
            if (_used > 0 && Time.realtimeSinceStartupAsDouble - _lastFlush >= FlushInterval && _sink is PrbFileSink) FlushChunk();
        }

        public void Flush()
        {
            FlushChunk();
            _sink?.Flush();
        }

        public string ReadAll()
        {
            if (_sink == null) return null;

            Flush();
            if (_sink is PrbMemorySink memory) return memory.BuildText(_preamble);

            var file = (PrbFileSink)_sink;
            file.WaitWritten(2000);
            try
            {
                using var stream = new FileStream(file.Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                using var reader = new StreamReader(stream, Encoding.UTF8);
                return reader.ReadToEnd();
            }
            catch (Exception e)
            {
                Debug.LogWarning($"[Probes] Не прочитать {file.Path}: {e.Message}");
                return null;
            }
        }

        public void ClearMemory()
        {
            if (_sink is PrbMemorySink memory) memory.Clear();
            _hasRows = false;
            _forceAbsolute = true;
        }

        public void Close()
        {
            if (_closed) return;
            _closed = true;

            FlushChunk();
            _sink?.Close();
        }

        // ================================================================ числа

        /// <summary>Дробное с точностью <paramref name="precision"/>, без хвостовых нулей: 34.50 → 34.5, 2.00 → 2.</summary>
        internal static void WriteFixed(PrbBytes bytes, double value, int precision)
        {
            if (double.IsNaN(value))
            {
                bytes.Ascii("nan");
                return;
            }

            if (double.IsInfinity(value))
            {
                bytes.Ascii(value > 0 ? "inf" : "-inf");
                return;
            }

            long scale = Pow10[precision];
            double scaled = Math.Round(value * scale, MidpointRounding.AwayFromZero);

            if (Math.Abs(scaled) >= 9e17)
            {
                // за пределами long — целой частью цифрами: степени (1E+30) выводы PRB числом не считают
                bytes.Ascii(Math.Round(value).ToString("F0", CultureInfo.InvariantCulture));
                return;
            }

            long n = (long)scaled;
            if (n == 0)
            {
                bytes.Add((byte)'0');
                return;
            }

            if (n < 0)
            {
                bytes.Add((byte)'-');
                n = -n;
            }

            long whole = n / scale;
            long fraction = n % scale;
            bytes.Long(whole);
            if (fraction == 0) return;

            int digits = precision;
            while (fraction % 10 == 0)
            {
                fraction /= 10;
                digits--;
            }

            bytes.Add((byte)'.');
            for (long d = Pow10[digits - 1]; d > fraction && d > 1; d /= 10) bytes.Add((byte)'0');
            bytes.Long(fraction);
        }
    }

    /// <summary>Растущий байтовый буфер строки PRB с записью чисел и экранированных токенов без аллокаций.</summary>
    internal sealed class PrbBytes
    {
        public byte[] Data;
        public int Length;

        public PrbBytes(int capacity)
        {
            Data = new byte[capacity];
        }

        public void Clear() => Length = 0;

        private void Ensure(int extra)
        {
            if (Length + extra <= Data.Length) return;

            var next = new byte[Math.Max(Data.Length * 2, Length + extra)];
            Buffer.BlockCopy(Data, 0, next, 0, Length);
            Data = next;
        }

        public void Add(byte value)
        {
            Ensure(1);
            Data[Length++] = value;
        }

        public void Append(PrbBytes other)
        {
            Ensure(other.Length);
            Buffer.BlockCopy(other.Data, 0, Data, Length, other.Length);
            Length += other.Length;
        }

        /// <summary>ASCII без экранирования (служебные слова).</summary>
        public void Ascii(string text)
        {
            Ensure(text.Length);
            for (var i = 0; i < text.Length; i++) Data[Length++] = (byte)text[i];
        }

        public void Long(long value)
        {
            if (value < 0)
            {
                Add((byte)'-');
                if (value == long.MinValue)
                {
                    Ascii("9223372036854775808");
                    return;
                }

                value = -value;
            }

            Ensure(20);
            int start = Length;
            do
            {
                Data[Length++] = (byte)('0' + value % 10);
                value /= 10;
            }
            while (value != 0);

            // цифры записаны с конца — развернуть
            for (int a = start, b = Length - 1; a < b; a++, b--) (Data[a], Data[b]) = (Data[b], Data[a]);
        }

        /// <summary>Значение-токен: пробелы и переводы строк экранированы, «-» и ведущий «$» — тоже.</summary>
        public void Token(string text)
        {
            if (string.IsNullOrEmpty(text))
            {
                Add((byte)'-');
                return;
            }

            if (text[0] == '$' || text == "-") Add((byte)'\\');

            for (var i = 0; i < text.Length; i++)
            {
                char c = text[i];
                switch (c)
                {
                    case '\\': Add((byte)'\\'); Add((byte)'\\'); continue;
                    case ' ': Add((byte)'\\'); Add((byte)'s'); continue;
                    case '\t': Add((byte)'\\'); Add((byte)'t'); continue;
                    case '\n': Add((byte)'\\'); Add((byte)'n'); continue;
                    case '\r': Add((byte)'\\'); Add((byte)'r'); continue;
                }

                if (c < 0x80)
                {
                    Add((byte)c);
                    continue;
                }

                i = Utf8Run(text, i) - 1;
            }
        }

        /// <summary>Текст свободной строки: пробелы как есть, экранированы только «\» и переводы строк.</summary>
        public void NoteText(string text)
        {
            for (var i = 0; i < text.Length; i++)
            {
                char c = text[i];
                switch (c)
                {
                    case '\\': Add((byte)'\\'); Add((byte)'\\'); continue;
                    case '\n': Add((byte)'\\'); Add((byte)'n'); continue;
                    case '\r': Add((byte)'\\'); Add((byte)'r'); continue;
                }

                if (c < 0x80)
                {
                    Add((byte)c);
                    continue;
                }

                i = Utf8Run(text, i) - 1;
            }
        }

        /// <summary>Записать подряд идущие не-ASCII символы с <paramref name="start"/>. Возвращает индекс за ними.</summary>
        private int Utf8Run(string text, int start)
        {
            int end = start;
            while (end < text.Length && text[end] >= 0x80) end++;

            ReadOnlySpan<char> run = text.AsSpan(start, end - start);
            Ensure(Encoding.UTF8.GetMaxByteCount(run.Length));
            Length += Encoding.UTF8.GetBytes(run, Data.AsSpan(Length));
            return end;
        }
    }
}
