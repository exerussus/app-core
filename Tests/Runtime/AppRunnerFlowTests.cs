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
using Object = UnityEngine.Object;

namespace Exerussus.AppCore.Tests
{
    /// <summary>
    /// Обвязка раннера на настоящем AppRunner без проекта: свой реестр, своя вёрстка, своя фабрика контроллеров.
    /// Фрагменты, стек попапов, навигация «назад» — то, чего нет в стендовом проекте. Перезапуск сюда не входит:
    /// он перезагружает сцену, а у сцены теста нет файла.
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

        private PageId _home, _shop, _info, _deep, _hub;
        private PopupId _p1, _p2;
        private FragmentId _fragA, _fragB, _fragC, _fragInit;

        // ------------------------------------------------------------------ контроллеры

        private sealed class HubController : AppPageController
        {
            public override void Initialize() => ShowFragment("frag_init", "slot_init").Forget();
        }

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

            _previousFactory = AppControllers.Factory;
            AppControllers.Register(new Factory());

            var page = AssetDatabase.LoadAssetAtPath<VisualTreeAsset>(UxmlDir + "test-page.uxml");
            var hub = AssetDatabase.LoadAssetAtPath<VisualTreeAsset>(UxmlDir + "test-hub.uxml");
            var popup = AssetDatabase.LoadAssetAtPath<VisualTreeAsset>(UxmlDir + "test-popup.uxml");
            var fragment = AssetDatabase.LoadAssetAtPath<VisualTreeAsset>(UxmlDir + "test-fragment.uxml");
            Assert.IsNotNull(page, "вёрстка тестов не найдена: " + UxmlDir);

            _settings = ScriptableObject.CreateInstance<NavigationSettings>();
            _settings.EditorSetPages(new[]
            {
                new NavigationSettings.PageRow { Id = "home", Tree = page, Back = PageBackAction.None },
                new NavigationSettings.PageRow { Id = "shop", Tree = page, Back = PageBackAction.Previous },
                new NavigationSettings.PageRow { Id = "info", Tree = page, Back = PageBackAction.None },
                new NavigationSettings.PageRow { Id = "deep", Tree = page, Back = PageBackAction.ToPage, BackTarget = "home" },
                new NavigationSettings.PageRow { Id = "hub", Tree = hub, Back = PageBackAction.Previous },
            });
            _settings.EditorSetPopups(new[]
            {
                new NavigationSettings.PopupRow { Id = "p1", Tree = popup },
                new NavigationSettings.PopupRow { Id = "p2", Tree = popup },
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

            // Тот, что ниже по стеку, повторно не открывается; верхний — ничего не происходит.
            LogAssert.ignoreFailingMessages = true;
            _runner.OpenPopup(_p1);
            yield return null;
            yield return null;
            LogAssert.ignoreFailingMessages = false;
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
