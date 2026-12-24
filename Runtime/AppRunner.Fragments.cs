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
    /// Показ ждёт <c>OnDeactivate</c> прежнего фрагмента. Новый запрос к тому же хосту перебивает ждущий: побеждает
    /// последний, на экране всегда один фрагмент хоста.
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

            // Показ из OnUnmount или отмены MountToken самого фрагмента: снос доехал бы уже по показанному.
            if (_unmounting == slot)
            {
                Debug.LogWarning($"[AppCore] Фрагмент \"{_views.Ids[slot]}\" не показан: он прямо сейчас сносится.");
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

            // Фрагмент без вёрстки не показать: проверяем до того, как снимать прежний.
            if (!_mounted[slot] && _views.Trees[slot] == null)
            {
                Debug.LogError($"[AppCore] Фрагмент \"{_views.Ids[slot]}\" не показан: у него не задана вёрстка.", this);
                return;
            }

            var shown = _shownInHost[owner];
            var host = _hosts[owner][index];

            // Последний запрос хоста главный: перебитый показ после своих ожиданий выходит.
            var version = ++_hostVersion[owner][index];

            // И последний запрос самого фрагмента: показ в другой хост, который ещё чего-то ждёт, отменён.
            var request = ++_fragmentRequest[slot];
            if (shown[index] == slot && _visible[slot]) return;

            var previous = shown[index];
            if (previous >= 0 && previous != slot)
            {
                shown[index] = -1;
                await HideFragmentCore(previous);
                ThrowIfDestroyed();   // раннер уничтожили во время OnDeactivate — не монтируем
                if (_hostVersion[owner][index] != version || _fragmentRequest[slot] != request) return;
            }

            // Фрагмент показан в другом хосте этого вью: снимаем его оттуда штатно.
            for (var i = 0; i < shown.Length; i++)
            {
                if (i == index || shown[i] != slot) continue;
                shown[i] = -1;
                _hostVersion[owner][i]++;
                await HideFragmentCore(slot);
                ThrowIfDestroyed();
                if (_hostVersion[owner][index] != version || _fragmentRequest[slot] != request) return;
                break;
            }

            // Прежний фрагмент, чей OnDeactivate ещё идёт (быстрое переключение вкладок), место уже уступил.
            ConcealLeaving(host, slot);

            // Тот же фрагмент попросили в другой хост: сносим и разворачиваем заново.
            if (_mounted[slot] && !ReferenceEquals(_fragmentParent[slot], host)) UnmountView(slot);

            MountView(slot, host);
            if (_roots[slot] == null) return;   // вёрстка не собралась — ошибка в логе, хост свободен

            // Initialize сам показал в этом хосте другой фрагмент: побеждает последний запрос.
            if (_hostVersion[owner][index] != version)
            {
                if (!_visible[slot]) _roots[slot].style.display = DisplayStyle.None;
                return;
            }

            shown[index] = slot;
            await ShowFragmentCore(slot);
        }

        /// <summary>Скрывает то, что показано в хосте вью-владельца.</summary>
        internal async UniTask HideFragmentIn(int owner, string hostId)
        {
            if (IsStopping || !_mounted[owner]) return;

            var index = ResolveHost(owner, hostId);
            if (index < 0) return;

            _hostVersion[owner][index]++;   // показ, который ещё ждёт ухода прежнего фрагмента, отменяется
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

            _fragmentVersion[slot]++;   // скрытие, которое ещё ждёт OnDeactivate, показанный фрагмент не тронет
            root.style.display = DisplayStyle.Flex;
            SetVisible(slot, true);

            await RunHook(slot, ViewHook.Activate);
        }

        /// <summary>Скрытие фрагмента. Упавший или зависший <c>OnDeactivate</c> его не отменяет.</summary>
        private async UniTask HideFragmentCore(int slot)
        {
            if (_roots[slot] == null || !_visible[slot]) return;

            var version = ++_fragmentVersion[slot];
            SetVisible(slot, false);

            // Незаконченный OnActivate спрятанного фрагмента никого больше не держит: ждут его без срока.
            ReleaseHooksOf(slot, ViewHook.Activate);

            // Контроллеру даём отработать ДО сноса: в OnDeactivate он ещё может читать вёрстку.
            await RunHook(slot, ViewHook.Deactivate);

            // Снесли, пока ждали, либо показали снова — скрывать уже нечего.
            var root = _roots[slot];
            if (root == null || IsStopping || _fragmentVersion[slot] != version) return;

            if (_views.FragmentUnmountOnHide[_views.FragmentPosition(slot)]) UnmountView(slot);
            else root.style.display = DisplayStyle.None;
        }

        private void ConcealLeaving(FragmentHost host, int except)
        {
            for (var slot = 0; slot < _views.Count; slot++)
            {
                if (slot == except || _visible[slot] || !ReferenceEquals(_fragmentParent[slot], host)) continue;
                var root = _roots[slot];
                if (root != null) root.style.display = DisplayStyle.None;
            }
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
