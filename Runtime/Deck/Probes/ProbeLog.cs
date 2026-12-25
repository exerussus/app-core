using System;
using Unity.Scripting.LifecycleManagement;

namespace Exerussus.AppCore.Deck
{
    /// <summary>Запись (тип строки) PRB, объявленная пробой. Получается из <see cref="ProbeLog.Define"/>.</summary>
    public readonly struct ProbeRecord
    {
        internal readonly int Index;
        internal readonly PrbStream Stream;   // номер — внутри своего потока: в другом это была бы чужая схема

        internal ProbeRecord(int index, PrbStream stream)
        {
            Index = index;
            Stream = stream;
        }

        public bool IsValid => Index > 0;

        /// <summary>Начать строку. Значения — по порядку колонок, в конце <see cref="ProbeRow.End"/>.</summary>
        public ProbeRow Row() => ProbeLog.BeginRow(this);
    }

    /// <summary>
    /// Строка PRB в работе: <c>hits.Row().Int(src).Int(dst).Float(dmg).Bool(crit).End();</c>
    /// Без аллокаций (кроме первого появления строки в <see cref="Sym"/>). Только главный поток.
    /// </summary>
    public readonly struct ProbeRow
    {
        private readonly int _serial;

        internal ProbeRow(int serial)
        {
            _serial = serial;
        }

        public ProbeRow Int(long value)
        {
            ProbeLog.Stream?.Int(_serial, value);
            return this;
        }

        /// <summary>Дробное с точностью колонки (<c>dmg.2</c>), без хвостовых нулей. Точность не задана — 3 знака.</summary>
        public ProbeRow Float(double value)
        {
            ProbeLog.Stream?.Float(_serial, value);
            return this;
        }

        public ProbeRow Bool(bool value)
        {
            ProbeLog.Stream?.Bool(_serial, value);
            return this;
        }

        /// <summary>Текст как есть (пробелы экранируются). null или пусто — пропуск.</summary>
        public ProbeRow Text(string value)
        {
            ProbeLog.Stream?.Text(_serial, value);
            return this;
        }

        /// <summary>Повторяющийся текст (имена, id, действия): один раз <c>$n=текст</c>, дальше <c>$n</c>.</summary>
        public ProbeRow Sym(string value)
        {
            ProbeLog.Stream?.Sym(_serial, value);
            return this;
        }

        /// <summary>Значения нет: <c>-</c>.</summary>
        public ProbeRow Missing()
        {
            ProbeLog.Stream?.Missing(_serial);
            return this;
        }

        public void End() => ProbeLog.Stream?.EndRow(_serial);
    }

    /// <summary>
    /// Запись проб в PRB — сжатый текстовый формат: схема записи один раз, дальше только значения, время —
    /// строкой кадра. Один файл на запуск (<see cref="ProbePaths"/>), на WebGL — память и вывод в консоль.
    /// Пробы пишут только сюда: ни JSON, ни своих файлов.
    /// </summary>
    /// <remarks>
    /// Файл открывается при первой строке, буфер — при первом <see cref="Define"/>: пока ни одна проба не
    /// пишет, записи ничего не стоят. На диск — порциями, не с главного потока. Только главный поток.
    /// </remarks>
    [NoAutoStaticsCleanup]
    public static class ProbeLog
    {
        private static PrbStream _stream;

        internal static PrbStream Stream => _stream;

        /// <summary>Предел памяти записей на WebGL (и там, где файл не открылся). Старое отбрасывается.</summary>
        public static int MemoryLimit { get; set; } = 4 * 1024 * 1024;

        /// <summary>
        /// Объявить запись пробы: <c>Define(this, "hit", "src dst dmg.2 crit")</c>. Колонки через пробел,
        /// <c>.n</c> — знаков после точки у дробных. Повторное объявление той же записи возвращает её же.
        /// Обычно — в <see cref="IProbe.Enable"/>.
        /// </summary>
        public static ProbeRecord Define(IProbe probe, string record, string columns)
        {
            if (probe == null) throw new ArgumentNullException(nameof(probe));
            if (string.IsNullOrWhiteSpace(record)) throw new ArgumentException("У записи нет имени.", nameof(record));

            Open();
            return new ProbeRecord(_stream.Define(probe.Id, record.Trim(), columns), _stream);
        }

        /// <summary>Свободная строка лога: <c>! текст</c>.</summary>
        public static void Note(string text)
        {
            Open().Note(text);
        }

        internal static ProbeRow BeginRow(ProbeRecord record)
        {
            if (_stream == null || !record.IsValid || !ReferenceEquals(record.Stream, _stream)) return default;
            return new ProbeRow(_stream.BeginRow(record.Index));
        }

        /// <summary>Файл записей этого запуска; null — запись в памяти или ещё не начата.</summary>
        public static string FilePath => _stream?.FilePath;

        /// <summary>
        /// Записи этого запуска текстом: из памяти (WebGL) или из файла (сначала сбрасывается на диск).
        /// null — записей нет.
        /// </summary>
        public static string ReadAll() => _stream?.ReadAll();

        internal static void Update() => _stream?.Update();

        /// <summary>Отдать накопленное на диск (фоновый поток допишет).</summary>
        internal static void Flush() => _stream?.Flush();

        /// <summary>Включённых проб не осталось: сбросить на диск; в памяти — вывести в консоль и очистить.</summary>
        internal static void OnAllOff()
        {
            if (_stream == null) return;

            _stream.Flush();
            if (_stream.InMemory && _stream.HasRows)
            {
                AppDeck.Print(_stream.ReadAll());
                _stream.ClearMemory();
            }
        }

        /// <summary>
        /// Приложение выходит: накопленное — на диск. Файл остаётся открытым: сервисы и пробы разбираются позже, и их последние
        /// строки пишутся туда же — сразу, без порций.
        /// </summary>
        internal static void Quit()
        {
            _quitting = true;
            _stream?.Quit();
        }

        private static bool _quitting;

        private static PrbStream Open()
        {
            if (_stream != null) return _stream;
            _stream = new PrbStream();
            if (_quitting) _stream.Quit();
            return _stream;
        }

        /// <summary>Конец запуска: дописать и закрыть.</summary>
        internal static void Close()
        {
            _stream?.Close();
            _stream = null;
        }

        internal static void Reset()
        {
            Close();
            _quitting = false;
        }
    }
}
