using System.Collections.Generic;
using Exerussus.AppCore.Layers;
using UnityEngine;
using UnityEngine.UIElements;

namespace Exerussus.AppCore.UI
{
    /// <summary>
    /// Можно ли сейчас отдавать ввод игре: указатель не над интерфейсом, модальное окно закрыто, никто не заблокировал.
    /// </summary>
    /// <remarks>
    /// Игровой ввод спрашивает <see cref="BlocksGameInput"/> перед реакцией на клик или касание. Проверка
    /// «над интерфейсом» — один <c>panel.Pick</c>, результат кэшируется на кадр для той же точки.
    /// Свои причины блокировки (меню паузы, катсцена) — <see cref="Block"/> / <see cref="Unblock"/> с владельцем.
    /// </remarks>
    public sealed class UiInputGate
    {
        private readonly AppRunner _runner;
        private readonly ConfirmService _confirms;
        private readonly List<object> _blockers = new(4);

        private int _cachedFrame = -1;
        private Vector2 _cachedPoint;
        private bool _cachedOver;

        public UiInputGate(AppRunner runner, ConfirmService confirms)
        {
            _runner = runner;
            _confirms = confirms;
        }

        public bool IsModalOpen => _confirms != null && _confirms.IsOpen;
        public bool IsBlocked => _blockers.Count > 0;

        /// <summary>Игре ввод не отдаём: модальное окно, явная блокировка или указатель над интерфейсом.</summary>
        public bool BlocksGameInput(Vector2 screenPosition) => IsModalOpen || IsBlocked || IsPointerOverUi(screenPosition);

        /// <summary>Указатель в экранных координатах (как у Input: 0,0 — левый низ) над интерактивным элементом UI.</summary>
        public bool IsPointerOverUi(Vector2 screenPosition)
        {
            var frame = Time.frameCount;
            if (frame == _cachedFrame && screenPosition == _cachedPoint) return _cachedOver;

            _cachedFrame = frame;
            _cachedPoint = screenPosition;
            _cachedOver = false;

            var panel = _runner.GetLayer(AppLayerOrder.Pages)?.Root.panel;
            if (panel == null) return false;

            var flipped = new Vector2(screenPosition.x, Screen.height - screenPosition.y);
            var panelPoint = RuntimePanelUtils.ScreenToPanel(panel, flipped);
            _cachedOver = panel.Pick(panelPoint) != null;
            return _cachedOver;
        }

        public void Block(object owner)
        {
            if (owner != null && !_blockers.Contains(owner)) _blockers.Add(owner);
        }

        public void Unblock(object owner) => _blockers.Remove(owner);
    }
}
