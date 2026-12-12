using UnityEngine;

namespace Exerussus.AppCore.Deck
{
    /// <summary>
    /// Кадр для проб: тик включённых и сброс записей PRB. Создаётся при первом включении пробы и
    /// выключается, когда включённых не осталось, — выключенные пробы кадра не стоят.
    /// </summary>
    [AddComponentMenu("")]
    internal sealed class ProbeRunner : MonoBehaviour
    {
        public static ProbeRunner Create()
        {
            var go = new GameObject("[AppCore.Probes]");
            DontDestroyOnLoad(go);
            AppRunner.IgnoreOnRestart(go);   // пробы живут через перезапуск приложения
            return go.AddComponent<ProbeRunner>();
        }

        private void LateUpdate()
        {
            ProbeRegistry.TickAll();
            ProbeLog.Update();
        }

        private void OnDestroy() => ProbeRegistry.RunnerDestroyed(this);
    }
}
