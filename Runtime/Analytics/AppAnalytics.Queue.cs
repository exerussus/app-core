using System;
using System.Collections.Generic;
using System.Text;
using UnityEngine;

namespace Exerussus.AppCore.Analytics
{
    public static partial class AppAnalytics
    {
        private static IAnalyticsStore _store;
        private static IAnalyticsAdapter _adapter;
        private static readonly List<AnalyticsPacket> _queue = new();
        private static readonly List<AnalyticsPacket> _candidates = new();
        private static long _queuedBytes;
        private static double _nextPump;
        private static double _deliverNotBefore;
        private static int _maxQueuedPackets;
        private static long _maxQueuedBytes;
        private static bool _pumping;
        private static bool _storeWarned;

        /// <summary>Пакетов в очереди (ждут доставки или у адаптера).</summary>
        public static int QueuedPackets => _queue.Count;

        /// <summary>Тип назначенного адаптера (для отладки), «—» — нет.</summary>
        public static string AdapterName => _adapter != null ? _adapter.GetType().Name : "—";

        /// <summary>
        /// Назначить доставку. <c>null</c> — дефолт по настройкам (экспорт в файлы или ждать; в лёгком режиме —
        /// не писать события вовсе).
        /// Назначайте до первого кадра: <c>RuntimeInitializeOnLoad</c> с AfterAssembliesLoaded или BeforeSceneLoad
        /// (не SubsystemRegistration — там модуль сбрасывает статику) — иначе первые пакеты может забрать дефолт.
        /// </summary>
        public static void SetAdapter(IAnalyticsAdapter adapter)
        {
            if (!ReferenceEquals(adapter, _adapter)) EndRunOnRestart();

            var wasSilent = _booted && _lean && _adapter == null;

            // Пакеты в полёте выданы прежнему адаптеру (сервис разобранной игры): ответа не будет, а места новому они не
            // оставили бы до конца аренды. Дубль получатель узнаёт по id.
            if (_adapter != null && !ReferenceEquals(adapter, _adapter) && !_pumping)
                foreach (var packet in _queue)
                {
                    if (packet.State != PacketState.InFlight) continue;
                    packet.State = PacketState.Pending;
                    packet.RetryAt = 0;
                }

            _adapter = adapter;

            // лёгкий режим молчал без адаптера — сессия начинается для данных сейчас
            if (wasSilent && adapter != null) WriteSessionStart();
            UpdatePump();
        }

        /// <summary>
        /// Заменить хранилище очереди. Уже накопленные пакеты переносятся в новое, а его пакеты прошлых запусков встают
        /// в начало очереди. Новое не приняло пакет — остаётся прежнее, ничего из него не удаляется.
        /// </summary>
        public static void SetStore(IAnalyticsStore store)
        {
            if (store == null || store == _store) return;
            if (_lean)
            {
                Debug.LogWarning("[AppAnalytics] Лёгкий режим: хранилище очереди не используется.");
                return;
            }

            // тот же каталог другим экземпляром: пакеты уже на месте, а «удалить из прежнего» стёрло бы их
            if (store is FileAnalyticsStore next && _store is FileAnalyticsStore current &&
                SameDirectory(next.Directory, current.Directory))
            {
                WaitStore();
                _store = store;
                return;
            }

            // копия: код хранилища может позвать Complete и изменить очередь
            var moved = _queue.ToArray();
            var stored = _booted ? ReadStore(store) : null;

            // сначала сохранить всё, потом удалять из прежнего: иначе отказ посередине стёр бы очередь с диска
            for (var i = 0; i < moved.Length; i++)
            {
                try
                {
                    store.Save(moved[i].Id, moved[i].Content);
                }
                catch (Exception e)
                {
                    for (var k = 0; k < i; k++) Quiet(store, moved[k].Id);
                    Debug.LogWarning($"[AppAnalytics] Новое хранилище не приняло пакет — остаётся прежнее: {e.Message}");
                    return;
                }
            }

            var previous = _store;
            _store = store;
            _storeWarned = false;
            foreach (var packet in moved)
            {
                // пакет доставили, пока он переносился
                if (IndexOf(packet.Id) < 0) StoreDelete(packet.Id);
                if (previous != null) Quiet(previous, packet.Id);
            }

            if (stored == null || stored.Count == 0) return;
            AddStored(stored);

            // отказ от сбора дан раньше, чем назначено хранилище: его пакеты тоже не должны уйти
            var settings = _settings;
            if (!_collecting && settings != null && settings.DiscardQueueOnDisable) ClearQueue();
            UpdatePump();
        }

        private static bool SameDirectory(string a, string b)
        {
            var separators = new[] { System.IO.Path.DirectorySeparatorChar, System.IO.Path.AltDirectorySeparatorChar };
            return string.Equals(System.IO.Path.GetFullPath(a).TrimEnd(separators), System.IO.Path.GetFullPath(b).TrimEnd(separators), StringComparison.Ordinal);
        }

        private static void Quiet(IAnalyticsStore store, string packetId)
        {
            try
            {
                store.Delete(packetId);
            }
            catch (Exception e)
            {
                Debug.LogWarning($"[AppAnalytics] Хранилище не удалило пакет {packetId}: {e.Message}");
            }
        }

        // ---------------------------------------------------------------- хранилище (ошибка — дальше без диска)

        private static void StoreSave(AnalyticsPacket packet)
        {
            if (_store == null) return;
            try
            {
                _store.Save(packet.Id, packet.Content);
            }
            catch (Exception e)
            {
                DropStore(e);
            }
        }

        private static void StoreDelete(string packetId)
        {
            if (_store == null)
            {
                // Запись отказала, но доставленное с диска убрать надо: иначе следующий запуск отправит всё это снова.
                (_lostStore as FileAnalyticsStore)?.DeleteQuiet(packetId);
                return;
            }

            try
            {
                _store.Delete(packetId);
            }
            catch (Exception e)
            {
                DropStore(e);
                (_lostStore as FileAnalyticsStore)?.DeleteQuiet(packetId);
            }
        }

        /// <summary>Хранилище бросило исключение — работать дальше только в памяти.</summary>
        private static void DropStore(Exception e)
        {
            if (_store is FileAnalyticsStore) _lostStore = _store;
            _store = null;
            if (_storeWarned) return;
            _storeWarned = true;
            Debug.LogWarning($"[AppAnalytics] Хранилище очереди отказало, дальше — только память: {e.Message}");
        }

        /// <summary>Пакет доставлен (сохранён/отправлен): удалить из очереди.</summary>
        public static void Complete(string packetId)
        {
            var index = IndexOf(packetId);
            if (index < 0) return;

            var packet = _queue[index];
            _queue.RemoveAt(index);
            _queuedBytes -= packet.Bytes;
            StoreDelete(packetId);
        }

        /// <summary>
        /// Доставить ждущие пакеты сейчас, без пауз повторов — например, адаптер снова подключился к серверу.
        /// Ответивший <see cref="Fail"/> пакет иначе ждал бы нарастающую паузу (до retryMax).
        /// </summary>
        public static void RetryNow()
        {
            if (!_booted) return;
            foreach (var packet in _queue)
                if (packet.State == PacketState.Pending) packet.RetryAt = 0;
            _deliverNotBefore = 0;
            Pump(force: true, urgent: false);
            UpdatePump();
        }

        /// <summary>
        /// Доставка не удалась: пакет вернётся в очередь. <paramref name="retryAfterSeconds"/> — не раньше чем через
        /// столько секунд (иначе нарастающая пауза из настроек). Пакет не у адаптера (аренда истекла, он уже ждёт
        /// повтора) — поздний ответ игнорируется.
        /// </summary>
        public static void Fail(string packetId, double retryAfterSeconds = -1) => FailCore(packetId, -1, retryAfterSeconds);

        /// <summary>
        /// То же, с номером попытки (<see cref="AnalyticsPacket.Attempt"/> на момент <see cref="IAnalyticsAdapter.Deliver"/>):
        /// ответ устаревшей попытки — аренда истекла, пакет уже выдан снова — игнорируется.
        /// </summary>
        public static void Fail(string packetId, int attempt, double retryAfterSeconds) => FailCore(packetId, attempt, retryAfterSeconds);

        private static void FailCore(string packetId, int attempt, double retryAfterSeconds)
        {
            var index = IndexOf(packetId);
            if (index < 0) return;

            var packet = _queue[index];
            // ответ не на текущую выдачу: пакет уже вернулся в очередь по аренде или выдан заново
            if (packet.State != PacketState.InFlight) return;
            if (attempt >= 0 && attempt != packet.Attempt) return;

            if (double.IsNaN(retryAfterSeconds) || double.IsInfinity(retryAfterSeconds)) retryAfterSeconds = -1;

            packet.State = PacketState.Pending;
            packet.RetryAt = Now() + Math.Max(Backoff(packet.Attempt), retryAfterSeconds);
        }

        // ---------------------------------------------------------------- пакеты

        /// <summary>
        /// Закрыть открытый пакет: в очередь (на диск, если есть хранилище) и под лимиты.
        /// Единственная аллокация на пакет — строка содержимого.
        /// </summary>
        private static void Seal()
        {
            if (!_booted) return;

            try
            {
                if (_inEvent) EndEvent();

                if (_bufferPacketId == null || _bufferEvents == 0)
                {
                    _len = 0;
                    _bufferPacketId = null;
                    return;
                }

                var content = new string(_chars, 0, _len);
                // вес для лимитов: лёгкий режим — память (UTF-16), с хранилищем — байты на диске (UTF-8, раз на пакет)
                var bytes = _lean ? content.Length * sizeof(char) : Encoding.UTF8.GetByteCount(content);
                var packet = new AnalyticsPacket(_bufferPacketId, content, _bufferEvents, bytes);
                _len = 0;
                _bufferPacketId = null;
                _bufferEvents = 0;

                StoreSave(packet);
                _queue.Add(packet);
                _queuedBytes += packet.Bytes;
                EnforceLimits();
                UpdatePump();
            }
            catch (Exception e)
            {
                Fault(e);
            }
        }

        /// <summary>
        /// Переполнение: выбросить самые старые ждущие пакеты, запомнить сколько событий потеряно. Лимиты — на ждущие:
        /// пакеты у адаптера (их не больше maxInFlight) не вытесняют новые, пока сеть медленная.
        /// </summary>
        private static void EnforceLimits()
        {
            var pending = 0;
            long pendingBytes = 0;
            foreach (var p in _queue)
                if (p.State == PacketState.Pending)
                {
                    pending++;
                    pendingBytes += p.Bytes;
                }

            // последний ждущий остаётся всегда: лимит меньше одного пакета не должен выбрасывать каждый новый до доставки
            while (pending > 1 && (pending > _maxQueuedPackets || pendingBytes > _maxQueuedBytes))
            {
                var oldest = -1;
                for (int i = 0; i < _queue.Count; i++)
                {
                    if (_queue[i].State != PacketState.Pending) continue;
                    oldest = i;
                    break;
                }

                if (oldest < 0) break;

                var packet = _queue[oldest];
                _queue.RemoveAt(oldest);
                _queuedBytes -= packet.Bytes;
                pending--;
                pendingBytes -= packet.Bytes;
                StoreDelete(packet.Id);
                _dropped += Math.Max(1, packet.EventCount);
            }

            // жёсткий потолок на всю очередь, включая пакеты у адаптера: срочные сбросы (скрытие страницы) отдают
            // всё ждущее, и адаптер, который держит пакеты, не должен растить память без предела — самые старые
            // теряются (поздний Complete по ним просто ничего не найдёт)
            var settings = _settings;
            var extra = settings != null ? settings.MaxInFlight : 4;
            // пакет в байтах: UTF-16 в памяти (лёгкий режим) или UTF-8 на диске (до 3 байт на символ)
            var packetBytes = settings != null ? (long)settings.MaxPacketChars * (_lean ? sizeof(char) : 3) : 0;
            var hardPackets = _maxQueuedPackets + extra;
            var hardBytes = _maxQueuedBytes + extra * packetBytes;
            while (_queue.Count > 1 && (_queue.Count > hardPackets || _queuedBytes > hardBytes))
            {
                var packet = _queue[0];
                _queue.RemoveAt(0);
                _queuedBytes -= packet.Bytes;
                StoreDelete(packet.Id);
                _dropped += Math.Max(1, packet.EventCount);
            }
        }

        // Файловое хранилище, от которого отказались после ошибки: отказ игрока от сбора стирает и его файлы.
        private static IAnalyticsStore _lostStore;

        private static void ClearQueue()
        {
            // сначала очередь пуста, потом хранилище — по копии: его код может позвать Complete
            var snapshot = _queue.ToArray();
            _queue.Clear();
            _queuedBytes = 0;
            foreach (var packet in snapshot) StoreDelete(packet.Id);

            // и то, что в очередь не попало: нечитаемые файлы, остатки после отказа диска
            if ((_store ?? _lostStore) is FileAnalyticsStore files) Safe(files.Clear);
        }

        private static int IndexOf(string packetId)
        {
            for (int i = 0; i < _queue.Count; i++)
                if (string.Equals(_queue[i].Id, packetId, StringComparison.Ordinal)) return i;
            return -1;
        }

        private static double Backoff(int attempt)
        {
            var settings = _settings;
            if (settings == null) return 60;
            var delay = settings.RetryBase * Math.Pow(2, Math.Min(30, Math.Max(0, attempt - 1)));
            return Math.Min(delay, settings.RetryMax);
        }

        private static IAnalyticsAdapter Adapter()
        {
            if (_adapter != null) return _adapter;
            if (_lean || _settings == null || !_settings.ExportToFilesByDefault) return null;

            _adapter = new FileExportAdapter();
            return _adapter;
        }

        // ---------------------------------------------------------------- доставка (каждый кадр, не чаще 4 раз в секунду)

        /// <summary>
        /// Доставка. <paramref name="urgent"/> (скрытие страницы, выход): новые пакеты — адаптеру сразу, мимо паузы
        /// старта, паузы повторов и лимита пакетов в полёте: другого кадра может не быть. Уже ждавшие повтора при живом
        /// хранилище — не больше лимита: на диске они не пропадут.
        /// </summary>
        private static void Pump(bool force, bool urgent)
        {
            if (!_booted || _pumping) return; // адаптер позвал Flush/Pump изнутри Deliver — не входить второй раз

            // простой (сбор выключен игроком или некуда доставлять, очередь пуста, пакета нет)
            if (!force && _queue.Count == 0 && _bufferPacketId == null && !CanWrite) return;

            _pumping = true;
            try
            {
                PumpCore(force, urgent);
            }
            catch (Exception e)
            {
                Fault(e);
            }
            finally
            {
                _pumping = false;
            }
        }

        private static void PumpCore(bool force, bool urgent)
        {
            // без опоры на catch (WebGL: NRE не ловится) — настройки проверяются явно на каждом выходе наружу
            if (_settings == null) return;

            var now = Now();
            if (!force && now < _nextPump) return;
            _nextPump = now + 0.25;

            // старый открытый пакет — закрыть
            if (_bufferPacketId != null && _bufferEvents > 0 && now - _bufferOpenedAt >= _settings.MaxPacketAge) Seal();
            if (!_booted) return;

            if (!urgent && now < _deliverNotBefore) return;

            var inFlight = 0;
            _candidates.Clear();

            // Срочный сброс при живом хранилище: пакеты, которые уже ждали повтора, никуда не денутся — отдаётся не больше
            // нескольких. Иначе каждая шторка на телефоне без связи выливала бы в адаптер всю очередь за кадр.
            // Без хранилища (лёгкий режим, отказ диска) пакеты есть только в памяти — отдаётся всё.
            var oldLeft = urgent && _store != null ? _settings.MaxInFlight : int.MaxValue;
            for (var i = _queue.Count - 1; i >= 0; i--)
            {
                var packet = _queue[i];
                if (packet.State == PacketState.InFlight)
                {
                    // аренда истекла — адаптер не ответил, пакет снова ждёт
                    if (now >= packet.LeaseUntil)
                    {
                        packet.State = PacketState.Pending;
                        packet.RetryAt = now + Backoff(packet.Attempt);
                    }
                    else
                    {
                        inFlight++;
                    }
                    continue;
                }

                if (!urgent && now < packet.RetryAt) continue;
                if (urgent && (packet.Attempt > 0 || packet.EventCount < 0) && oldLeft-- <= 0) continue;
                _candidates.Add(packet);
            }

            // порядок доставки — от старых к новым
            _candidates.Reverse();

            if (_candidates.Count == 0) return;

            var adapter = Adapter();
            if (adapter == null) return;

            foreach (var packet in _candidates)
            {
                var settings = _settings;
                if (settings == null) break;
                if (!urgent && inFlight >= settings.MaxInFlight) break;
                if (packet.State != PacketState.Pending || IndexOf(packet.Id) < 0) continue;

                packet.State = PacketState.InFlight;
                packet.Attempt++;
                packet.LeaseUntil = now + settings.DeliveryLease;
                inFlight++;

                try
                {
                    adapter.Deliver(packet);
                }
                catch (Exception e)
                {
                    Debug.LogException(e);
                    Fail(packet.Id);
                }

                // адаптер мог выключить модуль (отказ, выключение сбора с очисткой) — дальше без настроек нельзя
                if (!_booted) break;
            }

            _candidates.Clear();
        }
    }
}
