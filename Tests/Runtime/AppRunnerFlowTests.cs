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
    /// Обвязка раннера на настоящем AppRunner без проекта: свой реестр, своя вёрстка, своя фабрика контроллеров.
    /// Фрагменты, стек попапов, навигация «назад», действия из вёрстки (клик, подтверждение с клавиатуры и геймпада),
    /// кнопки скринов — настоящими событиями UI Toolkit. Перезапуск сюда не входит: он перезагружает сцену, а у сцены
    /// теста нет файла.
    /// </summary>
    public sealed class AppRunnerFlowTests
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

        private PageId _home, _shop, _info, _deep, _hub, _actions, _forced, _slow;
        private PopupId _p1, _p2, _dim;
        private FragmentId _fragA, _fragB, _fragC, _fragInit;

        // ------------------------------------------------------------------ контроллеры

        private sealed class HubController : AppPageController
        {
            public override void Initialize() => ShowFragment("frag_init", "slot_init").Forget();
        }

        /// <summary>Страница действий: кнопка, созданная кодом, и свой обработчик кнопки из вёрстки.</summary>
        [NoAutoStaticsCleanup]
        private sealed class ActionsController : AppPageController
        {
            public static PageId PageAtClick;
            public static int Clicks;

            public override void Initialize()
            {
                var button = new Button { name = "code-button", text = "code" };
                button.AddToClassList("to-p1__navigation");
                Root.Q("code-slot").Add(button);

                // Обработчик контроллера видит страницу до перехода: навигация кнопки — после него, как в 6.x.
                Root.Q<Button>("go-shop").clicked += () =>
                {
                    Clicks++;
                    PageAtClick = Runner.CurrentPage;
                };
            }
        }

        /// <summary>Страница, которая включает удержание экрана из OnActivate — посреди перехода с экраном (загрузка мира).</summary>
        private sealed class ForcingController : AppPageController
        {
            public override UniTask OnActivate()
            {
                Runner.SetForceScreen(true);
                return UniTask.CompletedTask;
            }
        }

        /// <summary>Страница с долгим OnActivate: переход держит экран, пока тест не отпустит.</summary>
        [NoAutoStaticsCleanup]
        private sealed class SlowController : AppPageController
        {
            public static bool Release;
            public override UniTask OnActivate() => UniTask.WaitUntil(() => Release);
        }

        [NoAutoStaticsCleanup]
        private sealed class CountingFragment : AppFragmentController
        {
            public static readonly Dictionary<string, int> Mounts = new();
            public static readonly Dictionary<string, int> Unmounts = new();

            public override void Initialize() => Mounts[Runner.GetViewId(Id)] = Count(Mounts) + 1;
            protected override void OnUnmount() => Unmounts[Runner.GetViewId(Id)] = Count(Unmounts) + 1;

            private int Count(Dictionary<string, int> map) => map.TryGetValue(Runner.GetViewId(Id), out var n) ? n : 0;
        }

        private sealed class Factory : IAppControllerFactory
        {
            public AppViewController CreateView(ViewKind kind, string id) => kind switch
            {
                ViewKind.Page when id == "hub" => new HubController(),
                ViewKind.Page when id == "actions" => new ActionsController(),
                ViewKind.Page when id == "forced" => new ForcingController(),
                ViewKind.Page when id == "slow" => new SlowController(),
                ViewKind.Fragment => new CountingFragment(),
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
            CountingFragment.Mounts.Clear();
            CountingFragment.Unmounts.Clear();
            ActionsController.Clicks = 0;
            ActionsController.PageAtClick = PageId.None;
            SlowController.Release = false;

            _previousFactory = AppControllers.Factory;
            AppControllers.Register(new Factory());

            var page = AssetDatabase.LoadAssetAtPath<VisualTreeAsset>(UxmlDir + "test-page.uxml");
            var hub = AssetDatabase.LoadAssetAtPath<VisualTreeAsset>(UxmlDir + "test-hub.uxml");
            var popup = AssetDatabase.LoadAssetAtPath<VisualTreeAsset>(UxmlDir + "test-popup.uxml");
            var fragment = AssetDatabase.LoadAssetAtPath<VisualTreeAsset>(UxmlDir + "test-fragment.uxml");
            var actions = AssetDatabase.LoadAssetAtPath<VisualTreeAsset>(UxmlDir + "test-actions.uxml");
            var dimmer = AssetDatabase.LoadAssetAtPath<VisualTreeAsset>(UxmlDir + "test-dimmer.uxml");
            Assert.IsNotNull(page, "вёрстка тестов не найдена: " + UxmlDir);

            _settings = ScriptableObject.CreateInstance<NavigationSettings>();
            _settings.EditorSetPages(new[]
            {
                new NavigationSettings.PageRow { Id = "home", Tree = page, Back = PageBackAction.None },
                new NavigationSettings.PageRow { Id = "shop", Tree = page, Back = PageBackAction.Previous },
                new NavigationSettings.PageRow { Id = "info", Tree = page, Back = PageBackAction.None },
                new NavigationSettings.PageRow { Id = "deep", Tree = page, Back = PageBackAction.ToPage, BackTarget = "home" },
                new NavigationSettings.PageRow { Id = "hub", Tree = hub, Back = PageBackAction.Previous },
                // Колонки действий — как их пишет генератор: классы вёрстки и одна карточка, которая не кнопка.
                new NavigationSettings.PageRow
                {
                    Id = "actions", Tree = actions, Back = PageBackAction.Previous,
                    Actions = "to-info__navigation to-shop__navigation", ActionElements = 1,
                },
                new NavigationSettings.PageRow { Id = "forced", Tree = page, Back = PageBackAction.Previous },
                new NavigationSettings.PageRow { Id = "slow", Tree = page, Back = PageBackAction.Previous },
            });
            _settings.EditorSetPopups(new[]
            {
                new NavigationSettings.PopupRow { Id = "p1", Tree = popup },
                new NavigationSettings.PopupRow { Id = "p2", Tree = popup },
                new NavigationSettings.PopupRow { Id = "dim", Tree = dimmer, Actions = "to-back-page__navigation", ActionElements = 1 },
            });
            _settings.EditorSetEntries(new[]
            {
                Entry("to-shop__navigation", "shop", NavigationSettings.EntryKind.Page),
                Entry("to-info__navigation", "info", NavigationSettings.EntryKind.Page),
                Entry("to-p1__navigation", "p1", NavigationSettings.EntryKind.Popup),
            });
            _settings.EditorSetFragments(new[]
            {
                new NavigationSettings.FragmentRow { Id = "frag_a", Tree = fragment, OwnerKind = ViewKind.Page, Owner = "hub", Host = "slot_a" },
                new NavigationSettings.FragmentRow { Id = "frag_b", Tree = fragment, OwnerKind = ViewKind.Page, Owner = "hub", Host = "slot_a" },
                new NavigationSettings.FragmentRow { Id = "frag_c", Tree = fragment, OwnerKind = ViewKind.Page, Owner = "hub", Host = "slot_b", UnmountOnHide = true },
                new NavigationSettings.FragmentRow { Id = "frag_init", Tree = fragment, OwnerKind = ViewKind.Page, Owner = "hub", Host = "slot_init" },
            });
            // Загрузка без затухания и удержания: тесты ждут переходов, а не экрана.
            _settings.EditorSetScreen(ScreenKind.Loading, new NavigationSettings.ScreenRow { Defaults = NavigationSettings.ScreenRow.CurrentDefaults });

            _panel = ScriptableObject.CreateInstance<PanelSettings>();
            _panel.themeStyleSheet = ScriptableObject.CreateInstance<ThemeStyleSheet>();
            _input = new TestInput();

            _host = new GameObject("AppRunnerFlowTests");
            _host.SetActive(false);
            var renderer = _host.AddComponent<PanelRenderer>();
            renderer.panelSettings = _panel;
            _runner = _host.AddComponent<AppRunner>();
            Set("navigationSettings", _settings);
            Set("buildInfo", null);
            Set("frameToReferenceAspect", false);
            Set("inputAdapter", _input);
            _host.SetActive(true);

            yield return Until(() => _runner.IsAppReady, "приложение не стало готовым");

            Assert.IsTrue(_runner.TryFindPage("home", out _home));
            Assert.IsTrue(_runner.TryFindPage("shop", out _shop));
            Assert.IsTrue(_runner.TryFindPage("info", out _info));
            Assert.IsTrue(_runner.TryFindPage("deep", out _deep));
            Assert.IsTrue(_runner.TryFindPage("hub", out _hub));
            Assert.IsTrue(_runner.TryFindPage("actions", out _actions));
            Assert.IsTrue(_runner.TryFindPage("forced", out _forced));
            Assert.IsTrue(_runner.TryFindPage("slow", out _slow));
            Assert.IsTrue(_runner.TryFindPopup("dim", out _dim));
            Assert.IsTrue(_runner.TryFindPopup("p1", out _p1));
            Assert.IsTrue(_runner.TryFindPopup("p2", out _p2));
            Assert.IsTrue(_runner.TryFindFragment("frag_a", out _fragA));
            Assert.IsTrue(_runner.TryFindFragment("frag_b", out _fragB));
            Assert.IsTrue(_runner.TryFindFragment("frag_c", out _fragC));
            Assert.IsTrue(_runner.TryFindFragment("frag_init", out _fragInit));
        }

        [UnityTearDown]
        public IEnumerator TearDown()
        {
            if (_host != null) Object.Destroy(_host);
            yield return null;

            AppControllers.Register(_previousFactory);
            AppRestartState.ResetForTests();
            if (_settings != null) Object.Destroy(_settings);
            if (_panel != null)
            {
                if (_panel.themeStyleSheet != null) Object.Destroy(_panel.themeStyleSheet);
                Object.Destroy(_panel);
            }
        }

        private void Set(string field, object value) => typeof(AppRunner).GetField(field, Private).SetValue(_runner, value);

        private static NavigationSettings.NavigationEntry Entry(string cls, string target, NavigationSettings.EntryKind kind) =>
            new() { ClassName = cls, Bound = true, Page = target, Kind = kind };

        // Клик, как его рассылает UI Toolkit: цель — элемент под указателем, событие всплывает.
        private static void Click(VisualElement target)
        {
            using var evt = ClickEvent.GetPooled();
            evt.target = target;
            target.SendEvent(evt);
        }

        // Подтверждение с клавиатуры и геймпада по сфокусированному элементу.
        private static void Submit(VisualElement target)
        {
            using var evt = NavigationSubmitEvent.GetPooled();
            evt.target = target;
            target.SendEvent(evt);
        }

        private VisualElement PanelRoot() => _runner.GetRoot(_home).panel.visualTree;

        private static IEnumerator Until(Func<bool> done, string failure)
        {
            var t0 = Time.realtimeSinceStartup;
            while (!done())
            {
                if (Time.realtimeSinceStartup - t0 > Timeout) Assert.Fail(failure);
                yield return null;
            }
        }

        private IEnumerator Go(PageId page)
        {
            _runner.SwitchToPage(page);
            yield return Until(() => !_runner.IsChangingPage && _runner.IsActive(page), $"не перешли на {_runner.GetViewId(page)}");
        }

        private IEnumerator Settle()
        {
            yield return null;
            yield return Until(() => !_runner.IsChangingPage, "переход не закончился");
            yield return null;
        }

        private HubController Hub()
        {
            Assert.IsTrue(_runner.TryGetController<HubController>(_hub, out var hub), "контроллер hub не создан");
            return hub;
        }

        // ------------------------------------------------------------------ навигация «назад»

        [UnityTest]
        public IEnumerator Start_page_is_first_in_registry()
        {
            Assert.IsTrue(_runner.IsActive(_home));
            Assert.IsTrue(_runner.IsActiveDefault());
            yield break;
        }

        [UnityTest]
        public IEnumerator Back_follows_history_and_pops_it()
        {
            yield return Go(_shop);
            yield return Go(_info);

            // info: «Назад» не настроен — кнопка в вёрстке возвращает по истории.
            _runner.Back();
            yield return Settle();
            Assert.IsTrue(_runner.IsActive(_shop), "info → назад → shop");

            // shop: Previous — по истории, запись снимается: A→B→C, назад, назад — A.
            _runner.Back();
            yield return Settle();
            Assert.IsTrue(_runner.IsActive(_home), "shop → назад → home");
        }

        [UnityTest]
        public IEnumerator Hardware_back_respects_page_setting()
        {
            yield return Go(_info);
            _input.PressBack();
            yield return Settle();
            Assert.IsTrue(_runner.IsActive(_info), "None: аппаратная кнопка ничего не делает");

            yield return Go(_deep);
            _input.PressBack();
            yield return Settle();
            Assert.IsTrue(_runner.IsActive(_home), "ToPage: на цель, а не по истории");
        }

        // ------------------------------------------------------------------ попапы

        [UnityTest]
        public IEnumerator Popup_stack_order_and_refusals()
        {
            _runner.OpenPopup(_p1);
            yield return Until(() => _runner.IsActive(_p1), "p1 не открылся");
            _runner.OpenPopup(_p2);
            yield return Until(() => _runner.TopPopup == _p2, "p2 не встал наверх");

            // Тот, что ниже по стеку, повторно не открывается (предупреждение в лог); верхний — ничего не происходит.
            _runner.OpenPopup(_p1);
            yield return null;
            yield return null;
            Assert.AreEqual(_p2, _runner.TopPopup, "p1 ниже по стеку — отказ");
            _runner.OpenPopup(_p2);
            yield return null;
            Assert.AreEqual(_p2, _runner.TopPopup);

            _runner.CloseActivePopup();
            yield return Until(() => _runner.TopPopup == _p1, "после закрытия наверху p1");

            // «Назад» закрывает верхний попап, страница остаётся.
            _runner.Back();
            yield return Until(() => !_runner.IsActiveAnyPopup(), "назад не закрыл попап");
            Assert.IsTrue(_runner.IsActive(_home));
        }

        [UnityTest]
        public IEnumerator Navigation_closes_popups()
        {
            _runner.OpenPopup(_p1);
            yield return Until(() => _runner.IsActive(_p1), "p1 не открылся");

            yield return Go(_shop);
            Assert.IsFalse(_runner.IsActiveAnyPopup(), "переход закрывает попапы");
        }

        // ------------------------------------------------------------------ фрагменты

        [UnityTest]
        public IEnumerator Fragment_from_initialize_is_shown_with_owner()
        {
            yield return Go(_hub);
            yield return Until(() => _runner.IsShown(_fragInit), "фрагмент из Initialize не показан");
            Assert.AreEqual(_fragInit, Hub().GetShownFragment("slot_init"));
        }

        [UnityTest]
        public IEnumerator One_host_holds_one_fragment()
        {
            yield return Go(_hub);
            var hub = Hub();

            yield return hub.ShowFragment(_fragA, "slot_a").ToCoroutine();
            Assert.IsTrue(_runner.IsShown(_fragA));
            Assert.AreEqual(_fragA, hub.GetShownFragment("slot_a"));

            yield return hub.ShowFragment(_fragB, "slot_a").ToCoroutine();
            Assert.IsFalse(_runner.IsShown(_fragA), "второй фрагмент в том же хосте снимает первый");
            Assert.IsTrue(_runner.IsShown(_fragB));

            yield return hub.HideFragment("slot_a").ToCoroutine();
            Assert.IsFalse(_runner.IsShown(_fragB));
            Assert.AreEqual(FragmentId.None, hub.GetShownFragment("slot_a"));
        }

        [UnityTest]
        public IEnumerator Fragment_moves_to_another_host()
        {
            yield return Go(_hub);
            var hub = Hub();
            var root = _runner.GetRoot(_hub);

            yield return hub.ShowFragment(_fragA, "slot_a").ToCoroutine();
            yield return hub.ShowFragment(_fragA, "slot_b").ToCoroutine();

            Assert.AreEqual(FragmentId.None, hub.GetShownFragment("slot_a"), "в старом хосте пусто");
            Assert.AreEqual(_fragA, hub.GetShownFragment("slot_b"));
            Assert.AreEqual(0, HostOf(root, "slot_a").childCount);
            Assert.AreEqual(1, HostOf(root, "slot_b").childCount);
        }

        [UnityTest]
        public IEnumerator Unmount_on_hide_tears_down_and_mounts_again()
        {
            yield return Go(_hub);
            var hub = Hub();
            var root = _runner.GetRoot(_hub);

            yield return hub.ShowFragment(_fragC).ToCoroutine();
            Assert.IsTrue(_runner.IsShown(_fragC), "хост по умолчанию из реестра");
            Assert.AreEqual(1, CountingFragment.Mounts["frag_c"]);

            yield return hub.HideFragment("slot_b").ToCoroutine();
            Assert.IsFalse(_runner.IsShown(_fragC));
            Assert.AreEqual(1, CountingFragment.Unmounts.TryGetValue("frag_c", out var u) ? u : 0, "unmountOnHide сносит вёрстку");
            Assert.AreEqual(0, HostOf(root, "slot_b").childCount);

            yield return hub.ShowFragment(_fragC).ToCoroutine();
            Assert.AreEqual(2, CountingFragment.Mounts["frag_c"], "показ после сноса монтирует заново");
        }

        [UnityTest]
        public IEnumerator Fragment_without_unmount_keeps_layout()
        {
            yield return Go(_hub);
            var hub = Hub();

            yield return hub.ShowFragment(_fragA, "slot_a").ToCoroutine();
            yield return hub.HideFragment("slot_a").ToCoroutine();
            yield return hub.ShowFragment(_fragA, "slot_a").ToCoroutine();

            Assert.AreEqual(1, CountingFragment.Mounts["frag_a"], "без unmountOnHide вёрстка переиспользуется");
            Assert.IsFalse(CountingFragment.Unmounts.ContainsKey("frag_a"));
        }

        // ------------------------------------------------------------------ экран загрузки

        [UnityTest]
        public IEnumerator Force_started_mid_transition_is_released_by_force()
        {
            // Страница включает удержание, пока переход держит экран: переход отдаёт экран удержанию.
            _runner.SwitchToPage(_forced, withScreen: true);
            yield return Until(() => !_runner.IsChangingPage && _runner.IsActive(_forced), "не перешли на forced");
            yield return null;
            Assert.IsTrue(_runner.IsLoadingScreenVisible, "удержание включено — экран держится после перехода");

            _runner.SetForceScreen(false);
            yield return Until(() => !_runner.IsLoadingScreenVisible, "выключенное удержание не сняло экран, переданный переходом");
        }

        [UnityTest]
        public IEnumerator Force_pair_over_transition_screen_leaves_it_to_transition()
        {
            // Пара «включить — выключить», пока переход держит экран: экран снимает переход, а не пара.
            _runner.SwitchToPage(_slow, withScreen: true);
            yield return null;
            Assert.IsTrue(_runner.IsChangingPage && _runner.IsLoadingScreenVisible, "переход с экраном не начался");
            _runner.SetForceScreen(true);
            _runner.SetForceScreen(false);
            yield return null;
            Assert.IsTrue(_runner.IsLoadingScreenVisible, "пара сняла экран посреди перехода");

            SlowController.Release = true;
            yield return Until(() => !_runner.IsChangingPage && _runner.IsActive(_slow), "не перешли на slow");
            yield return Until(() => !_runner.IsLoadingScreenVisible, "переход не снял свой экран");
        }

        // ------------------------------------------------------------------ действия из вёрстки

        [UnityTest]
        public IEnumerator Button_submit_runs_controller_then_navigation()
        {
            yield return Go(_actions);
            var root = _runner.GetRoot(_actions);

            Submit(root.Q<Button>("go-shop"));
            yield return Until(() => _runner.IsActive(_shop), "подтверждение на кнопке не перевело на shop");
            Assert.AreEqual(1, ActionsController.Clicks, "обработчик контроллера вызван один раз");
            Assert.AreEqual(_actions, ActionsController.PageAtClick, "обработчик контроллера — до навигации, как при клике мышью");
        }

        [UnityTest]
        public IEnumerator Button_created_by_controller_gets_navigation()
        {
            yield return Go(_actions);

            // Класса кнопки из кода нет в вёрстке страницы (колонка реестра непустая) — кнопка проверяется по всем.
            Submit(_runner.GetRoot(_actions).Q<Button>("code-button"));
            yield return Until(() => _runner.IsActive(_p1), "кнопка из Initialize не открыла p1");
        }

        [UnityTest]
        public IEnumerator Card_reacts_to_click_on_its_content()
        {
            yield return Go(_actions);

            Click(_runner.GetRoot(_actions).Q<Label>("card-label"));
            yield return Until(() => _runner.IsActive(_info), "клик по тексту карточки не сработал");
        }

        [UnityTest]
        public IEnumerator Control_inside_card_takes_the_click()
        {
            yield return Go(_actions);

            Click(_runner.GetRoot(_actions).Q<Button>("inner"));
            yield return Settle();
            Assert.IsTrue(_runner.IsActive(_actions), "кнопка без действия внутри карточки — клик её, не карточки");
        }

        [UnityTest]
        public IEnumerator Dimmer_closes_only_on_its_own_click()
        {
            _runner.OpenPopup(_dim);
            yield return Until(() => _runner.IsActive(_dim), "попап с затемнением не открылся");
            var root = _runner.GetRoot(_dim);

            Click(root.Q<Label>("panel-text"));
            Click(root.Q("panel"));
            yield return null;
            yield return null;
            Assert.IsTrue(_runner.IsActive(_dim), "клик по панели внутри затемнения попап не закрывает");

            Click(root.Q("dimmer"));
            yield return Until(() => !_runner.IsActiveAnyPopup(), "клик по затемнению не закрыл попап");
        }

        // ------------------------------------------------------------------ кнопки скринов

        [UnityTest]
        public IEnumerator Error_close_button_dismisses_once()
        {
            var dismissed = 0;
            _runner.OnErrorDismissed += () => dismissed++;

            _runner.ShowError("ошибка теста");
            var screen = PanelRoot().Q("ErrorScreen");
            Assert.IsNotNull(screen, "скрин ошибки не смонтирован");
            Assert.AreEqual(DisplayStyle.Flex, screen.style.display.value);

            var close = screen.Q<Button>(ScreenNames.Close);
            Submit(close);
            Submit(close);
            yield return null;
            Assert.AreEqual(1, dismissed, "кнопка «Закрыть» закрывает ошибку один раз");
            Assert.AreEqual(DisplayStyle.None, screen.style.display.value);
        }

        [UnityTest]
        public IEnumerator Critical_own_reboot_hides_screen_and_fires_once()
        {
            var reboots = 0;
            _runner.ShowCritical("крит теста", true, () => reboots++);
            var screen = PanelRoot().Q("CriticalScreen");
            Assert.IsNotNull(screen, "критический скрин не смонтирован");

            var reboot = screen.Q<Button>(ScreenNames.Reboot);
            Submit(reboot);
            Submit(reboot);
            yield return null;
            Assert.AreEqual(1, reboots, "свой перезапуск — один раз");
            Assert.AreEqual(DisplayStyle.None, screen.style.display.value, "перед своим перезапуском крит прячется");
        }

        private static FragmentHost HostOf(VisualElement root, string id)
        {
            FragmentHost found = null;
            root.Query<FragmentHost>().ForEach(h => { if (h.HostId == id) found = h; });
            Assert.IsNotNull(found, "нет хоста " + id);
            return found;
        }
    }
}
#endif
