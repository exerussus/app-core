using System;
using System.Collections.Generic;
using System.Threading;
using Cysharp.Threading.Tasks;
using UnityEngine;
using UnityEngine.UIElements;
using Exerussus.AppCore.Boot;
using Exerussus.AppCore.Navigation;
using Exerussus.AppCore.Views;

namespace Exerussus.AppCore
{
    /// <summary>
    /// Вызов колбэков контроллеров вью: ошибка — в лог, зависший отпускается по сроку. Колбэк проекта не вправе
    /// оставить навигацию и попапы «занятыми» навсегда или оборвать операцию посередине.
    /// </summary>
    /// <remarks>
    /// Завершившийся сразу колбэк ничего не стоит: ни машины состояний, ни ожидания. Время считается кадрами
    /// (<see cref="Update"/>), шаг кадра ограничен: сон приложения в фоне и подвисание кадра в срок не входят.
    /// </remarks>
    public partial class AppRunner
    {
        private enum ViewHook : byte { Activate, Show, Hide, Deactivate, Focus, Unfocus }

        /// <summary>Больше этого один кадр в срок не вносит: фон и подвисание — не вина колбэка.</summary>
        internal const float MaxWatchStep = 0.1f;

        /// <summary>Сколько ещё ждать колбэк, если его вью уже просят закрыть: анимация успеет, зависший — нет.</summary>
        private const float HurryGraceSeconds = 2f;

        [Tooltip("Сколько секунд ждать колбэк ухода страницы, колбэки попапа и анимацию экрана загрузки. Дольше — ошибка в лог, " +
                 "операция идёт дальше без него. 0 — ждать без срока (зависший колбэк запрёт навигацию).")]
        [SerializeField, Min(0f)] private float hookTimeoutSeconds = 15f;

        [Tooltip("Сколько секунд ждать под экраном загрузки OnActivate и OnShow открываемой страницы без движения (SetLoadingProgress " +
                 "начинает счёт заново). Дольше — поверх загрузки встаёт критический скрин с «Перезапустить»; загрузка не прерывается, " +
                 "и если она закончится, скрин уйдёт сам. 0 — без срока.")]
        [SerializeField, Min(0f)] private float enterTimeoutSeconds = 120f;

        /// <summary>Ожидание одного колбэка, который не завершился сразу.</summary>
        private sealed class HookWait
        {
            public int Slot;
            public ViewHook Hook;
            public float Elapsed;
            public float Age;                     // то же, но не стоит под попапом и критом: «страницу просят уйти»
            public float Covered;                 // из них — под экраном загрузки: пользователь видит только его
            public float Limit;
            public bool Entering;
            public bool Warned;
            public bool Offered;                  // пользователю предложен перезапуск
            public float AskedAt = float.NegativeInfinity;   // Age, когда на виду последний раз был вопрос пользователю
            public int Hold;                      // удержание экрана на момент вызова: своё колбэк поднимает уже после него
            public int HoldAtRelease;   // номер удержания, когда колбэк перестали ждать
            public bool Released;                 // ждать перестали: по сроку или по просьбе
            public volatile bool DoneOffThread;   // завершился на чужом потоке — ожидающего будит Update
            public bool Result;
            public UniTaskCompletionSource<bool> Source;
        }

        private readonly List<HookWait> _hooks = new(4);

        // Ошибка входа последней открываемой страницы. Бут по ней решает, готово приложение или сбой.
        private Exception _enterFault;

        /// <summary>Срок входа страницы. Стартовая навигация — последний шаг бута: срок шага действует и на неё.</summary>
        private float EnterLimit => !IsAppReady && stepTimeoutSeconds > 0f ? stepTimeoutSeconds : enterTimeoutSeconds;

        /// <summary>Срок колбэков скринов: экран загрузки ждёт свой контроллер столько же.</summary>
        internal float HookTimeout => hookTimeoutSeconds;

        // Идёт синхронная часть входа страницы: WaitUntilReadyAsync отсюда ждал бы сам себя.
        private bool _insideEnterHook;

        // Идёт синхронная часть колбэка этого попапа; -1 — нет.
        private int _insidePopupHook = -1;

        // Колбэк ухода не уложился в срок: остальным колбэкам того же ухода (попапы, страница) остаётся короткий. Иначе
        // общая причина (снятые твины, оборванная сеть) держала бы переход по полному сроку на каждый.
        private bool _leaveTimedOut;

        private UniTask CallHook(int slot, ViewHook hook)
        {
            switch (_controllers[slot])
            {
                case AppPageController page:
                    switch (hook)
                    {
                        case ViewHook.Activate: return page.OnActivate();
                        case ViewHook.Show: return page.OnShow();
                        case ViewHook.Hide: return page.OnHide();
                        case ViewHook.Deactivate: return page.OnDeactivate();
                    }
                    break;

                case AppPopupController popup:
                    switch (hook)
                    {
                        case ViewHook.Activate: return popup.OnActivate();
                        case ViewHook.Show: return popup.OnShow();
                        case ViewHook.Hide: return popup.OnHide();
                        case ViewHook.Deactivate: return popup.OnDeactivate();
                        case ViewHook.Focus: return popup.OnFocus();
                        case ViewHook.Unfocus: return popup.OnUnfocus();
                    }
                    break;

                case AppFragmentController fragment:
                    switch (hook)
                    {
                        case ViewHook.Activate: return fragment.OnActivate();
                        case ViewHook.Deactivate: return fragment.OnDeactivate();
                    }
                    break;
            }

            return UniTask.CompletedTask;
        }

        /// <summary>
        /// Зовёт колбэк вью и ждёт его. Никогда не бросает: <c>false</c> — колбэк упал, отменился или завис.
        /// После ожидания вызывающий обязан проверить <see cref="ThrowIfDestroyed"/>.
        /// </summary>
        private UniTask<bool> RunHook(int slot, ViewHook hook)
        {
            if (_controllers[slot] == null) return UniTask.FromResult(true);

            var kind = _views.Kinds[slot];
            var entering = kind == ViewKind.Page && (hook == ViewHook.Activate || hook == ViewHook.Show);
            var hold = _holdNumber;
            UniTask task;
            try
            {
                var outer = _insidePopupHook;
                _insideEnterHook = entering;
                if (kind == ViewKind.Popup) _insidePopupHook = slot;
                try { task = CallHook(slot, hook); }
                finally
                {
                    _insideEnterHook = false;
                    _insidePopupHook = outer;
                }

                if (task.Status != UniTaskStatus.Pending)
                {
                    task.GetAwaiter().GetResult();   // исключение и отмена — в общий catch
                    return UniTask.FromResult(true);
                }
            }
            catch (Exception e)
            {
                ReportHookFault(slot, hook, e, entering, hold);
                return UniTask.FromResult(false);
            }

            // Фрагмент ждёт только тот, кто его показал: навигацию он не держит, срок — лишь на скрытие.
            var limitless = hook == ViewHook.Activate && kind == ViewKind.Fragment;
            var wait = new HookWait
            {
                Slot = slot,
                Hook = hook,
                Entering = entering,
                Limit = limitless ? 0f : entering ? EnterLimit : hookTimeoutSeconds,
                Hold = hold,
                Source = new UniTaskCompletionSource<bool>(),
            };

            // Переход уже прерван: следующий колбэк зовётся, но ждать его незачем — он держал бы переход снова.
            if (kind == ViewKind.Page && _transitionAbandoned)
            {
                wait.Released = true;
                wait.HoldAtRelease = _holdNumber;
                WatchHook(wait, task).Forget();
                return UniTask.FromResult(false);
            }

            // Операцию с попапом уже поторопили: срок общий на все её оставшиеся колбэки.
            if (kind == ViewKind.Popup && _popupHurry >= 0f) wait.Limit = Mathf.Max(_popupHurry, 0.01f);
            else if (_leaveTimedOut && !entering && kind == ViewKind.Page) wait.Limit = Mathf.Min(wait.Limit, HurryGraceSeconds);

            _hooks.Add(wait);
            WatchHook(wait, task).Forget();
            return wait.Source.Task;
        }

        private async UniTaskVoid WatchHook(HookWait wait, UniTask task)
        {
            var ok = true;
            try { await task; }
            catch (Exception e)
            {
                ok = false;

                // Колбэк мог упасть на чужом потоке, а разбор сбоя трогает экран загрузки и вью.
                if (Thread.CurrentThread.ManagedThreadId != _mainThreadId) await UniTask.SwitchToMainThread();
                ReportHookFault(wait.Slot, wait.Hook, e, wait.Entering && !wait.Released, wait.Hold, wait.Released ? wait.HoldAtRelease : int.MaxValue);
            }

            wait.Result = ok;

            // Колбэк закончился на чужом потоке: продолжение навигации обязано идти на главном.
            if (Thread.CurrentThread.ManagedThreadId != _mainThreadId)
            {
                wait.DoneOffThread = true;
                return;
            }

            ReleaseHook(wait, ok);
        }

        private void ReleaseHook(HookWait wait, bool ok)
        {
            if (wait.Released) return;
            wait.Released = true;
            wait.HoldAtRelease = _holdNumber;
            _hooks.Remove(wait);

            // Загрузка всё-таки закончилась (или прервана): предложение перезапуска больше не нужно.
            if (ReferenceEquals(_offer, wait))
            {
                _offer = null;
                if (!IsStopping) HideCriticalNow();
            }

            wait.Source.TrySetResult(ok);
        }

        /// <summary>Кадр: срок ожидаемых колбэков. Без ожидающих — одна проверка.</summary>
        private void TickHooks(float unscaledDeltaTime)
        {
            if (_hooks.Count == 0) return;
            var step = Mathf.Min(unscaledDeltaTime, MaxWatchStep);
            if (_popupHurry > 0f) _popupHurry = Mathf.Max(0f, _popupHurry - step);

            for (var i = _hooks.Count - 1; i >= 0; i--)
            {
                // Продолжение отпущенного ожидания могло убрать и соседние.
                if (i >= _hooks.Count) continue;
                var wait = _hooks[i];

                if (wait.DoneOffThread)
                {
                    ReleaseHook(wait, wait.Result);
                    continue;
                }

                var covered = IsScreenCovering;

                var kind = _views.Kinds[wait.Slot];
                wait.Age += step;

                // Просят другую страницу, а эта всё входит: дольше срока её не ждём.
                if (wait.Entering && _hasPendingPage && hookTimeoutSeconds > 0f && wait.Age >= hookTimeoutSeconds)
                {
                    AbandonHook(wait, "держит переход, а запрошена другая страница", true);
                    continue;
                }

                // Колбэк (вход, уход — «сохранить изменения?», закрытие попапа — «отменить правки?») ждёт ответа пользователя —
                // это не зависание.
                if (AwaitsUser(kind, wait.Entering))
                {
                    wait.AskedAt = wait.Age;
                    continue;
                }

                if (wait.Entering && IsCriticalVisible)
                {
                    if (!wait.Offered || ReferenceEquals(_offer, wait)) continue;   // выход у пользователя есть — срок стоит
                }
                else if (wait.Offered)
                {
                    // Предложение сняли (связь вернулась, проект показал и убрал свой крит), а загрузка всё идёт: счёт заново.
                    wait.Offered = false;
                    wait.Covered = 0f;
                }

                wait.Elapsed += step;
                if (covered) wait.Covered += step;

                if (wait.Entering && !wait.Warned && hookTimeoutSeconds > 0f && wait.Elapsed >= hookTimeoutSeconds)
                {
                    wait.Warned = true;
                    Debug.LogWarning($"[AppCore] {HookName(wait.Slot, wait.Hook)} идёт дольше {hookTimeoutSeconds:0.#}с: переход не закончен. " +
                                     "Долгая загрузка сообщает о движении через SetLoadingProgress.", this);
                }

                // Открытую на виду страницу срок не обрывает: ею уже можно пользоваться, а уход зависший вход не держит
                // (TryReleaseStuckEnter). Под экраном загрузки выхода у пользователя нет — там срок и действует.
                // Стартовая страница под сроком шага бута — исключение: приложение без неё не готово, и ждать его некому.
                var bootStep = !IsAppReady && stepTimeoutSeconds > 0f;
                if (wait.Limit <= 0f || (wait.Entering && !bootStep ? wait.Covered : wait.Elapsed) < wait.Limit) continue;

                // Долгая загрузка мира законна, и отличить её от зависшей нельзя: вход не обрывается, но у пользователя
                // появляется выход. Срок шага бута задан проектом явно — он ведёт в Failed, как у остальных шагов.
                if (wait.Entering && (IsAppReady || stepTimeoutSeconds <= 0f)) OfferRestart(wait);
                else
                {
                    if (kind == ViewKind.Popup && _popupHurry < 0f) _popupHurry = HurryGraceSeconds;   // следующим — короткий срок
                    if (kind != ViewKind.Fragment && !wait.Entering) _leaveTimedOut = true;

                    // Попап, открытый из колбэка уходящего попапа, встаёт за ним в очередь: ждать его ответа отсюда нельзя.
                    var hint = kind == ViewKind.Popup && _popupQueue.Count > 0 && _popupQueue[0].Op != PopupOp.Close
                        ? $" (в очереди за ним попап \"{_views.Ids[_popupQueue[0].Slot]}\": колбэк попапа не может ждать ответа следующего — для вопроса есть окно подтверждения)"
                        : "";
                    var late = wait.Limit < 0.1f ? "не завершился: общий срок операции вышел" : $"не завершился за {wait.Limit:0.#}с";
                    AbandonHook(wait, late + hint, wait.Entering);
                }
            }
        }

        /// <summary>
        /// Слово за пользователем: на виду вопрос, ради которого вью и ждут. Под экраном загрузки ответить нельзя — там это
        /// уже зависание.
        /// </summary>
        /// <param name="kind">Кого ждут. Попап сам себе вопрос не задаёт: ему срок останавливают только окно и скрины.</param>
        /// <param name="anyPopup">Любой попап считать вопросом. Иначе — только тот, где есть что нажать: «сохраняю…» без кнопок
        /// ответа не ждёт, и уход страницы, завис под ним, запер бы пользователя.</param>
        private bool AwaitsUser(ViewKind kind, bool anyPopup = true)
        {
            if (IsScreenCovering) return false;
            return _modal != null || IsErrorVisible || (kind == ViewKind.Page && _popupCount > 0 && (anyPopup || TopPopupHasAnswer()));
        }

        private int _answerSlot = -1;
        private float _answerCheckedAt;
        private bool _answerFound;

        // Дерево обходится раз в полсекунды: кнопку могли показать и позже.
        private bool TopPopupHasAnswer()
        {
            var slot = PeekPopup();
            if (_answerSlot == slot && Time.unscaledTime - _answerCheckedAt < 0.5f) return _answerFound;
            _answerSlot = slot;
            _answerCheckedAt = Time.unscaledTime;
            _answerFound = _actions[slot] != null || HasUsableControl(_roots[slot]);
            return _answerFound;
        }

        private static bool HasUsableControl(VisualElement element)
        {
            if (element == null || !element.enabledSelf || element.style.display == DisplayStyle.None
                || element.resolvedStyle.display == DisplayStyle.None) return false;
            if (IsControl(element)) return true;
            var children = element.hierarchy;
            for (var i = 0; i < children.childCount; i++)
                if (HasUsableControl(children[i])) return true;
            return false;
        }

        // ------------------------------------------------------------------ экран загрузки, который никто не снимает

        private float _coverStill;
        private bool _coverOffered;
        private float _lastProgress = -1f;
        private string _lastStatus;

        /// <summary>
        /// Последний рубеж против вечной загрузки. Срок есть у входа страницы, но экран держат и другие: шаг бута, удержание
        /// (<see cref="RaiseCover"/>), которое забыли снять, сорвавшийся переход. Экран закрывает кадр без движения дольше
        /// срока — пользователю предлагается перезапуск; загрузка не прерывается, и вместе с экраном уходит и предложение.
        /// </summary>
        private void TickCover(float unscaledDeltaTime)
        {
            if (!IsScreenCovering && !IsBootBlank())
            {
                _coverStill = 0f;
                WithdrawCoverOffer();
                return;
            }

            // Срок шага бута задан проектом явно — он и решает. Вход страницы считает сам (TickHooks).
            var limit = enterTimeoutSeconds;
            if (limit <= 0f || _stepExpired != null || IsCriticalVisible || IsErrorVisible) return;
            for (var i = 0; i < _hooks.Count; i++)
                if (_hooks[i].Entering) return;

            _coverStill += Mathf.Min(unscaledDeltaTime, MaxWatchStep);
            if (_coverStill < limit) return;

            _coverStill = 0f;

            // Кадр без экрана загрузки пуст не всегда: форма проекта в своём слое (EnsureLayer) ждёт пользователя.
            if (!IsScreenCovering && HasUsableControl(_root)) return;
            Debug.LogError($"[AppCore] Экран загрузки стоит дольше {limit:0.#}с без движения ({CoverHolder()}) — пользователю предложен " +
                           "перезапуск. Долгая загрузка сообщает о движении через SetLoadingProgress.", this);
            ShowCritical(Localization.LocBuiltin.Text(Localization.LocBuiltin.LoadingStuck));
            _coverOffered = true;
        }

        // Экран бута сняли под попап-гейт (или он выключен), попап закрыли, а экран не вернули: до готовности на экране ничего нет, и зависший
        // следом сервис оставил бы пустой кадр навсегда. Гейт в своей панели (без попапа) сюда не попадает: его не видно отсюда.
        private bool IsBootBlank()
        {
            if (_bootState >= BootState.Ready || _currentPage >= 0) return false;
            if (!_bootScreenLowered && _loading != null && _loading.IsMounted) return false;   // экран загрузки есть и ещё не снимался
            var asked = _popupCount > 0 || _isChangingPopup || _modal != null || IsErrorVisible;
            _gateSeen |= asked;
            return _gateSeen && !asked;
        }

        private bool _gateSeen;

        private void WithdrawCoverOffer()
        {
            if (!_coverOffered) return;
            _coverOffered = false;
            if (!IsStopping) HideCriticalNow();
        }

        private string CoverHolder()
        {
            if (_bootState < BootState.Ready)
                return $"шаг бута {_bootState}{(_bootService != null ? ", " + _bootService : "")}" +
                       (_readyAwaited ? "; ждёт готовности приложения? WaitUntilReadyAsync из шага бута ждёт сам себя, для этого есть OnAppReady" : "");
            if (_isForceScreen) return "удержание SetForceScreen или RaiseCover не снято";
            return _currentPage >= 0 ? $"страница \"{_views.Ids[_currentPage]}\"" : "переход";
        }

        // Крит, показанный самим раннером поверх затянувшейся загрузки. Уходит вместе с ней.
        private HookWait _offer;

        private void OfferRestart(HookWait wait)
        {
            if (wait.Offered || IsCriticalVisible) return;
            wait.Offered = true;
            Debug.LogError($"[AppCore] {HookName(wait.Slot, wait.Hook)} держит экран загрузки дольше {wait.Limit:0.#}с без движения — " +
                           "пользователю предложен перезапуск. Долгая загрузка сообщает о движении через SetLoadingProgress.", this);
            ShowCritical(Localization.LocBuiltin.Text(Localization.LocBuiltin.LoadingStuck));
            _offer = wait;
        }

        /// <summary>
        /// Прервать ожидание колбэков вью: идущий переход и операция с попапом доводятся до конца без них. Для выхода из
        /// зависшей загрузки кодом проекта. Сам колбэк не отменяется.
        /// </summary>
        public void InterruptTransition()
        {
            if (_isChangingPage)
            {
                _transitionAbandoned = true;   // и колбэки, до которых переход ещё не дошёл
                _interrupted = true;
            }

            if (_isChangingPopup) _popupHurry = 0f;
            for (var i = _hooks.Count - 1; i >= 0; i--)
                if (i < _hooks.Count && !_hooks[i].Released) AbandonHook(_hooks[i], "прерван", true);
        }

        /// <param name="whole">Прервана вся операция, а не один колбэк: следующих её колбэков не ждём.</param>
        private void AbandonHook(HookWait wait, string reason, bool whole)
        {
            var text = $"{HookName(wait.Slot, wait.Hook)} {reason} — операция продолжена без него.";
            Debug.LogError("[AppCore] " + text, this);
            if (wait.Entering) _enterFault ??= new TimeoutException(text);
            else ReleaseHoldOf(wait.Hold);
            if (whole && _views.Kinds[wait.Slot] == ViewKind.Page) _transitionAbandoned = true;
            ReleaseHook(wait, false);
        }

        /// <summary>Вью попапов просят закрыть: колбэкам, которых ещё ждут, остаётся короткий срок.</summary>
        private void HurryPopupHooks()
        {
            if (_popupHurry < 0f) _popupHurry = HurryGraceSeconds;
            for (var i = 0; i < _hooks.Count; i++)
            {
                var wait = _hooks[i];
                if (_views.Kinds[wait.Slot] != ViewKind.Popup) continue;
                var limit = Mathf.Max(wait.Elapsed + _popupHurry, 0.01f);   // ноль значит «без срока»
                if (wait.Limit <= 0f || wait.Limit > limit) wait.Limit = limit;
            }
        }

        // Остаток срока операции с попапом, которую поторопили; меньше нуля — не торопили. Сбрасывается следующей операцией.
        private float _popupHurry = -1f;

        /// <summary>
        /// «Закрыть» и «Назад» жмут снова, а попап всё закрывается. Двойное нажатие ничего не торопит — торопит нажатие после
        /// того, как закрытие уже затянулось.
        /// </summary>
        private void HurryStuckClose()
        {
            for (var i = 0; i < _hooks.Count; i++)
            {
                if (_hooks[i].Elapsed < HurryGraceSeconds || _views.Kinds[_hooks[i].Slot] != ViewKind.Popup) continue;
                HurryPopupHooks();
                return;
            }
        }

        /// <summary>
        /// Вход страницы идёт дольше срока колбэка, а пользователь уже просит другую: зависший вход её не держит.
        /// <c>true</c> — вход отпущен, запрос можно отложить как обычный.
        /// </summary>
        private bool TryReleaseStuckEnter()
        {
            _stuckEnter = null;
            for (var i = _hooks.Count - 1; i >= 0; i--)
            {
                var wait = _hooks[i];
                if (_views.Kinds[wait.Slot] != ViewKind.Page) continue;

                // Страница ждёт ответа в попапе или окне, а он сам уводит на другую: ждать больше нечего. Попап при этом мог уже
                // закрыться («закрыть, затем перейти») — вопрос был на виду только что.
                var answered = wait.Entering && !IsScreenCovering && (_popupCount > 0 || _modal != null || wait.Age - wait.AskedAt < AnswerSeconds);

                // Уходящую страницу («сохранить изменения?») чужой запрос без ответа не обрывает, пока срок не вышел.
                var stuck = hookTimeoutSeconds > 0f && wait.Age >= hookTimeoutSeconds;
                if (!_yielding && !answered && !stuck) continue;
                _stuckEnter = wait;
                return true;
            }

            return _yielding && _isChangingPage;
        }

        private const float AnswerSeconds = 1f;

        /// <summary>
        /// Пользователь нажал на крите «перезапустить», а перезапуск у проекта свой: вход, который ещё ждут, уступит первой же
        /// навигации проекта, не дожидаясь срока. Не позвал её никто (связь восстановлена) — вход идёт как шёл.
        /// </summary>
        private void YieldEnterHooks()
        {
            _yielding = _isChangingPage;
            if (_isChangingPage && _isChangingPopup) HurryPopupHooks();   // переход ещё закрывает попапы
        }

        // Пользователь выбрал на крите своё восстановление: идущий переход уступает первой же навигации проекта.
        private bool _yielding;

        // InterruptTransition: выход просил проект, а не срок.
        private bool _interrupted;

        // Переход прерван: его оставшиеся колбэки зовутся, но не ждутся. Сбрасывается следующей сменой страницы.
        private bool _transitionAbandoned;

        private HookWait _stuckEnter;

        /// <summary>Отпускает найденный зависший вход — после того, как запрос уже отложен.</summary>
        private void ReleaseStuckEnter()
        {
            var wait = _stuckEnter;
            var yielding = _yielding;
            _stuckEnter = null;
            _yielding = false;
            if (wait == null || wait.Released) return;

            // Ответ пользователя, а не зависание: сообщать не о чем.
            if (!yielding && (hookTimeoutSeconds <= 0f || wait.Age < hookTimeoutSeconds))
            {
                _transitionAbandoned = true;
                ReleaseHook(wait, false);
                return;
            }

            AbandonHook(wait, "держит переход, а запрошена другая страница", true);
        }

        /// <summary>
        /// Движение долгой загрузки: сроки начинаются заново. Движение — это новое значение: цикл «каждый кадр сообщаю
        /// прогресс» шлёт его и тогда, когда загрузка встала. Без экрана загрузки прогресс не виден и ничего не продлевает —
        /// фоновая докачка не держит зависший переход.
        /// </summary>
        private void TouchLoading(float progress, string status)
        {
            if (Mathf.Approximately(progress, _lastProgress) && string.Equals(status, _lastStatus, StringComparison.Ordinal)) return;
            _lastProgress = progress;
            _lastStatus = status;
            _stepElapsed = 0f;
            _coverStill = 0f;
            WithdrawCoverOffer();
            if (!IsScreenCovering) return;

            for (var i = 0; i < _hooks.Count; i++)
            {
                var wait = _hooks[i];
                if (_views.Kinds[wait.Slot] == ViewKind.Popup && _popupHurry >= 0f) continue;   // его уже просят уйти
                wait.Elapsed = wait.Covered = wait.Age = 0f;
                wait.AskedAt = float.NegativeInfinity;
            }
        }

        /// <summary>
        /// Колбэк, поднявший экран загрузки, упал или завис: снять экран было некому, кроме него. Удержание, которое подняли до
        /// него или уже после (<paramref name="last"/> — номер, когда его отпустили по сроку), не его.
        /// </summary>
        private void ReleaseHoldOf(int numberBefore, int last = int.MaxValue)
        {
            if (_isForceScreen && _holdNumber > numberBefore && _holdNumber <= last && !IsStopping) SetForceScreen(false);
        }

        /// <summary>Вью скрыто или снесено: колбэк, которого ещё ждут, больше никого не держит (фрагмент ждут без срока).</summary>
        private void ReleaseHooksOf(int slot, ViewHook hook)
        {
            for (var i = _hooks.Count - 1; i >= 0; i--)
                if (i < _hooks.Count && _hooks[i].Slot == slot && _hooks[i].Hook == hook) ReleaseHook(_hooks[i], false);
        }

        /// <summary>Разборка: ждать больше некого. Продолжения выходят по <see cref="ThrowIfDestroyed"/>.</summary>
        private void DropHooks()
        {
            for (var i = _hooks.Count - 1; i >= 0; i--)
            {
                if (i >= _hooks.Count) continue;
                ReleaseHook(_hooks[i], false);
            }
        }

        private void ReportHookFault(int slot, ViewHook hook, Exception e, bool entering, int hold, int lastHold = int.MaxValue)
        {
            // Разборка отменяет ожидания сама — это не сбой.
            if (e is OperationCanceledException && IsStopping) return;
            if (entering) _enterFault ??= e;
            else ReleaseHoldOf(hold, lastHold);

            if (e is OperationCanceledException)
                Debug.LogWarning($"[AppCore] {HookName(slot, hook)} отменён — операция продолжена без него.");
            else if (e is not BootHaltException)
            {
                Debug.LogError($"[AppCore] {HookName(slot, hook)} упал — операция продолжена без него. Причина ниже.");
                Debug.LogException(e);
            }
        }

        private string HookName(int slot, ViewHook hook) => $"{_views.Kinds[slot]} \"{_views.Ids[slot]}\".On{hook}";
    }
}
