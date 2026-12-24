#if UNITY_EDITOR
using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using Cysharp.Threading.Tasks;
using Exerussus.AppCore.Input;
using Exerussus.AppCore.Navigation;
using Exerussus.AppCore.Screens;
using Exerussus.AppCore.Views;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.UIElements;
using Unity.Scripting.LifecycleManagement;
using Object = UnityEngine.Object;

namespace Exerussus.AppCore.Tests
{
    /// <summary>
    /// Сбои кода проекта посреди переходов и попапов: колбэк упал, отменился, завис или сам позвал навигацию. Итог один —
    /// на экране ровно одна страница, она же текущая, лишних попапов нет, следующий переход проходит.
    /// </summary>
    public sealed class AppRunnerResilienceTests
    {
        private const string UxmlDir = "Packages/com.exerussus.app-core/Tests/Runtime/Uxml/";
        private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
        private const float Timeout = 5f;

        private GameObject _host;
        private AppRunner _runner;
        private NavigationSettings _settings;
        private PanelSettings _panel;
        private IAppControllerFactory _previousFactory;
        private TestInput _input;
        private PageId _home, _a, _b;
        private PopupId _p1, _p2;

        // ------------------------------------------------------------------ контроллеры

        /// <summary>Что делает вью в колбэке: ключ «id.Колбэк».</summary>
        [NoAutoStaticsCleanup]
        private static class Script
        {
            private static readonly Dictionary<string, Func<UniTask>> Map = new();
            public static readonly List<string> Calls = new();

            public static void On(string call, Func<UniTask> action) => Map[call] = action;

            public static void On(string call, Action action) => Map[call] = () =>
            {
                action();
                return UniTask.CompletedTask;
            };

            public static UniTask Run(AppViewController view, string id, string hook)
            {
                var call = id + "." + hook;
                Calls.Add(call);
                return Map.TryGetValue(call, out var action) ? action() : UniTask.CompletedTask;
            }

            public static void Clear()
            {
                Map.Clear();
                Calls.Clear();
            }
        }

        private sealed class ScriptedPage : AppPageController
        {
            private readonly string _id;
            public ScriptedPage(string id) => _id = id;
            public override UniTask OnActivate() => Script.Run(this, _id, "OnActivate");
            public override UniTask OnShow() => Script.Run(this, _id, "OnShow");
            public override UniTask OnHide() => Script.Run(this, _id, "OnHide");
            public override UniTask OnDeactivate() => Script.Run(this, _id, "OnDeactivate");
        }

        private sealed class ScriptedPopup : AppPopupController
        {
            private readonly string _id;
            public ScriptedPopup(string id) => _id = id;
            public override UniTask OnActivate() => Script.Run(this, _id, "OnActivate");
            public override UniTask OnShow() => Script.Run(this, _id, "OnShow");
            public override UniTask OnHide() => Script.Run(this, _id, "OnHide");
            public override UniTask OnDeactivate() => Script.Run(this, _id, "OnDeactivate");
        }

        private sealed class Factory : IAppControllerFactory
        {
            public AppViewController CreateView(ViewKind kind, string id) => kind switch
            {
                ViewKind.Page => new ScriptedPage(id),
                ViewKind.Popup => new ScriptedPopup(id),
                _ => null,
            };

            public AppScreenController CreateScreen(ScreenKind kind, string controllerType) => null;
        }

        private sealed class TestInput : InputAdapter
        {
            public override event Action OnBackPressed;
            public void PressBack() => OnBackPressed?.Invoke();
        }

        // ------------------------------------------------------------------ подготовка

        [UnitySetUp]
        public IEnumerator SetUp()
        {
            Script.Clear();
            _previousFactory = AppControllers.Factory;
            AppControllers.Register(new Factory());

            var page = AssetDatabase.LoadAssetAtPath<VisualTreeAsset>(UxmlDir + "test-page.uxml");
            var popup = AssetDatabase.LoadAssetAtPath<VisualTreeAsset>(UxmlDir + "test-popup.uxml");
            Assert.IsNotNull(page, "вёрстка тестов не найдена: " + UxmlDir);

            _settings = ScriptableObject.CreateInstance<NavigationSettings>();
            _settings.EditorSetPages(new[]
            {
                new NavigationSettings.PageRow { Id = "home", Tree = page, Back = PageBackAction.None },
                new NavigationSettings.PageRow { Id = "a", Tree = page, Back = PageBackAction.Previous },
                new NavigationSettings.PageRow { Id = "b", Tree = page, Back = PageBackAction.Previous },
            });
            _settings.EditorSetPopups(new[]
            {
                new NavigationSettings.PopupRow { Id = "p1", Tree = popup },
                new NavigationSettings.PopupRow { Id = "p2", Tree = popup },
            });
            _settings.EditorSetScreen(ScreenKind.Loading, new NavigationSettings.ScreenRow { Defaults = NavigationSettings.ScreenRow.CurrentDefaults });

            _panel = ScriptableObject.CreateInstance<PanelSettings>();
            _panel.themeStyleSheet = ScriptableObject.CreateInstance<ThemeStyleSheet>();
            _input = new TestInput();

            _host = new GameObject("AppRunnerResilienceTests");
            _host.SetActive(false);
            var renderer = _host.AddComponent<PanelRenderer>();
            renderer.panelSettings = _panel;
            _runner = _host.AddComponent<AppRunner>();
            Set("navigationSettings", _settings);
            Set("buildInfo", null);
            Set("frameToReferenceAspect", false);
            Set("inputAdapter", _input);
            Set("hookTimeoutSeconds", 0.4f);
            _host.SetActive(true);

            yield return Until(() => _runner.IsAppReady, "приложение не стало готовым");
            Assert.IsTrue(_runner.TryFindPage("home", out _home));
            Assert.IsTrue(_runner.TryFindPage("a", out _a));
            Assert.IsTrue(_runner.TryFindPage("b", out _b));
            Assert.IsTrue(_runner.TryFindPopup("p1", out _p1));
            Assert.IsTrue(_runner.TryFindPopup("p2", out _p2));
        }

        [UnityTearDown]
        public IEnumerator TearDown()
        {
            LogAssert.ignoreFailingMessages = false;
            if (_host != null) Object.Destroy(_host);
            yield return null;

            AppControllers.Register(_previousFactory);
            AppRestartState.ResetForTests();
            if (_settings != null) Object.Destroy(_settings);
            if (_panel == null) yield break;
            if (_panel.themeStyleSheet != null) Object.Destroy(_panel.themeStyleSheet);
            Object.Destroy(_panel);
        }

        private void Set(string field, object value) => typeof(AppRunner).GetField(field, Private).SetValue(_runner, value);

        private static IEnumerator Until(Func<bool> done, string failure)
        {
            var t0 = Time.realtimeSinceStartup;
            while (!done())
            {
                if (Time.realtimeSinceStartup - t0 > Timeout) Assert.Fail(failure + ": " + string.Join(" ", Script.Calls));
                yield return null;
            }
        }

        private bool IsShown(VisualElement root) => root != null && root.panel != null && root.style.display != DisplayStyle.None;

        /// <summary>На экране одна страница, она же текущая; попапов нет; переход на другую страницу проходит.</summary>
        private IEnumerator AssertAlive(PageId expected)
        {
            yield return Until(() => !_runner.IsChangingPage && _runner.CurrentPage == expected, $"текущая страница не {_runner.GetViewId(expected)}");
            foreach (var page in new[] { _home, _a, _b })
                Assert.AreEqual(page == expected, IsShown(_runner.GetRoot(page)), $"видимость страницы {_runner.GetViewId(page)}");
            Assert.IsFalse(_runner.IsActiveAnyPopup(), "остался открытый попап");
            Assert.IsFalse(IsShown(_runner.GetRoot(_p1)) || IsShown(_runner.GetRoot(_p2)), "попап вне стека остался на экране");

            Script.Clear();
            var next = expected == _home ? _a : _home;
            _runner.SwitchToPage(next);
            yield return Until(() => !_runner.IsChangingPage && _runner.CurrentPage == next, "следующий переход не прошёл — приложение заперто");
            Assert.IsFalse(IsShown(_runner.GetRoot(expected)), "прежняя страница осталась на экране");
        }

        // ------------------------------------------------------------------ страницы

        [UnityTest]
        public IEnumerator Failed_page_callbacks_do_not_break_the_transition([Values("home.OnHide", "home.OnDeactivate", "a.OnActivate", "a.OnShow")] string call)
        {
            LogAssert.ignoreFailingMessages = true;
            Script.On(call, () => throw new InvalidOperationException("сбой теста"));
            _runner.SwitchToPage(_a);
            yield return AssertAlive(_a);
        }

        [UnityTest]
        public IEnumerator Cancelled_page_callbacks_do_not_break_the_transition([Values("home.OnHide", "home.OnDeactivate", "a.OnActivate", "a.OnShow")] string call)
        {
            LogAssert.ignoreFailingMessages = true;
            Script.On(call, () => UniTask.FromCanceled());
            _runner.SwitchToPage(_a);
            yield return AssertAlive(_a);
        }

        [UnityTest]
        public IEnumerator Stuck_leaving_page_is_released_by_the_limit()
        {
            LogAssert.ignoreFailingMessages = true;
            Script.On("home.OnHide", () => UniTask.Never(default));
            _runner.SwitchToPage(_a);
            yield return AssertAlive(_a);
        }

        [UnityTest]
        public IEnumerator Stuck_entering_page_can_be_interrupted()
        {
            LogAssert.ignoreFailingMessages = true;
            Script.On("a.OnActivate", () => UniTask.Never(default));
            _runner.SwitchToPage(_a);
            yield return Until(() => Script.Calls.Contains("a.OnActivate"), "страница a не начала входить");
            Assert.IsTrue(_runner.IsChangingPage);

            _runner.InterruptTransition();
            yield return AssertAlive(_a);
        }

        [UnityTest]
        public IEnumerator Redirect_from_entering_page_is_performed()
        {
            Script.On("a.OnActivate", () => _runner.SwitchToPage(_b, withScreen: false, ignoreIfBusy: false));
            _runner.SwitchToPage(_a);
            yield return Until(() => !_runner.IsChangingPage && _runner.CurrentPage == _b, "перенаправление из OnActivate потерялось");
            yield return AssertAlive(_b);
        }

        // ------------------------------------------------------------------ попапы

        [UnityTest]
        public IEnumerator Failed_popup_callbacks_do_not_leave_it_on_screen([Values("p1.OnActivate", "p1.OnShow", "p1.OnHide", "p1.OnDeactivate")] string call)
        {
            LogAssert.ignoreFailingMessages = true;
            Script.On(call, () => throw new InvalidOperationException("сбой теста"));
            _runner.OpenPopup(_p1);
            yield return Until(() => Script.Calls.Contains("p1.OnShow"), "попап не открылся");
            yield return null;
            _runner.CloseActivePopup();
            yield return Until(() => !_runner.IsActiveAnyPopup() && !IsShown(_runner.GetRoot(_p1)), "попап не закрылся");
            yield return AssertAlive(_home);
        }

        [UnityTest]
        public IEnumerator Stuck_popup_does_not_hold_navigation()
        {
            LogAssert.ignoreFailingMessages = true;
            Script.On("p1.OnShow", () => UniTask.Never(default));
            Script.On("p1.OnHide", () => UniTask.Never(default));
            _runner.OpenPopup(_p1);
            yield return Until(() => Script.Calls.Contains("p1.OnShow"), "попап не начал открываться");
            _runner.SwitchToPage(_a);
            yield return AssertAlive(_a);
        }

        [UnityTest]
        public IEnumerator Popups_requested_together_open_in_order()
        {
            _runner.OpenPopup(_p1);
            _runner.OpenPopup(_p2);
            yield return Until(() => _runner.TopPopup == _p2, "второй попап потерялся");
            Assert.IsTrue(_runner.IsActive(_p1), "первый попап не под вторым");

            // Двойное нажатие «закрыть», пока верхний прячется, закрывает один попап, а не оба.
            var hidden = false;
            Script.On("p2.OnHide", () => UniTask.WaitUntil(() => hidden));
            _runner.CloseActivePopup();
            _runner.CloseActivePopup();
            hidden = true;
            yield return Until(() => !_runner.IsActive(_p2), "верхний попап не закрылся");
            yield return null;
            yield return null;
            Assert.AreEqual(_p1, _runner.TopPopup, "лишний попап закрыт повторным нажатием");
        }

        [UnityTest]
        public IEnumerator Popup_opened_while_page_leaves_does_not_break_the_transition()
        {
            LogAssert.ignoreFailingMessages = true;
            Script.On("home.OnHide", () => _runner.OpenPopup(_p1));
            Script.On("p1.OnHide", () => throw new InvalidOperationException("сбой теста"));
            _runner.SwitchToPage(_a);
            yield return AssertAlive(_a);
        }

        // ------------------------------------------------------------------ «Назад»

        [UnityTest]
        public IEnumerator Back_handler_takes_the_press_before_popup()
        {
            var taken = 0;
            Func<bool> handler = () =>
            {
                taken++;
                return true;
            };

            _runner.OpenPopup(_p1);
            yield return Until(() => _runner.TopPopup == _p1, "попап не открылся");

            _runner.AddBackHandler(handler);
            _input.PressBack();
            yield return null;
            Assert.AreEqual(1, taken);
            Assert.AreEqual(_p1, _runner.TopPopup, "нажатие забрал обработчик — попап остаётся");

            _runner.RemoveBackHandler(handler);
            _input.PressBack();
            yield return Until(() => !_runner.IsActiveAnyPopup(), "«Назад» не закрыл попап");
            Assert.AreEqual(1, taken);
        }

        // ------------------------------------------------------------------ крит посреди перехода

        [UnityTest]
        public IEnumerator Critical_during_stuck_transition_leaves_working_app_after_own_reboot()
        {
            LogAssert.ignoreFailingMessages = true;
            Script.On("a.OnActivate", () => UniTask.Never(default));
            _runner.SwitchToPage(_a);
            yield return Until(() => Script.Calls.Contains("a.OnActivate"), "страница a не начала входить");

            var reboots = 0;
            _runner.ShowCritical("крит теста", true, () =>
            {
                reboots++;
                _runner.SwitchToPage(_home);   // свой перезапуск: зависший вход обязан уступить
            });
            var screen = _runner.GetRoot(_home).panel.visualTree.Q("CriticalScreen");
            Assert.AreEqual(DisplayStyle.Flex, screen.style.display.value, "крит не показан поверх перехода");

            using (var evt = NavigationSubmitEvent.GetPooled())
            {
                var button = screen.Q<Button>(ScreenNames.Reboot);
                evt.target = button;
                button.SendEvent(evt);
            }

            yield return null;
            Assert.AreEqual(1, reboots);
            Assert.AreEqual(DisplayStyle.None, screen.style.display.value);
            yield return AssertAlive(_home);
        }

        [UnityTest]
        public IEnumerator Own_reboot_that_restores_connection_does_not_break_the_entry()
        {
            var connected = false;
            Script.On("a.OnActivate", () => UniTask.WaitUntil(() => connected));
            _runner.SwitchToPage(_a);
            yield return Until(() => Script.Calls.Contains("a.OnActivate"), "страница a не начала входить");

            _runner.ShowCritical("нет сети", true, () => { });
            Reboot();
            yield return null;
            Assert.IsFalse(Script.Calls.Contains("a.OnShow"), "вход оборван, хотя его никто не вытеснял");

            connected = true;
            yield return AssertAlive(_a);
        }

        private void Reboot()
        {
            using var evt = NavigationSubmitEvent.GetPooled();
            var button = _runner.GetRoot(_home).panel.visualTree.Q("CriticalScreen").Q<Button>(ScreenNames.Reboot);
            evt.target = button;
            button.SendEvent(evt);
        }

        // ------------------------------------------------------------------ экран загрузки после перехода

        [UnityTest]
        public IEnumerator Repeated_request_for_current_page_does_not_leave_the_loading_screen()
        {
            _runner.SwitchToPage(_a, withScreen: true);
            yield return Until(() => _runner.CurrentPage == _a && Script.Calls.Contains("a.OnShow"), "страница a не открылась");
            _runner.SwitchToPage(_a, withScreen: true);
            yield return Until(() => !_runner.IsChangingPage && !_runner.IsLoadingScreenVisible, "экран загрузки остался после повторного запроса");
            yield return AssertAlive(_a);
        }

        [UnityTest]
        public IEnumerator Instant_force_pair_while_screen_fades_does_not_leave_it()
        {
            _runner.SwitchToPage(_a, withScreen: true);
            yield return Until(() => _runner.CurrentPage == _a && Script.Calls.Contains("a.OnShow"), "страница a не открылась");
            _runner.SetForceScreen(true);
            _runner.SetForceScreen(false);
            yield return Until(() => !_runner.IsChangingPage && !_runner.IsLoadingScreenVisible, "экран загрузки остался после пары удержания");
            yield return AssertAlive(_a);
        }

        [UnityTest]
        public IEnumerator Popup_of_waiting_page_can_lead_away()
        {
            // OnShow ждёт закрытия попапа, а попап уводит на другую страницу.
            var closed = false;
            _runner.OnPopupClosed += _ => closed = true;
            Script.On("a.OnShow", () =>
            {
                _runner.OpenPopup(_p1);
                return UniTask.WaitUntil(() => closed);
            });
            _runner.SwitchToPage(_a);
            yield return Until(() => _runner.TopPopup == _p1, "попап страницы не открылся");
            _runner.SwitchToPage(_b);
            yield return AssertAlive(_b);
        }

        [UnityTest]
        public IEnumerator Close_during_switch_closes_the_new_popup()
        {
            _runner.OpenPopup(_p1);
            yield return Until(() => _runner.TopPopup == _p1, "p1 не открылся");
            var hidden = false;
            Script.On("p1.OnHide", () => UniTask.WaitUntil(() => hidden));
            _runner.SwitchPopup(_p2);
            _runner.CloseActivePopup();   // ответ пришёл, пока прежний попап уходит
            hidden = true;
            yield return Until(() => Script.Calls.Contains("p2.OnShow") && !_runner.IsActiveAnyPopup(), "новый попап остался открытым");
            yield return AssertAlive(_home);
        }

        [UnityTest]
        public IEnumerator Endless_loading_offers_restart_and_withdraws_it()
        {
            LogAssert.ignoreFailingMessages = true;
            Set("enterTimeoutSeconds", 0.4f);
            var release = false;
            Script.On("a.OnActivate", () => UniTask.WaitUntil(() => release));
            _runner.SwitchToPage(_a, withScreen: true);

            var root = _runner.GetRoot(_home).panel.visualTree;
            yield return Until(() => root.Q("CriticalScreen") is { } critical && critical.style.display == DisplayStyle.Flex,
                "вечная загрузка не предложила перезапуск");

            release = true;
            yield return Until(() => !_runner.IsChangingPage, "загрузка дошла, а переход — нет");
            yield return Until(() => root.Q("CriticalScreen").style.display == DisplayStyle.None, "предложение перезапуска осталось после загрузки");
            Assert.IsTrue(_runner.IsActive(_a));
        }

        [UnityTest]
        public IEnumerator Closing_from_code_follows_the_queue()
        {
            // «Соединение…» под чужим попапом: ответ пришёл, пока верхний ещё уходит.
            _runner.OpenPopup(_p1);
            _runner.OpenPopup(_p2);
            yield return Until(() => _runner.TopPopup == _p2, "p2 не открылся");
            var hidden = false;
            Script.On("p2.OnHide", () => UniTask.WaitUntil(() => hidden));
            _runner.CloseActivePopup();
            yield return null;
            _runner.CloseActivePopup();
            hidden = true;
            yield return Until(() => !_runner.IsActiveAnyPopup(), "просьба закрыть нижний попап потерялась");
            yield return AssertAlive(_home);
        }

        [UnityTest]
        public IEnumerator Close_after_reopen_in_the_queue_is_not_a_repeat()
        {
            // Спиннер: два быстрых запроса подряд, пока первый показ ещё идёт.
            var shown = false;
            Script.On("p1.OnShow", () => UniTask.WaitUntil(() => shown));
            _runner.OpenPopup(_p1);
            yield return null;
            _runner.CloseActivePopup();
            yield return null;
            _runner.OpenPopup(_p1);
            yield return null;
            _runner.CloseActivePopup();
            shown = true;
            yield return Until(() => !_runner.IsActiveAnyPopup() && !_runner.IsActive(_p1), "второе «закрыть» потерялось");
            yield return null;
            yield return null;
            Assert.IsFalse(_runner.IsActiveAnyPopup(), "спиннер остался");
        }

        [UnityTest]
        public IEnumerator Popup_that_closes_itself_right_after_another_closes()
        {
            _runner.OpenPopup(_p1);
            yield return Until(() => _runner.TopPopup == _p1, "p1 не открылся");
            yield return null;
            Script.On("p2.OnShow", () =>
            {
                _runner.CloseActivePopup();   // «уже подключено»
                return UniTask.CompletedTask;
            });
            _runner.CloseActivePopup();
            _runner.OpenPopup(_p2);
            yield return Until(() => !_runner.IsActiveAnyPopup(), "просьба второго попапа принята за повтор первой");
        }

        [UnityTest]
        public IEnumerator Second_press_does_not_close_the_next_popup()
        {
            // Два вопроса подряд: второе нажатие двойного клика приходится на кнопку уже уходящего попапа.
            _runner.OpenPopup(_p1);
            yield return Until(() => _runner.TopPopup == _p1, "p1 не открылся");
            yield return null;
            var hidden = false;
            Script.On("p1.OnHide", () => UniTask.WaitUntil(() => hidden));
            _runner.CloseActivePopup();
            _runner.OpenPopup(_p2);
            _runner.BackFromDevice();
            hidden = true;
            yield return Until(() => _runner.TopPopup == _p2, "второй вопрос не открылся");
            yield return null;
            yield return null;
            Assert.AreEqual(_p2, _runner.TopPopup, "второй вопрос закрыт нажатием, сделанным до него");
        }

        [UnityTest]
        public IEnumerator Popup_under_another_closes_by_id()
        {
            _runner.OpenPopup(_p1);
            _runner.OpenPopup(_p2);
            yield return Until(() => _runner.TopPopup == _p2, "p2 не открылся");
            _runner.ClosePopup(_p1);
            yield return Until(() => !_runner.IsActive(_p1) && !IsShown(_runner.GetRoot(_p1)), "нижний попап не закрылся");
            Assert.AreEqual(_p2, _runner.TopPopup);
        }

        [UnityTest]
        public IEnumerator Forgotten_cover_offers_restart_and_withdraws_it()
        {
            LogAssert.ignoreFailingMessages = true;
            Set("enterTimeoutSeconds", 0.4f);
            _runner.RaiseCover().Forget();
            var root = _runner.GetRoot(_home).panel.visualTree;
            yield return Until(() => root.Q("CriticalScreen") is { } critical && critical.style.display == DisplayStyle.Flex,
                "забытое удержание экрана не предложило перезапуск");
            _runner.ReleaseCover();
            yield return Until(() => root.Q("CriticalScreen").style.display == DisplayStyle.None, "предложение перезапуска пережило экран");
            yield return AssertAlive(_home);
        }

        [UnityTest]
        public IEnumerator Cover_raised_by_a_failed_callback_is_released([Values("home.OnHide", "home.OnDeactivate")] string call)
        {
            LogAssert.ignoreFailingMessages = true;
            Script.On(call, async () =>
            {
                await _runner.RaiseCover();
                throw new InvalidOperationException("сбой теста");
            });
            _runner.SwitchToPage(_a);
            yield return Until(() => !_runner.IsChangingPage && !_runner.IsLoadingScreenVisible, "экран загрузки остался после упавшего ухода");
            yield return AssertAlive(_a);
        }

        [UnityTest]
        public IEnumerator Repeated_request_does_not_cut_the_page_entering()
        {
            var release = false;
            var entered = 0;
            Script.On("a.OnShow", () =>
            {
                entered++;
                return UniTask.WaitUntil(() => release);
            });
            _runner.SwitchToPage(_a, withScreen: true);
            yield return Until(() => entered == 1, "страница a не входит");
            for (var until = Time.unscaledTime + 0.6f; Time.unscaledTime < until;) yield return null;   // дольше срока колбэка
            _runner.SwitchToPage(_a, withScreen: true);
            yield return null;
            Assert.IsTrue(_runner.IsChangingPage, "повтор оборвал вход страницы");
            release = true;
            yield return Until(() => !_runner.IsChangingPage, "вход не закончился");
            Assert.AreEqual(1, entered);
            yield return AssertAlive(_a);
        }
    }
}
#endif
