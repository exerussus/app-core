using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;

namespace Exerussus.AppCore.Deck
{
    /// <summary>Куда уходят порции PRB. Порция передаётся во владение: писатель берёт новую через <see cref="Rent"/>.</summary>
    internal interface IPrbSink
    {
        byte[] Rent(int size);

        void Write(byte[] chunk, int count);

        void Flush();

        void Close();
    }

    /// <summary>
    /// Файл <c>&lt;run&gt;.prb</c>: порции пишет фоновый поток, главный поток только ставит их в очередь.
    /// Пустые порции возвращаются в пул — после разгона новых массивов нет.
    /// </summary>
    internal sealed class PrbFileSink : IPrbSink
    {
        private readonly object _lock = new object();
        private readonly Queue<(byte[] chunk, int count)> _queue = new Queue<(byte[] chunk, int count)>();
        private readonly Stack<byte[]> _pool = new Stack<byte[]>();
        private readonly FileStream _file;
        private readonly Thread _thread;
        private bool _stop;
        private bool _busy;
        private bool _failed;

        public string Path { get; }

        /// <summary>Диск отказал: порции больше не пишутся.</summary>
        public bool Failed
        {
            get
            {
                lock (_lock) return _failed;
            }
        }

        private PrbFileSink(string path, FileStream file)
        {
            Path = path;
            _file = file;
            _thread = new Thread(Loop) { IsBackground = true, Name = "AppCore.Probes.Writer" };
            _thread.Start();
        }

        public static PrbFileSink Open(string directory, string runId)
        {
            for (var attempt = 0; attempt < 100; attempt++)
            {
                string name = attempt == 0 ? runId : runId + "-" + (attempt + 1);
                string path = System.IO.Path.Combine(directory, name + ".prb");
                if (File.Exists(path)) continue;

                var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.ReadWrite, 4096);
                return new PrbFileSink(path, file);
            }

            throw new IOException("нет свободного имени файла");
        }

        public byte[] Rent(int size)
        {
            lock (_lock)
            {
                while (_pool.Count > 0)
                {
                    byte[] pooled = _pool.Pop();
                    if (pooled.Length >= size) return pooled;
                }
            }

            return new byte[size];
        }

        public void Write(byte[] chunk, int count)
        {
            lock (_lock)
            {
                if (_stop || _failed)
                {
                    _pool.Push(chunk);
                    return;
                }

                _queue.Enqueue((chunk, count));
                Monitor.PulseAll(_lock);
            }
        }

        public void Flush()
        {
            // порции уже в очереди — фоновый поток допишет и сбросит на диск сам
        }

        /// <summary>Дождаться, пока очередь записана на диск.</summary>
        public void WaitWritten(int timeoutMs)
        {
            lock (_lock)
            {
                int deadline = Environment.TickCount + timeoutMs;
                while ((_queue.Count > 0 || _busy) && !_failed)
                {
                    int left = deadline - Environment.TickCount;
                    if (left <= 0 || !Monitor.Wait(_lock, left)) return;
                }
            }
        }

        public void Close()
        {
            lock (_lock)
            {
                if (_stop) return;

                _stop = true;
                Monitor.PulseAll(_lock);
            }

            _thread.Join(3000);
            try
            {
                _file.Dispose();
            }
            catch
            {
                // файл уже закрыт или диск ушёл — записывать больше нечего
            }
        }

        private void Loop()
        {
            while (true)
            {
                byte[] chunk;
                int count;
                bool last;

                lock (_lock)
                {
                    while (_queue.Count == 0 && !_stop) Monitor.Wait(_lock);
                    if (_queue.Count == 0) return; // стоп и всё записано

                    (chunk, count) = _queue.Dequeue();
                    last = _queue.Count == 0;
                    _busy = true;
                }

                try
                {
                    _file.Write(chunk, 0, count);
                    if (last) _file.Flush();
                }
                catch (Exception e)
                {
                    lock (_lock)
                    {
                        _failed = true;
                        _queue.Clear();
                    }

                    AppDeck.Print($"[Probes] Запись в {Path} остановлена: {e.Message}", DeckLogType.Warning);
                }

                lock (_lock)
                {
                    _busy = false;
                    _pool.Push(chunk);
                    Monitor.PulseAll(_lock);
                }
            }
        }
    }

    /// <summary>
    /// Память вместо файла (WebGL, файл не открылся): порции в кольце до предела, старые отбрасываются со
    /// счётом строк. Текст — шапка, схемы и словарь целиком, затем <c>! dropped N</c> и живые порции.
    /// </summary>
    internal sealed class PrbMemorySink : IPrbSink
    {
        private readonly List<(byte[] chunk, int count, int lines)> _chunks = new List<(byte[] chunk, int count, int lines)>();
        private readonly int _limit;
        private long _total;
        private int _dropped;

        public PrbMemorySink(int limit)
        {
            _limit = Math.Max(64 * 1024, limit);
        }

        private byte[] _spare;

        public byte[] Rent(int size)
        {
            if (_spare == null || _spare.Length < size) return new byte[size];
            byte[] spare = _spare;
            _spare = null;
            return spare;
        }

        public void Write(byte[] chunk, int count)
        {
            var lines = 0;
            var start = 0;
            for (var i = 0; i < count; i++)
            {
                // Строка кадра (>) — время следующих строк, а не запись.
                if (chunk[i] == (byte)'\n' && chunk[start] != (byte)'>') lines++;
                if (chunk[i] == (byte)'\n') start = i + 1;
            }

            // Короткая порция (сброс посреди заполнения) держала бы весь свой массив, а предел считает только занятое.
            if (count < chunk.Length / 4 * 3)
            {
                var exact = new byte[count];
                Buffer.BlockCopy(chunk, 0, exact, 0, count);
                _spare = chunk;
                chunk = exact;
            }

            _chunks.Add((chunk, count, lines));
            _total += count;

            while (_total > _limit && _chunks.Count > 1)
            {
                _total -= _chunks[0].count;
                _dropped += _chunks[0].lines;
                _chunks.RemoveAt(0);
            }
        }

        public void Flush() { }

        public void Close() => Clear();

        public void Clear()
        {
            _chunks.Clear();
            _total = 0;
            _dropped = 0;
        }

        public string BuildText(PrbBytes preamble)
        {
            var sb = new StringBuilder((int)Math.Min(int.MaxValue, _total + preamble.Length + 32));
            sb.Append(Encoding.UTF8.GetString(preamble.Data, 0, preamble.Length));
            if (_dropped > 0) sb.Append("! dropped ").Append(_dropped).Append('\n');

            foreach (var (chunk, count, _) in _chunks) sb.Append(Encoding.UTF8.GetString(chunk, 0, count));
            return sb.ToString();
        }
    }
}
