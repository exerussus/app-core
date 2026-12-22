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
    /// Навигация по страницам: переходы, история «назад» и отложенные запросы.
    /// </summary>
    public partial class AppRunner
    {
        /// <summary>Текущая страница (слот); -1 — до первого перехода.</summary>
        private int _currentPage = -1;

        /// <summary>Страница по умолчанию (слот).</summary>
        private int _defaultPage;

        /// <summary>Отложенный запрос: страница (слот), флаг экрана, «назад». Выигрывает последний.</summary>
        private int _pendingPage = -1;
        private bool _pendingWithScreen;
        private bool _pendingIsBack;
        private bool _hasPendingPage;

        private bool _isChangingPage;

        /// <summary>История для «назад». Возврат снимает запись, а не кладёт текущую страницу.</summary>
        private readonly PageHistory _pageHistory = new(8);

        private readonly ListenerList<PageId, VisualElement> _pageMounted = new();
        private readonly ListenerList<(PageId prev, PageId current)> _pageChanged = new();
        private readonly ListenerList<(PageId prev, PageId current)> _pagePostChanged = new();

        /// <summary>Текущая страница. <see cref="PageId.None"/> до стартовой навигации.</summary>
        public PageId CurrentPage => _currentPage >= 0 ? _views.PageAt(_currentPage) : PageId.None;

        /// <summary>Идёт переход между страницами: <see cref="CurrentPage"/> ещё старая, её вёрстка уже снята.</summary>
        public bool IsChangingPage => _isChangingPage;

        /// <summary>Один раз при первом монтировании страницы: её id и корень.</summary>
        public event Action<PageId, VisualElement> OnPageMounted
        {
            add => _pageMounted.Add(value);
            remove => _pageMounted.Remove(value);
        }

        /// <summary>После завершения перехода на новую страницу. Главный поток; упавший подписчик не мешает остальным.</summary>
        public event Action<(PageId prev, PageId current)> OnPageChanged
        {
            add => _pageChanged.Add(value);
            remove => _pageChanged.Remove(value);
        }

        /// <summary>Сразу после <see cref="OnPageChanged"/> в том же кадре: «сначала базовые подписчики, затем пост-обработчики».</summary>
        public event Action<(PageId prev, PageId current)> OnPagePostChanged
        {
            add => _pagePostChanged.Add(value);
            remove => _pagePostChanged.Remove(value);
        }

        /// <summary>Назначает страницу по умолчанию — открываемую при старте и через <see cref="SwitchToDefaultPage"/>.</summary>
        public void SetDefaultPage(PageId page)
        {
            var slot = SlotOf(page);
            if (slot < 0)
            {
                Debug.LogError($"Page {page} is not exist");
                return;
            }

            _defaultPage = slot;
        }

        /// <summary>Является ли страница текущей.</summary>
        public bool IsActive(PageId page) => _currentPage >= 0 && _currentPage == SlotOf(page);

        /// <summary>Является ли текущая страница страницей по умолчанию.</summary>
        public bool IsActiveDefault() => _currentPage >= 0 && _currentPage == _defaultPage;

        /// <summary>
        /// Единая семантика «назад» для кнопки в вёрстке (<c>.to-back-page__navigation</c>) и аппаратной кнопки:
        /// открыт попап — закрывается верхний; иначе поле страницы «Назад»; не настроено — решает
        /// <paramref name="fallbackToPrevPage"/>.
        /// </summary>
        public void Back(bool fallbackToPrevPage = true)
        {
            // Перезапуск или разборка: вью и стек уже не живут — запрос молча отбрасывается.
            if (IsStopping) return;
            if (IsActiveAnyPopup())
            {
                CloseActivePopup();
                return;
            }

            if (_currentPage < 0) return;

            switch (_views.Back[_currentPage])
            {
                case PageBackAction.Previous:
                    SwitchToPrevPage();
                    return;

                case PageBackAction.ToPage when !_views.BackTarget[_currentPage].IsEmpty():
                    SwitchToPage(_views.BackTarget[_currentPage]);
                    return;
            }

            if (fallbackToPrevPage) SwitchToPrevPage();
        }

        /// <summary>
        /// Возврат на предыдущую страницу из истории. Возврат снимает запись и не кладёт текущую страницу:
        /// A→B→C, «назад», «назад» приводит на A. Запись снимается, только когда переход реально начался.
        /// </summary>
        /// <param name="withScreen">Показывать ли экран загрузки на время перехода.</param>
        /// <param name="ignoreIfBusy"><c>true</c> — при идущей навигации запрос отбрасывается, иначе откладывается.</param>
        public void SwitchToPrevPage(bool withScreen = false, bool ignoreIfBusy = true)
        {
            if (IsStopping) return;
            if (!IsAppReady)
            {
                Debug.LogWarning("SwitchToPrevPage до готовности App проигнорирован.");
                return;
            }

            if (!_pageHistory.TryPeek(out var pageId)) return;

            var slot = SlotOf(pageId);
            if (slot < 0)
            {
                Debug.LogError($"Page {pageId} is not exist.");
                return;
            }

            if (_isChangingPage)
            {
                if (ignoreIfBusy)
                {
                    Debug.LogWarning($"Back to {pageId} ignored: navigation in progress.");
                    return;
                }

                SetPending(-1, withScreen, isBack: true);
                return;
            }

            NavigateTo(slot, withScreen, isBack: true).Forget(LogFault);
        }

        /// <summary>Переход на страницу.</summary>
        /// <param name="page">Целевая страница.</param>
        /// <param name="withScreen">Показывать ли экран загрузки на время перехода.</param>
        /// <param name="ignoreIfBusy"><c>true</c> — при идущей навигации запрос отбрасывается, иначе откладывается и проигрывается каскадом.</param>
        public void SwitchToPage(PageId page, bool withScreen = false, bool ignoreIfBusy = true)
        {
            if (IsStopping) return;
            // Навигация по страницам — только после Ready: до этого страницами распоряжается бут-машина.
            if (!IsAppReady)
            {
                Debug.LogWarning($"SwitchToPage {page} до готовности App проигнорирован. Используйте OnAppReady / WaitUntilReadyAsync.");
                return;
            }

            var slot = SlotOf(page);
            if (slot < 0)
            {
                Debug.LogError($"Page {page} is not exist.");
                return;
            }

            if (_isChangingPage)
            {
                if (ignoreIfBusy)
                {
                    Debug.LogWarning($"Page switch to {page} ignored: navigation in progress.");
                    return;
                }

                SetPending(slot, withScreen, isBack: false);
                return;
            }

            NavigateTo(slot, withScreen).Forget(LogFault);
        }

        /// <summary>Переход на страницу по умолчанию.</summary>
        public void SwitchToDefaultPage(bool withScreen = false, bool ignoreIfBusy = true) =>
            SwitchToPage(_views != null ? _views.PageAt(_defaultPage) : PageId.None, withScreen, ignoreIfBusy);

        private void SetPending(int slot, bool withScreen, bool isBack)
        {
            _pendingPage = slot;
            _pendingWithScreen = withScreen;
            _pendingIsBack = isBack;
            _hasPendingPage = true;

            // Новый запрос со скрином, а экран ещё не поднят — поднимаем немедленно.
            if (withScreen && !IsScreenCovering)
                ShowScreen().Forget(LogFault);
        }

        private bool TryTakePending(out int slot, out bool withScreen, out bool isBack)
        {
            slot = -1;
            withScreen = false;
            isBack = false;

            if (!_hasPendingPage) return false;

            var next = _pendingPage;
            var nextScreen = _pendingWithScreen;
            var nextIsBack = _pendingIsBack;

            _pendingPage = -1;
            _pendingWithScreen = false;
            _pendingIsBack = false;
            _hasPendingPage = false;

            // Возврат: цель — вершина истории на текущий момент.
            if (nextIsBack)
            {
                next = -1;
                if (_pageHistory.TryPeek(out var backId)) next = SlotOf(backId);
            }

            if (next < 0 || next == _currentPage) return false;

            slot = next;
            withScreen = nextScreen;
            isBack = nextIsBack;
            return true;
        }

        private bool CanMountPage(int slot) => _mounted[slot] || _views.Trees[slot] != null;

        /// <summary>
        /// Асинхронный переход. Отложенный запрос, пришедший во время перехода, подхватывается каскадом без скрытия
        /// экрана загрузки между итерациями; экран скрывается, когда отложенных запросов больше нет.
        /// </summary>
        private async UniTask NavigateTo(int slot, bool withScreen = false, bool isBack = false)
        {
            if (_isChangingPage)
            {
                Debug.LogWarning($"Page switch to {_views.Ids[slot]} ignored: navigation in progress.");
                return;
            }

            if (slot == _currentPage) return;

            _isChangingPage = true;
            try
            {
                var target = slot;
                var useScreen = withScreen;
                var back = isBack;

                while (true)
                {
                    // Страница без вёрстки не откроется: проверяем ДО ухода с текущей.
                    if (!CanMountPage(target))
                    {
                        Debug.LogError($"[AppCore] Переход на страницу \"{_views.Ids[target]}\" отменён: у неё не задана вёрстка.", this);

                        if (TryTakePending(out var skip, out var skipScreen, out var skipBack))
                        {
                            target = skip;
                            useScreen = skipScreen;
                            back = skipBack;
                            continue;
                        }

                        break;
                    }

                    if (_popupCount > 0 || _isChangingPopup) await CloseAllPopups();

                    if (_currentPage >= 0)
                    {
                        var leaving = _currentPage;
                        var leavingController = _controllers[leaving] as AppPageController;

                        if (leavingController != null)
                        {
                            await leavingController.OnHide();
                            ThrowIfDestroyed();
                        }

                        // Экран поднимаем, только если он ещё не виден. Сколько он держится, решает сам экран
                        // (минимум показа из реестра), а не фиксированная пауза перехода.
                        if (_loading != null && useScreen && !IsScreenCovering)
                            await ShowScreen();

                        if (leavingController != null)
                        {
                            await leavingController.OnDeactivate();
                            ThrowIfDestroyed();
                        }

                        SetVisible(leaving, false);
                        if (_roots[leaving] != null) _roots[leaving].style.display = DisplayStyle.None;
                    }

                    var prevPage = _currentPage >= 0 ? _views.PageAt(_currentPage) : PageId.None;

                    // Переход реально начался — только теперь трогаем историю.
                    _pageHistory.Commit(prevPage, _views.PageAt(target), back);

                    // Попапы, открытые за время ухода со страницы, новой странице не принадлежат.
                    if (_popupCount > 0 || _isChangingPopup) await CloseAllPopups();

                    _currentPage = target;
                    MountPage(target);

                    var root = _roots[target];
                    if (root == null)
                        throw new InvalidOperationException($"[AppCore] Страница \"{_views.Ids[target]}\" не смонтирована: нет вёрстки.");

                    root.style.display = DisplayStyle.Flex;
                    SetVisible(target, true);

                    var controller = _controllers[target] as AppPageController;
                    if (controller != null)
                    {
                        await controller.OnActivate();
                        ThrowIfDestroyed();
                        await controller.OnShow();
                        ThrowIfDestroyed();
                    }

                    var args = (prevPage, _views.PageAt(target));
                    _pageChanged.Invoke(args);
                    _pagePostChanged.Invoke(args);

                    if (TryTakePending(out var nextPage, out var nextWithScreen, out var nextIsBack))
                    {
                        target = nextPage;
                        useScreen = nextWithScreen;
                        back = nextIsBack;
                        continue;
                    }

                    if (IsScreenVisible) await ReleaseTransitionScreen();

                    // Во время скрытия мог прилететь новый отложенный запрос.
                    if (TryTakePending(out nextPage, out nextWithScreen, out nextIsBack))
                    {
                        target = nextPage;
                        useScreen = nextWithScreen;
                        back = nextIsBack;
                        continue;
                    }

                    break;
                }
            }
            finally
            {
                _isChangingPage = false;
                if (!_lifetimeToken.IsCancellationRequested && IsScreenVisible)
                    await ReleaseTransitionScreen();
            }
        }

        /// <summary>
        /// Переход закончился: экран снимается, а если включено удержание (<see cref="SetForceScreen"/>) — переходит к
        /// нему, и снимет его уже выключение удержания. Иначе удержание, включённое посреди перехода, решило бы, что
        /// экран держит переход, а переход — что удержание, и экран не снял бы никто.
        /// </summary>
        private UniTask ReleaseTransitionScreen()
        {
            if (!_isForceScreen) return HideScreen();
            _forceRaised = true;
            return UniTask.CompletedTask;
        }
    }
}
