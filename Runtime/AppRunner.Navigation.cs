using System;
using System.Collections.Generic;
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

        /// <summary>Новая страница уже на экране, идут её <c>OnActivate</c> и <c>OnShow</c>.</summary>
        private bool _enteringPage;

        /// <summary>Переход закончен, скрывается экран загрузки.</summary>
        private bool _releasingScreen;

        /// <summary>Больше стольких переходов или операций с попапами за один кадр — продолжение в следующем.</summary>
        private const int MaxOperationsPerFrame = 16;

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
        /// видна ошибка — закрывается она; крит и экран загрузки «назад» поглощают; дальше перехватчики
        /// (<see cref="AddBackHandler"/>, модальное окно UI-набора); открыт попап — закрывается верхний; иначе поле
        /// страницы «Назад»; не настроено — решает <paramref name="fallbackToPrevPage"/>.
        /// </summary>
        public void Back(bool fallbackToPrevPage = true)
        {
            // Перезапуск или разборка: вью и стек уже не живут — запрос молча отбрасывается.
            if (IsStopping) return;

            // Сверху вниз: скрин, модальное окно, попап, страница. «Назад» не действует на то, что закрыто сверху.
            if (HandleBackOnScreens() || HandleBackInterceptors()) return;
            BackBelowInterceptors(fallbackToPrevPage);
        }

        // Скрины и перехватчики уже спрошены: за одно нажатие — один раз.
        private void BackBelowInterceptors(bool fallbackToPrevPage)
        {
            // Попап ещё закрывается (двойное нажатие): второе нажатие — ему же, а не странице под ним.
            if (IsActiveAnyPopup() || _isChangingPopup)
            {
                CloseVisiblePopup();
                return;
            }

            if (_currentPage < 0) return;

            switch (_views.Back[_currentPage])
            {
                case PageBackAction.Previous:
                    SwitchToPrevPage();
                    return;

                case PageBackAction.ToPage when !_views.BackTarget[_currentPage].IsEmpty():
                    BackToPage(_views.BackTarget[_currentPage]);
                    return;
            }

            if (fallbackToPrevPage) SwitchToPrevPage();
        }

        // «Назад» на заданную страницу — возврат, а не новый переход: история снимается до неё, текущая страница в
        // историю не ложится. Иначе «назад» качался бы между двумя страницами.
        private void BackToPage(PageId page)
        {
            if (!IsAppReady || _isChangingPage)
            {
                SwitchToPage(page, false, true, isReturn: true);   // отказ или очередь — как у обычного перехода
                return;
            }

            var slot = SlotOf(page);
            if (slot < 0)
            {
                Debug.LogError($"Page {page} is not exist.");
                return;
            }

            NavigateTo(slot, isReturn: true).Forget(LogFault);
        }

        /// <summary>
        /// «Назад» с устройства. Отличие от кнопки в вёрстке: страница без настроенного «назад» ничего не делает, а
        /// попап решает сам (<see cref="AppPopupController.ClosesOnBack"/>) — попап-гейт бута закрыть нельзя, его
        /// ответа ждёт сервис.
        /// </summary>
        internal void BackFromDevice()
        {
            if (IsStopping) return;
            DeviceBackFrame = Time.frameCount;

            // Раскрытый список поля — выше страницы и попапа: нажатие закрывает только его.
            if (!IsCovered && CloseDropdowns()) return;
            if (HandleBackOnScreens() || HandleBackInterceptors()) return;

            // Спрашивается тот попап, который это нажатие и закроет (новый может ещё открываться).
            var slot = CloseTarget();
            if (slot >= 0)
            {
                var closes = _controllers[slot] is AppPopupController popup ? popup.ClosesOnBack : IsAppReady;
                if (!closes) return;
            }

            BackBelowInterceptors(fallbackToPrevPage: false);
        }

        /// <summary>
        /// Кадр последнего «назад» с устройства. То же нажатие Esc или B движок в конце кадра присылает ещё и событием отмены
        /// элементу с фокусом: окно, открытое этим «назад», второй раз его принять не должно.
        /// </summary>
        internal int DeviceBackFrame { get; private set; } = -10;

        // ------------------------------------------------------------------ кто забирает «назад» раньше попапов

        private readonly List<Func<bool>> _backHandlers = new();

        /// <summary>
        /// Перехватчик «назад» — для модального окна поверх попапов и страниц: вернул <c>true</c> — нажатие его.
        /// Спрашиваются от последнего добавленного. Снимается <see cref="RemoveBackHandler"/> или разборкой раннера.
        /// </summary>
        public void AddBackHandler(Func<bool> handler)
        {
            if (handler != null && !_backHandlers.Contains(handler)) _backHandlers.Add(handler);
        }

        public void RemoveBackHandler(Func<bool> handler) => _backHandlers.Remove(handler);

        private bool HandleBackInterceptors()
        {
            // Модальное окно выше всех: перехватчик, добавленный страницей позже, — под ним.
            if (_modal != null && _modalBack != null)
            {
                try
                {
                    if (_modalBack()) return true;
                }
                catch (Exception e) { Debug.LogException(e); }
            }

            for (var i = _backHandlers.Count - 1; i >= 0; i--)
            {
                if (i >= _backHandlers.Count) continue;
                try
                {
                    if (_backHandlers[i]()) return true;
                }
                catch (Exception e) { Debug.LogException(e); }
            }

            return false;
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
                var stuck = TryReleaseStuckEnter();
                if (ignoreIfBusy && !PageSettled && !stuck)
                {
                    Debug.LogWarning($"Back to {pageId} ignored: navigation in progress.");
                    return;
                }

                SetPending(-1, withScreen, isBack: true);
                ReleaseStuckEnter();
                return;
            }

            NavigateTo(slot, withScreen, isBack: true).Forget(LogFault);
        }

        /// <summary>Переход на страницу.</summary>
        /// <param name="page">Целевая страница.</param>
        /// <param name="withScreen">Показывать ли экран загрузки на время перехода.</param>
        /// <param name="ignoreIfBusy"><c>true</c> — при идущей навигации запрос отбрасывается, иначе откладывается и проигрывается каскадом.</param>
        public void SwitchToPage(PageId page, bool withScreen = false, bool ignoreIfBusy = true) =>
            SwitchToPage(page, withScreen, ignoreIfBusy, isReturn: false);

        // Новая страница уже открыта, идёт только хвост перехода (события, затухание экрана): запрос не теряется.
        private bool PageSettled => _releasingScreen || _announcing;

        private void SwitchToPage(PageId page, bool withScreen, bool ignoreIfBusy, bool isReturn)
        {
            if (IsStopping) return;
            // Навигация по страницам — только после Ready: до этого страницами распоряжается бут-машина. Исключение —
            // отложенный запрос из самой стартовой страницы («нужен логин»): его проиграет каскад стартовой навигации.
            if (!IsAppReady && !(_isChangingPage && (!ignoreIfBusy || PageSettled || TryReleaseStuckEnter())))
            {
                Debug.LogWarning($"SwitchToPage {page} до готовности App проигнорирован. Используйте OnAppReady, а из OnActivate и OnShow стартовой страницы — ignoreIfBusy: false.");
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
                // Просят страницу, которая как раз входит (второе нажатие, повтор события): её загрузку это не обрывает.
                // Заново она входит, только если пользователь выбрал это на крите.
                if (_enteringPage && !PageSettled && slot == _currentPage && !_yielding)
                {
                    _hasPendingPage = false;
                    return;
                }

                var stuck = TryReleaseStuckEnter();
                if (ignoreIfBusy && !PageSettled && !stuck)
                {
                    Debug.LogWarning($"Page switch to {page} ignored: navigation in progress.");
                    return;
                }

                SetPending(slot, withScreen, isBack: false, isReturn);
                ReleaseStuckEnter();
                return;
            }

            NavigateTo(slot, withScreen, isReturn: isReturn).Forget(LogFault);
        }

        /// <summary>Переход на страницу по умолчанию.</summary>
        public void SwitchToDefaultPage(bool withScreen = false, bool ignoreIfBusy = true) =>
            SwitchToPage(_views != null ? _views.PageAt(_defaultPage) : PageId.None, withScreen, ignoreIfBusy);

        private void SetPending(int slot, bool withScreen, bool isBack, bool isReturn = false)
        {
            // Страница уже открыта, а просят её же: поднимать экран снова незачем. Прежний отложенный запрос отменён —
            // выигрывает последний.
            if (PageSettled && !isBack && slot == _currentPage)
            {
                _hasPendingPage = false;
                return;
            }

            // Эта цель в том же переходе уже не собралась. Страница, которая с каждым входом отправляет на неё, крутила бы
            // переход вечно.
            if (slot >= 0 && slot == _missedPage)
            {
                Debug.LogError($"[AppCore] Переход на страницу \"{_views.Ids[slot]}\" отброшен: она только что не открылась.", this);
                return;
            }

            _pendingReenter = _yielding && _enteringPage && !isBack && slot == _currentPage;
            _pendingIsReturn = isReturn;

            _pendingPage = slot;
            _pendingWithScreen = withScreen;
            _pendingIsBack = isBack;
            _hasPendingPage = true;

            // Новый запрос со скрином, а экран ещё не поднят — поднимаем немедленно.
            // Но не поверх страницы, которая уже открыта и входит на виду: её OnShow может ждать пользователя, и экран
            // закрыл бы от него ответ. Там экран поднимет сам переход, когда до него дойдёт очередь. То же с вопросом, который
            // задала уходящая страница.
            if (!withScreen) return;
            _ownsScreen = true;
            if (!IsScreenCovering && !_enteringPage && _popupCount == 0 && _modal == null)
                ShowScreen().Forget(LogFault);
        }

        private bool TryTakePending(out int slot, out bool withScreen, out bool isBack, out bool isReturn)
        {
            slot = -1;
            withScreen = false;
            isBack = false;
            isReturn = false;

            if (!_hasPendingPage) return false;

            var next = _pendingPage;
            var nextScreen = _pendingWithScreen;
            var nextIsBack = _pendingIsBack;
            var nextIsReturn = _pendingIsReturn;
            var reenter = _pendingReenter;

            _pendingPage = -1;
            _pendingWithScreen = false;
            _pendingIsBack = false;
            _pendingIsReturn = false;
            _pendingReenter = false;
            _hasPendingPage = false;

            // Возврат: цель — вершина истории на текущий момент.
            if (nextIsBack)
            {
                next = -1;
                if (_pageHistory.TryPeek(out var backId)) next = SlotOf(backId);
            }

            if (next < 0 || (next == _currentPage && !reenter)) return false;

            slot = next;
            withScreen = nextScreen;
            isBack = nextIsBack;
            isReturn = nextIsReturn;
            return true;
        }

        private bool CanMountPage(int slot) => _mounted[slot] || _views.Trees[slot] != null;

        /// <summary>
        /// Асинхронный переход. Отложенный запрос, пришедший во время перехода, подхватывается каскадом без скрытия
        /// экрана загрузки между итерациями; экран скрывается, когда отложенных запросов больше нет.
        /// </summary>
        /// <remarks>
        /// Переход доводится до конца при любом поведении контроллеров: упавший, отменённый или зависший колбэк —
        /// запись в лог (<see cref="RunHook"/>), уход и вход от него не зависят. Останавливает переход только конец
        /// сессии — уничтожение раннера или перезапуск.
        /// </remarks>
        private async UniTask NavigateTo(int slot, bool withScreen = false, bool isBack = false, bool isReturn = false)
        {
            if (_isChangingPage)
            {
                Debug.LogWarning($"Page switch to {_views.Ids[slot]} ignored: navigation in progress.");
                return;
            }

            if (slot == _currentPage) return;

            _isChangingPage = true;
            _coverDropped = false;
            _ownsScreen = false;
            _missedPage = -1;
            try
            {
                var target = slot;
                var useScreen = withScreen;
                var back = isBack;

                var frame = Time.frameCount;
                var sameFrame = 0;

                while (true)
                {
                    // Страницы, которые из OnShow отправляют друг на друга, не должны подвесить кадр.
                    if (Time.frameCount != frame)
                    {
                        frame = Time.frameCount;
                        sameFrame = 0;
                    }
                    else if (++sameFrame > MaxOperationsPerFrame)
                    {
                        await UniTask.NextFrame(_lifetimeToken);
                    }

                    _enterFault = null;
                    _targetMissed = false;
                    _interrupted = false;
                    _ownsScreen |= useScreen;

                    try
                    {
                        await ChangePage(target, useScreen, back, isReturn);
                    }
                    catch (Exception e) when (!_lifetimeToken.IsCancellationRequested)
                    {
                        // Последний рубеж: колбэки и монтирование изолированы ниже, сюда попадает только сбой самого раннера.
                        Debug.LogException(e);
                        _enterFault ??= e;
                        RevealCurrentPage();
                    }

                    _enteringPage = false;
                    _announcing = false;
                    ThrowIfDestroyed();

                    // Удержание экрана снимается вместе с упавшей, не собравшейся или прерванной страницей: его подняла она сама
                    // или тот, кто на неё уходил (RaiseCover → SwitchToPage), а отпустить должна была она.
                    var raisedBefore = _holdNumber == _holdAtEnter;   // не самой страницей: своё она снимет сама, её вход ещё идёт
                    if (_isForceScreen && (_enterFault != null || _targetMissed || (_interrupted && raisedBefore))) DropForceScreen();

                    if (TryTakePending(out var nextPage, out var nextWithScreen, out var nextIsBack, out var nextIsReturn))
                    {
                        target = nextPage;
                        useScreen = nextWithScreen;
                        back = nextIsBack;
                        isReturn = nextIsReturn;
                        continue;
                    }

                    // Новая страница уже открыта, догорает только экран: запрос отсюда не отбрасывается. Скрытие могли
                    // перебить новым показом, у которого другого владельца нет, — выходим, только когда экран снят или отдан
                    // удержанию.
                    var cascade = false;
                    while (!cascade && IsScreenVisible)
                    {
                        _releasingScreen = true;
                        await ReleaseTransitionScreen();
                        _releasingScreen = false;
                        ThrowIfDestroyed();

                        cascade = TryTakePending(out target, out useScreen, out back, out isReturn);
                        if (_isForceScreen) break;
                        if (!cascade && IsScreenVisible) await UniTask.NextFrame(_lifetimeToken);
                    }

                    if (cascade || TryTakePending(out target, out useScreen, out back, out isReturn)) continue;
                    break;
                }
            }
            finally
            {
                _isChangingPage = false;
                _enteringPage = false;
                _releasingScreen = false;
                _hasPendingPage = false;
                _pendingReenter = false;
                _announcing = false;
                _yielding = false;
                _ownsScreen = false;
                _coverDropped = false;
            }
        }

        // Цель перехода не открылась (нет вёрстки, не собралась): снять удержание, поднятое ради неё, больше некому.
        private bool _targetMissed;
        private int _missedPage = -1;

        private int _holdAtEnter;

        // Идут события о смене страницы.
        private bool _announcing;

        private bool _pendingIsReturn;
        private bool _pendingReenter;   // текущая страница входит заново

        // Экран просил сам переход (или отложенный запрос) — чужое снятие удержания его не касается.
        private bool _ownsScreen;

        // Удержание сняли, пока прежняя страница уходила: экран снимется, как только новая окажется на месте.
        private bool _coverDropped;

        /// <summary>Одна смена страницы. Не удалось собрать новую — остаёмся на прежней, и она снова на экране.</summary>
        private async UniTask ChangePage(int target, bool useScreen, bool back, bool isReturn)
        {
            _transitionAbandoned = false;
            _leaveTimedOut = false;

            // Страница без вёрстки не откроется: проверяем ДО ухода с текущей.
            if (!CanMountPage(target))
            {
                _targetMissed = true;
                _missedPage = target;
                Debug.LogError($"[AppCore] Переход на страницу \"{_views.Ids[target]}\" отменён: у неё не задана вёрстка.", this);
                return;
            }

            if (_popupCount > 0 || _isChangingPopup)
            {
                await CloseAllPopups();
                ThrowIfDestroyed();
            }

            if (target == _currentPage)
            {
                await ReenterPage(target, useScreen);
                return;
            }

            var leaving = _currentPage;
            if (leaving >= 0)
            {
                await RunHook(leaving, ViewHook.Hide);
                ThrowIfDestroyed();

                // Экран поднимаем, только если он ещё не виден. Сколько он держится, решает сам экран
                // (минимум показа из реестра), а не фиксированная пауза перехода.
                if (useScreen) await CoverForChange();

                await RunHook(leaving, ViewHook.Deactivate);
                ThrowIfDestroyed();

                // Попапы, открытые за время ухода со страницы, новой странице не принадлежат. Закрываются, пока
                // прежняя страница ещё на экране: между ней и новой ожиданий быть не должно.
                if (_popupCount > 0 || _isChangingPopup)
                {
                    await CloseAllPopups();
                    ThrowIfDestroyed();
                }

                SetPageShown(leaving, false);
            }

            // Отсюда и до показа новой страницы — синхронно: пустого экрана пользователь не видит.
            _enteringPage = true;
            _currentPage = target;
            _holdAtEnter = _holdNumber;

            if (!TryMountPage(target))
            {
                _targetMissed = true;
                _missedPage = target;
                Debug.LogError($"[AppCore] Страница \"{_views.Ids[target]}\" не собралась — переход отменён.", this);
                _currentPage = leaving;   // _enteringPage остаётся: прежняя страница входит заново и вправе снять экран
                if (leaving < 0) return;

                SetPageShown(leaving, true);
                await RunHook(leaving, ViewHook.Activate);
                ThrowIfDestroyed();
                await RunHook(leaving, ViewHook.Show);
                ThrowIfDestroyed();
                return;
            }

            // Переход состоялся — только теперь трогаем историю.
            var prevPage = leaving >= 0 ? _views.PageAt(leaving) : PageId.None;
            if (isReturn) _pageHistory.CommitReturn(_views.PageAt(target));
            else _pageHistory.Commit(prevPage, _views.PageAt(target), back);

            SetPageShown(target, true);

            // Удержание сняли раньше, чем страница открылась, а своего экрана у перехода нет: она может ждать ответа
            // пользователя, и под экраном его было бы не дать.
            if (_coverDropped && !_isForceScreen && !_ownsScreen && IsScreenVisible) HideScreen().Forget(LogFault);
            _coverDropped = false;

            // Курсор освобождается сразу, а не после входа: зависший OnShow не должен оставить меню без мыши.
            // Захват — после входа, вместе с OnPageChanged.
            if (GetCursorMode(_views.PageAt(target)) == PageCursorMode.Unlock) SetCursor(CursorLockMode.None, true);

            await RunHook(target, ViewHook.Activate);
            ThrowIfDestroyed();
            await RunHook(target, ViewHook.Show);
            ThrowIfDestroyed();

            // Страница текущая и видна — подписчики (курсор, звук, аналитика) узнают об этом, даже если вход упал.
            var args = (prevPage, _views.PageAt(target));
            _announcing = true;
            _pageChanged.Invoke(args);
            _pagePostChanged.Invoke(args);
        }

        private async UniTask CoverForChange()
        {
            if (_loading == null) return;
            if (!IsScreenCovering) await ShowScreen();
            await _loading.WaitShown();   // показ мог поднимать и другой владелец — дождаться, пока экран закроет кадр
            ThrowIfDestroyed();
        }

        /// <summary>
        /// Страница входит заново: на крите поверх зависшей загрузки пользователь выбрал «повторить», а проект позвал ту же
        /// страницу. Она на месте — уходить не с чего и в историю класть нечего.
        /// </summary>
        private async UniTask ReenterPage(int slot, bool useScreen)
        {
            if (useScreen) await CoverForChange();
            _enteringPage = true;
            await RunHook(slot, ViewHook.Activate);
            ThrowIfDestroyed();
            await RunHook(slot, ViewHook.Show);
            ThrowIfDestroyed();
        }

        private bool TryMountPage(int slot)
        {
            MountPage(slot);
            return _roots[slot] != null;
        }

        private void SetPageShown(int slot, bool shown)
        {
            var root = _roots[slot];
            if (!shown) CloseDropdowns();
            if (shown && root != null) root.style.display = DisplayStyle.Flex;
            SetVisible(slot, shown);
            if (!shown && root != null) root.style.display = DisplayStyle.None;
        }

        /// <summary>После неожиданного сбоя текущая страница обязана быть на экране: пустой экран — это тупик.</summary>
        private void RevealCurrentPage()
        {
            if (_currentPage < 0 || _roots[_currentPage] == null) return;
            try { SetPageShown(_currentPage, true); }
            catch (Exception e) { Debug.LogException(e); }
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
