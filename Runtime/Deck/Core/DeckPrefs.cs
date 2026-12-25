using System;
using UnityEngine;
using Unity.Scripting.LifecycleManagement;

namespace Exerussus.AppCore.Deck
{
    /// <summary>
    /// Запись в PlayerPrefs, которая не роняет действие: квота хранилища браузера кончилась — консоль всё равно выполняет команду,
    /// а проба включается. Предупреждение — одно за запуск.
    /// </summary>
    [NoAutoStaticsCleanup]
    internal static class DeckPrefs
    {
        private static bool _warned;

        public static void SetString(string key, string value)
        {
            try { PlayerPrefs.SetString(key, value); }
            catch (Exception e) { Warn(e); }
        }

        public static void SetInt(string key, int value)
        {
            try { PlayerPrefs.SetInt(key, value); }
            catch (Exception e) { Warn(e); }
        }

        public static void SetFloat(string key, float value)
        {
            try { PlayerPrefs.SetFloat(key, value); }
            catch (Exception e) { Warn(e); }
        }

        public static void Save()
        {
            try { PlayerPrefs.Save(); }
            catch (Exception e) { Warn(e); }
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void Reset() => _warned = false;

        private static void Warn(Exception e)
        {
            if (_warned) return;
            _warned = true;
            Debug.LogWarning("[AppDeck] PlayerPrefs не записались — настройки консоли живут до конца запуска: " + e.Message);
        }
    }
}
