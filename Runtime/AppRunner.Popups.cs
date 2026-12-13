using System;
using Cysharp.Threading.Tasks;
using UnityEngine;
using UnityEngine.UIElements;
using Exerussus.AppCore.Internal;
using Exerussus.AppCore.Navigation;
using Exerussus.AppCore.Views;

namespace Exerussus.AppCore
{
    /// <summary>
    /// Стек попапов: открытие, закрытие и переключение.
    /// </summary>
    public partial class AppRunner
    {
        private bool _isChangingPopup;

        /// <summary>Стек открытых попапов (слоты); вершина — <c>_popupStack[_popupCount - 1]</c>.</summary>
        private int[] _popupStack = Array.Empty<int>();
        private int _popupCount;

        private readonly ListenerList<PopupId> _popupOpened = new();
        private readonly ListenerList<PopupId> _popupClosed = new();

        private Func<bool> _isPopupBusy;

        /// <summary>После открытия попапа. Главный поток; упавший подписчик не мешает остальным.</summary>
        public event Action<PopupId> OnPopupOpened
        {
            add => _popupOpened.Add(value);
            remove => _popupOpened.Remove(value);
        }

        /// <summary>После закрытия попапа.</summary>
        public event Action<PopupId> OnPopupClosed
        {
            add => _popupClosed.Add(value);
            remove => _popupClosed.Remove(value);
        }

        /// <summary>Верхний открытый попап. <see cref="PopupId.None"/> — попапов нет.</summary>
        public PopupId TopPopup => _popupCount > 0 ? _views.PopupAt(_popupStack[_popupCount - 1]) : PopupId.None;

        /// <summary>Закрывает верхний попап (если есть) и открывает указанный.</summary>
        /// <remarks>
        /// Попап, уже стоящий наверху, повторно не открывается; попап, открытый ниже по стеку, — отказ с предупреждением.
        /// </remarks>
        public void SwitchPopup(PopupId popup)
        {
            var slot = SlotOf(popup);
            if (slot < 0)
            {
                Debug.LogError($"Popup {popup} is not exist.");
                return;
            }

            SwitchPopupInternal(slot).Forget(LogFault);
        }

        /// <summary>Открыт ли попап (лежит ли он в стеке).</summary>
        public bool IsActive(PopupId popup)
        {
            var slot = SlotOf(popup);
            return slot >= 0 && IsInPopupStack(slot);
        }

        /// <summary>Открыт ли хотя бы один попап.</summary>
        public bool IsActiveAnyPopup() => _popupCount > 0;

        /// <summary>Открывает попап поверх стека; новый попап получает фокус.</summary>
        public void OpenPopup(PopupId popup)
        {
            // Перезапуск или разборка: вью и стек уже не живут — запрос молча отбрасывается.
            if (IsStopping) return;
            var slot = SlotOf(popup);
            if (slot < 0)
            {
                Debug.LogError($"Popup {popup} is not exist.");
                return;
            }

            OpenPopupInternal(slot).Forget(LogFault);
        }

        /// <summary>Закрывает верхний попап; фокус возвращается предыдущему.</summary>
        public void CloseActivePopup()
        {
            if (IsStopping || _popupCount == 0) return;
            CloseActivePopupInternal().Forget(LogFault);
        }

        private bool IsInPopupStack(int slot)
        {
            for (var i = 0; i < _popupCount; i++)
                if (_popupStack[i] == slot) return true;
            return false;
        }

        private int PeekPopup() => _popupStack[_popupCount - 1];

        private int PopPopup() => _popupStack[--_popupCount];

        private bool RejectReopen(int slot)
        {
            if (_popupCount == 0) return false;
            if (PeekPopup() == slot) return true;
            if (!IsInPopupStack(slot)) return false;

            Debug.LogWarning($"[AppCore] Попап \"{_views.Ids[slot]}\" уже открыт ниже по стеку — повторное открытие отклонено.", this);
            return true;
        }

        private async UniTask<bool> ShowPopupCore(int slot)
        {
            MountView(slot, _popupsLayer);

            var root = _roots[slot];
            if (root == null) return false;   // пустой попап в стеке перехватывал бы «назад», а закрыть его было бы нечем

            root.style.display = DisplayStyle.Flex;
            root.BringToFront();
            _popupStack[_popupCount++] = slot;
            SetVisible(slot, true);

            if (_controllers[slot] is AppPopupController controller)
            {
                await controller.OnActivate();
                ThrowIfDestroyed();
                await controller.OnShow();
                ThrowIfDestroyed();
            }

            _popupOpened.Invoke(_views.PopupAt(slot));
            return true;
        }

        private async UniTask HidePopupCore(int slot)
        {
            if (_controllers[slot] is AppPopupController controller)
            {
                await controller.OnHide();
                ThrowIfDestroyed();
                await controller.OnDeactivate();
                ThrowIfDestroyed();
            }

            // Вёрстка попапа живёт на панели: без скрытия он оставался бы поверх страницы и забирал ввод.
            var root = _roots[slot];
            if (root != null) root.style.display = DisplayStyle.None;
            SetVisible(slot, false);
            _popupClosed.Invoke(_views.PopupAt(slot));
        }

        private void FocusTopPopup()
        {
            if (_popupCount == 0) return;
            if (_controllers[PeekPopup()] is AppPopupController top) top.OnFocus().Forget(LogFault);
        }

        private async UniTask SwitchPopupInternal(int slot)
        {
            if (_isChangingPopup)
            {
                Debug.LogWarning($"Popup switch to {_views.Ids[slot]} ignored: popup transition in progress.");
                return;
            }

            if (RejectReopen(slot)) return;

            _isChangingPopup = true;
            try
            {
                if (_popupCount > 0)
                {
                    var current = PopPopup();
                    if (_controllers[current] is AppPopupController c) await c.OnUnfocus();
                    ThrowIfDestroyed();
                    await HidePopupCore(current);
                }

                await ShowPopupCore(slot);
            }
            finally
            {
                _isChangingPopup = false;
            }

            FocusTopPopup();
        }

        private async UniTask OpenPopupInternal(int slot)
        {
            if (_isChangingPopup)
            {
                Debug.LogWarning($"Popup {_views.Ids[slot]} ignored: popup transition in progress.");
                return;
            }

            if (RejectReopen(slot)) return;

            _isChangingPopup = true;
            try
            {
                if (_popupCount > 0 && _controllers[PeekPopup()] is AppPopupController current)
                {
                    await current.OnUnfocus();
                    ThrowIfDestroyed();
                }

                await ShowPopupCore(slot);
            }
            finally
            {
                _isChangingPopup = false;
            }

            // Фокус — верхнему: новому попапу, а если открыть не удалось — прежнему, уже получившему OnUnfocus.
            FocusTopPopup();
        }

        private async UniTask CloseActivePopupInternal()
        {
            if (_isChangingPopup || _popupCount == 0) return;

            _isChangingPopup = true;
            try
            {
                var slot = PopPopup();
                if (_controllers[slot] is AppPopupController c) await c.OnUnfocus();
                ThrowIfDestroyed();
                await HidePopupCore(slot);
            }
            finally
            {
                _isChangingPopup = false;
            }

            FocusTopPopup();
        }

        private async UniTask CloseAllPopups()
        {
            while (_isChangingPopup)
            {
                _isPopupBusy ??= () => _isChangingPopup;
                await UniTask.WaitWhile(_isPopupBusy, cancellationToken: _lifetimeToken);
            }

            if (_popupCount == 0) return;

            _isChangingPopup = true;
            try
            {
                if (_controllers[PeekPopup()] is AppPopupController focused)
                {
                    await focused.OnUnfocus();
                    ThrowIfDestroyed();
                }

                while (_popupCount > 0) await HidePopupCore(PopPopup());
            }
            finally
            {
                _isChangingPopup = false;
            }
        }
    }
}
