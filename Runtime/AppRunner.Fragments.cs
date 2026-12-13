using Cysharp.Threading.Tasks;
using UnityEngine;
using UnityEngine.UIElements;
using Exerussus.AppCore.Navigation;
using Exerussus.AppCore.Views;

namespace Exerussus.AppCore
{
    /// <summary>
    /// Фрагменты: сменное содержимое внутри страницы или попапа. Владелец и хост по умолчанию — из реестра.
    /// </summary>
    /// <remarks>
    /// Переключать фрагменты одного хоста должен один владелец: параллельные показы в одном хосте переплетутся —
    /// показ ждёт <c>OnDeactivate</c> прежнего фрагмента.
    /// </remarks>
    public partial class AppRunner
    {
        /// <summary>Показан ли фрагмент прямо сейчас.</summary>
        public bool IsShown(FragmentId fragment)
        {
            var slot = SlotOf(fragment);
            return slot >= 0 && _visible[slot];
        }

        /// <summary>
        /// Разворачивает фрагмент в хосте вью-владельца. Хост — из аргумента, иначе из реестра, иначе единственный хост.
        /// Прежнее содержимое хоста скрывается.
        /// </summary>
        internal async UniTask ShowFragmentIn(int owner, FragmentId fragment, string hostId)
        {
            if (IsStopping) return;
            var slot = SlotOf(fragment);
            if (slot < 0)
            {
                Debug.LogError($"[AppCore] Фрагмент {fragment} не найден в реестре.");
                return;
            }

            var position = _views.FragmentPosition(slot);
            if (_views.FragmentOwnerSlot[position] != owner)
            {
                Debug.LogError($"[AppCore] Фрагмент \"{_views.Ids[slot]}\" принадлежит другому вью, а не \"{_views.Ids[owner]}\".");
                return;
            }

            if (!_mounted[owner])
            {
                Debug.LogError($"[AppCore] Вью \"{_views.Ids[owner]}\" ещё не смонтировано — фрагмент \"{_views.Ids[slot]}\" показать негде.");
                return;
            }

            var index = ResolveHost(owner, hostId ?? _views.FragmentHost[position]);
            if (index < 0) return;

            var shown = _shownInHost[owner];
            var host = _hosts[owner][index];

            if (shown[index] == slot)
            {
                await ShowFragmentCore(slot);   // no-op, если уже показан
                return;
            }

            if (shown[index] >= 0)
            {
                await HideFragmentCore(shown[index]);
                ThrowIfDestroyed();   // раннер уничтожили во время OnDeactivate — не монтируем
            }

            // Фрагмент показан в другом хосте этого вью: снимаем его оттуда штатно.
            for (var i = 0; i < shown.Length; i++)
            {
                if (i == index || shown[i] != slot) continue;
                shown[i] = -1;
                await HideFragmentCore(slot);
                ThrowIfDestroyed();
                break;
            }

            shown[index] = slot;

            // Тот же фрагмент попросили в другой хост: сносим и разворачиваем заново.
            if (_mounted[slot] && !ReferenceEquals(_fragmentParent[slot], host)) UnmountView(slot);

            MountView(slot, host);
            await ShowFragmentCore(slot);
        }

        /// <summary>Скрывает то, что показано в хосте вью-владельца.</summary>
        internal async UniTask HideFragmentIn(int owner, string hostId)
        {
            if (IsStopping || !_mounted[owner]) return;

            var index = ResolveHost(owner, hostId);
            if (index < 0) return;

            var shown = _shownInHost[owner];
            var slot = shown[index];
            if (slot < 0) return;

            shown[index] = -1;
            await HideFragmentCore(slot);
        }

        /// <summary>Что показано в хосте вью-владельца.</summary>
        internal FragmentId GetShownFragmentIn(int owner, string hostId)
        {
            if (!_mounted[owner]) return FragmentId.None;

            var index = ResolveHost(owner, hostId, quiet: true);
            if (index < 0) return FragmentId.None;

            var slot = _shownInHost[owner][index];
            return slot >= 0 ? _views.FragmentAt(slot) : FragmentId.None;
        }

        private async UniTask ShowFragmentCore(int slot)
        {
            var root = _roots[slot];
            if (root == null || _visible[slot]) return;

            root.style.display = DisplayStyle.Flex;
            SetVisible(slot, true);

            if (_controllers[slot] is AppFragmentController controller) await controller.OnActivate();
        }

        private async UniTask HideFragmentCore(int slot)
        {
            if (_roots[slot] == null || !_visible[slot]) return;

            SetVisible(slot, false);

            // Контроллеру даём отработать ДО сноса: в OnDeactivate он ещё может читать вёрстку.
            if (_controllers[slot] is AppFragmentController controller) await controller.OnDeactivate();

            var root = _roots[slot];
            if (root == null) return;   // снесли, пока ждали

            if (_views.FragmentUnmountOnHide[_views.FragmentPosition(slot)]) UnmountView(slot);
            else root.style.display = DisplayStyle.None;
        }

        private int ResolveHost(int owner, string hostId, bool quiet = false)
        {
            var hosts = _hosts[owner];
            if (hosts == null || hosts.Length == 0)
            {
                if (!quiet) Debug.LogError($"[AppCore] У вью \"{_views.Ids[owner]}\" нет FragmentHost.");
                return -1;
            }

            if (string.IsNullOrEmpty(hostId))
            {
                if (hosts.Length == 1) return 0;
                if (!quiet) Debug.LogError($"[AppCore] У вью \"{_views.Ids[owner]}\" несколько хостов — укажите hostId.");
                return -1;
            }

            for (var i = 0; i < hosts.Length; i++)
                if (string.Equals(hosts[i].HostId, hostId, System.StringComparison.Ordinal)) return i;

            if (!quiet) Debug.LogError($"[AppCore] У вью \"{_views.Ids[owner]}\" нет хоста \"{hostId}\".");
            return -1;
        }
    }
}
