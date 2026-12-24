using System;
using System.Collections.Generic;
using System.Reflection;
using System.Text;
using UnityEngine;
using Unity.Scripting.LifecycleManagement;

namespace Exerussus.AppCore.Deck
{
    /// <summary>
    /// Реестр проб: найденные и зарегистрированные пробы, открытые скоупы, память включения, список тика.
    /// Состояние — в приватной статике, наружу через <see cref="Probes"/> и команду <c>probe</c>.
    /// Сбрасывается вместе с AppDeck на SubsystemRegistration. Только главный поток.
    /// </summary>
    [NoAutoStaticsCleanup]
    internal static class ProbeRegistry
    {
        internal sealed class Entry
        {
            public IProbe Probe;
            public string Id;
            public string Purpose;
            public string Scope;

            /// <summary>Кто зарегистрировал вручную. null — найдена по атрибуту.</summary>
            public object Owner;

            public CommandSpec Spec;
            public CommandHandler EnableHandler;
            public bool Enabled;

            /// <summary>Enable пробы бросил посередине — есть что возвращать. Отказ через <c>ctx.Error</c> — не сбой: проба сама решила не включаться.</summary>
            public bool Entered;
        }

        private const string MemoryKey = "AppCore.Probes.Memory";

        private static readonly List<Entry> _entries = new List<Entry>();
        private static readonly Dictionary<string, Entry> _byId = new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);
        private static readonly List<string> _scopeNames = new List<string>();
        private static readonly List<object> _scopeOwners = new List<object>();
        private static readonly Dictionary<string, string> _memory = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private static readonly List<Action> _resets = new List<Action>();

        private static Entry[] _ticks = Array.Empty<Entry>();
        private static int _enabledCount;
        private static bool _memoryLoaded;
        private static ProbeRunner _runner;
        private static bool _quitSubscribed;

        public static Func<long> TickSource;

        public static int EnabledCount => _enabledCount;

        internal static IReadOnlyList<Entry> Entries => _entries;

        // ================================================================ жизненный цикл

        /// <summary>Новый запуск: забыть прошлый (без Disable — объекты прошлого запуска уже мертвы).</summary>
        internal static void Reset()
        {
            ProbeLog.Reset();

            _entries.Clear();
            _byId.Clear();
            _scopeNames.Clear();
            _scopeOwners.Clear();
            _memory.Clear();
            _memoryLoaded = false;
            _ticks = Array.Empty<Entry>();
            _enabledCount = 0;
            _runner = null;
            TickSource = null;

            // слоты точек проб: список не чистим — статический конструктор ProbePoint<T> второй раз не позовётся
            for (var i = 0; i < _resets.Count; i++) _resets[i]();

            if (_quitSubscribed) Application.quitting -= OnQuit;
            Application.quitting += OnQuit;
            _quitSubscribed = true;
        }

        internal static void AddReset(Action reset)
        {
            if (reset != null) _resets.Add(reset);
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        private static void Discover()
        {
#if UNITY_EDITOR || APPCORE_DEV || APPCORE_PROBES
            LoadMemory();

            foreach (Type type in FindProbeTypes())
            {
                IProbe probe = Create(type);
                if (probe == null) continue;

                var attribute = (ProbeAttribute)type.GetCustomAttribute(typeof(ProbeAttribute), false);
                // битая проба (бросающее свойство) не должна забрать с собой остальные
                try { Add(probe, null, attribute?.Scope); }
                catch (Exception e) { Debug.LogException(e); }
            }
#endif
        }

        private static void OnQuit()
        {
            // включённые пробы не выключаем: мир уже рушится, а Disable полез бы в него
            ProbeLog.Close();
        }

        // ================================================================ поиск по атрибуту

        private static IEnumerable<Type> FindProbeTypes()
        {
#if UNITY_EDITOR
            return UnityEditor.TypeCache.GetTypesWithAttribute<ProbeAttribute>();
#else
            var result = new List<Type>();
            Assembly deck = typeof(IProbe).Assembly;
            string deckName = deck.GetName().Name;

            foreach (Assembly assembly in UnityEngine.Assemblies.CurrentAssemblies.GetLoadedAssemblies())
            {
                if (assembly != deck && !References(assembly, deckName)) continue;

                Type[] types;
                try
                {
                    types = assembly.GetTypes();
                }
                catch (ReflectionTypeLoadException e)
                {
                    types = e.Types;
                }

                foreach (Type type in types)
                {
                    if (type != null && type.IsDefined(typeof(ProbeAttribute), false)) result.Add(type);
                }
            }

            return result;
#endif
        }

#if !UNITY_EDITOR
        private static bool References(Assembly assembly, string name)
        {
            foreach (AssemblyName reference in assembly.GetReferencedAssemblies())
            {
                if (reference.Name == name) return true;
            }

            return false;
        }
#endif

        private static IProbe Create(Type type)
        {
            if (type.IsAbstract || !typeof(IProbe).IsAssignableFrom(type))
            {
                Debug.LogWarning($"[Probes] {type.FullName}: [Probe] на типе, который не реализует IProbe или абстрактный.");
                return null;
            }

            try
            {
                return (IProbe)Activator.CreateInstance(type, nonPublic: true);
            }
            catch (Exception e)
            {
                Debug.LogWarning($"[Probes] {type.FullName}: не создаётся конструктором без параметров — {e.GetBaseException().Message}");
                return null;
            }
        }

        // ================================================================ регистрация

        internal static void Register(IProbe probe, object owner, string scope)
        {
            if (probe == null || owner == null)
            {
                Debug.LogWarning("[Probes] Register: нужны проба и владелец.");
                return;
            }

            Add(probe, owner, string.IsNullOrWhiteSpace(scope) ? null : scope);
        }

        internal static void Unregister(object owner)
        {
            if (owner == null) return;

            for (int i = _entries.Count - 1; i >= 0; i--)
            {
                Entry entry = _entries[i];
                if (entry.Owner == null || !Equals(entry.Owner, owner)) continue;

                if (entry.Enabled) DisableCore(entry, "снята");
                _entries.RemoveAt(i);
                _byId.Remove(entry.Id);
            }
        }

        private static void Add(IProbe probe, object owner, string scope)
        {
            string id = probe.Id;
            string kind = probe.GetType().FullName;

            if (!CommandSpec.IsValidName(id) || id.IndexOf('*') >= 0)
            {
                Debug.LogWarning($"[Probes] {kind}: недопустимый Id «{id}» — буквы, цифры, «_», «.», «-».");
                return;
            }

            if (_byId.TryGetValue(id, out Entry existing))
            {
                Debug.LogWarning($"[Probes] {kind}: Id «{id}» уже занят ({existing.Probe.GetType().FullName}) — проба пропущена.");
                return;
            }

            ArgSpec[] args;
            try
            {
                args = CommandSignature.Parse(probe.Signature);
            }
            catch (ArgumentException e)
            {
                Debug.LogWarning($"[Probes] {id}: {e.Message}");
                return;
            }

            CommandSpec spec;
            try
            {
                spec = new CommandSpec(id, probe.Purpose, args, hidden: true);
                CommandRegistry.PrepareDefaults(spec);
            }
            catch (ArgumentException e)
            {
                Debug.LogWarning($"[Probes] {id}: {e.Message}");
                return;
            }

            var entry = new Entry
            {
                Probe = probe,
                Id = id,
                Purpose = probe.Purpose ?? string.Empty,
                Scope = scope,
                Owner = owner,
                Spec = spec,
            };
            entry.EnableHandler = ctx =>
            {
                entry.Entered = true;
                entry.Probe.Enable(ctx);
                entry.Entered = false;
            };

            int at = 0;
            while (at < _entries.Count && string.Compare(_entries[at].Id, id, StringComparison.OrdinalIgnoreCase) < 0) at++;
            _entries.Insert(at, entry);
            _byId.Add(id, entry);

            if (IsAvailable(entry) && _memory.TryGetValue(id, out string remembered)) EnableCore(entry, remembered, "память");
        }

        // ================================================================ скоупы

        internal static void Enter(string scope, object owner)
        {
            if (string.IsNullOrWhiteSpace(scope)) return;

            owner ??= scope;
            for (var i = 0; i < _scopeNames.Count; i++)
            {
                if (Same(_scopeNames[i], scope) && Equals(_scopeOwners[i], owner)) return;
            }

            bool wasOpen = IsScopeOpen(scope);
            _scopeNames.Add(scope);
            _scopeOwners.Add(owner);
            if (wasOpen) return;

            LoadMemory();
            for (var i = 0; i < _entries.Count; i++)
            {
                Entry entry = _entries[i];
                if (entry.Enabled || !Same(entry.Scope, scope) || !IsAvailable(entry)) continue;
                if (_memory.TryGetValue(entry.Id, out string remembered)) EnableCore(entry, remembered, "память");
            }
        }

        internal static void Exit(object owner)
        {
            if (owner == null) return;

            for (int i = _scopeOwners.Count - 1; i >= 0; i--)
            {
                if (!Equals(_scopeOwners[i], owner)) continue;

                string scope = _scopeNames[i];
                _scopeNames.RemoveAt(i);
                _scopeOwners.RemoveAt(i);
                if (IsScopeOpen(scope)) continue;

                for (int e = _entries.Count - 1; e >= 0; e--)
                {
                    Entry entry = _entries[e];
                    if (entry.Enabled && Same(entry.Scope, scope)) DisableCore(entry, "скоуп " + scope + " закрыт");
                }
            }
        }

        internal static bool IsScopeOpen(string scope)
        {
            if (scope == null) return true;

            for (var i = 0; i < _scopeNames.Count; i++)
            {
                if (Same(_scopeNames[i], scope)) return true;
            }

            return false;
        }

        internal static bool IsAvailable(Entry entry) => entry.Scope == null || IsScopeOpen(entry.Scope);

        private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

        // ================================================================ включение

        internal static Entry Find(string id) => id != null && _byId.TryGetValue(id, out Entry entry) ? entry : null;

        internal static bool IsEnabled(string id) => Find(id)?.Enabled == true;

        internal static bool IsRemembered(string id)
        {
            LoadMemory();
            return id != null && _memory.ContainsKey(id);
        }

        /// <summary>
        /// Включить. <paramref name="args"/> null — прежние аргументы из памяти. Включена и аргументы новые —
        /// перезапуск. Скоуп закрыт — только запомнить: включится при входе.
        /// </summary>
        internal static bool EnableById(string id, string args, bool echo)
        {
            Entry entry = Find(id);
            if (entry == null) return false;

            LoadMemory();
            if (args == null) args = _memory.TryGetValue(entry.Id, out string remembered) ? remembered : string.Empty;
            args = args.Trim();

            if (!IsAvailable(entry))
            {
                Remember(entry.Id, args);
                if (echo) AppDeck.Print($"{entry.Id}: включится в скоупе {entry.Scope}");
                return true;
            }

            if (entry.Enabled)
            {
                if (_memory.TryGetValue(entry.Id, out string current) && current == args) return true;
                DisableCore(entry, null);
            }

            return EnableCore(entry, args, null);
        }

        internal static bool DisableById(string id)
        {
            Entry entry = Find(id);
            if (entry == null) return false;

            Forget(entry.Id);
            if (entry.Enabled) DisableCore(entry, null);
            return true;
        }

        /// <summary>Выключить всё и забыть.</summary>
        internal static void DisableAll()
        {
            LoadMemory();
            _memory.Clear();
            SaveMemory();

            for (int i = _entries.Count - 1; i >= 0; i--)
            {
                if (_entries[i].Enabled) DisableCore(_entries[i], null);
            }
        }

        private static bool EnableCore(Entry entry, string args, string reason)
        {
            string line = string.IsNullOrEmpty(args) ? entry.Id : entry.Id + " " + args;
            entry.Entered = false;
            bool ok = AppDeck.Commands.ExecuteWith(entry.Spec, entry.EnableHandler, line, CommandSource.Code, AppDeck.Target);

            if (!ok)
            {
                // Упавшая посередине проба уже могла подписаться и подменить. Не начатая и отказавшая сама
                // (ctx.Error) — нет: её Disable вернул бы то, чего она не сохраняла.
                if (entry.Entered)
                {
                    try { entry.Probe.Disable(); }
                    catch (Exception e) { AppDeck.Print($"{entry.Id}: Disable после сбоя Enable упал: {e.GetType().Name}: {e.Message}", DeckLogType.Error, e.ToString()); }
                }

                Forget(entry.Id);
                return false;
            }

            entry.Enabled = true;
            _enabledCount++;
            Remember(entry.Id, args);
            if (entry.Probe is IProbeTick) AddTick(entry);
            EnsureRunner();

            AppDeck.Print(reason == null ? entry.Id + ": on" : $"{entry.Id}: on ({reason})");
            return true;
        }

        private static void DisableCore(Entry entry, string reason)
        {
            entry.Enabled = false;
            _enabledCount--;
            RemoveTick(entry);

            try
            {
                entry.Probe.Disable();
            }
            catch (Exception e)
            {
                AppDeck.Print($"{entry.Id}: Disable упал: {e.GetType().Name}: {e.Message}", DeckLogType.Error, e.ToString());
            }

            AppDeck.Print(reason == null ? entry.Id + ": off" : $"{entry.Id}: off ({reason})");

            if (_enabledCount > 0) return;

            _enabledCount = 0;
            ProbeLog.OnAllOff();
            if (_runner != null) _runner.enabled = false;
        }

        // ================================================================ тик

        private static void AddTick(Entry entry)
        {
            var next = new Entry[_ticks.Length + 1];
            Array.Copy(_ticks, next, _ticks.Length);
            next[_ticks.Length] = entry;
            _ticks = next;
        }

        private static void RemoveTick(Entry entry)
        {
            int index = Array.IndexOf(_ticks, entry);
            if (index < 0) return;

            var next = new Entry[_ticks.Length - 1];
            Array.Copy(_ticks, 0, next, 0, index);
            Array.Copy(_ticks, index + 1, next, index, _ticks.Length - index - 1);
            _ticks = next;
        }

        /// <summary>Раз в кадр (LateUpdate раннера). Массив заменяется при изменении — перебор безопасен.</summary>
        internal static void TickAll()
        {
            Entry[] ticks = _ticks;
            for (var i = 0; i < ticks.Length; i++)
            {
                Entry entry = ticks[i];
                if (!entry.Enabled) continue;

                try
                {
                    ((IProbeTick)entry.Probe).Tick();
                }
                catch (Exception e)
                {
                    AppDeck.Print($"{entry.Id}: Tick упал: {e.GetType().Name}: {e.Message}", DeckLogType.Error, e.ToString());
                    Forget(entry.Id);
                    DisableCore(entry, "ошибка");
                }
            }
        }

        private static void EnsureRunner()
        {
            if (!Application.isPlaying) return;

            if (_runner == null) _runner = ProbeRunner.Create();
            _runner.enabled = true;
        }

        internal static void RunnerDestroyed(ProbeRunner runner)
        {
            if (_runner == runner) _runner = null;
        }

        // ================================================================ память

        private static void Remember(string id, string args)
        {
            LoadMemory();
            if (_memory.TryGetValue(id, out string current) && current == args) return;

            _memory[id] = args ?? string.Empty;
            SaveMemory();
        }

        private static void Forget(string id)
        {
            LoadMemory();
            if (_memory.Remove(id)) SaveMemory();
        }

        private static void LoadMemory()
        {
            if (_memoryLoaded) return;
            _memoryLoaded = true;

#if UNITY_EDITOR || APPCORE_DEV
            string text = PlayerPrefs.GetString(MemoryKey, string.Empty);
            if (text.Length == 0) return;

            foreach (string line in text.Split('\n'))
            {
                if (line.Length == 0) continue;

                int tab = line.IndexOf('\t');
                if (tab < 0) _memory[line] = string.Empty;
                else _memory[line.Substring(0, tab)] = line.Substring(tab + 1);
            }
#endif
        }

        private static void SaveMemory()
        {
#if UNITY_EDITOR || APPCORE_DEV
            var sb = new StringBuilder();
            foreach (KeyValuePair<string, string> pair in _memory) sb.Append(pair.Key).Append('\t').Append(pair.Value).Append('\n');

            PlayerPrefs.SetString(MemoryKey, sb.ToString());
            PlayerPrefs.Save();
#endif
        }
    }
}
