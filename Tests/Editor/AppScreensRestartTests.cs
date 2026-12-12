using System;
using System.Collections.Generic;
using System.Reflection;
using Cysharp.Threading.Tasks;
using Exerussus.AppCore.Editor;
using Exerussus.AppCore.Navigation;
using Exerussus.AppCore.Screens;
using Exerussus.AppCore.UI;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.UIElements;

namespace Exerussus.AppCore.Tests
{
    /// <summary>
    /// То, что раньше проверял только стенд JOPA и что живёт без сцены: договор скринов, багаж и склейка
    /// перезапуска, разбор вёрстки генератором реестра.
    /// </summary>
    public sealed class AppScreensRestartTests
    {
        private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;

        private static ScreenHost Mounted(ScreenKind kind, out VisualElement root)
        {
            // Без вёрстки — код-фолбэк с теми же именами; 0 — мгновенно, без порога и удержания.
            var host = new ScreenHost(null, kind, new NavigationSettings.ScreenRow());
            var layer = new VisualElement();
            host.Mount(layer);
            root = host.View.Root;
            return host;
        }

        private static void Call(ScreenHost host, string method) => typeof(ScreenHost).GetMethod(method, Private).Invoke(host, null);

        // ------------------------------------------------------------------ скрины

        [Test]
        public void Fallback_loading_follows_name_contract()
        {
            var host = Mounted(ScreenKind.Loading, out var root);

            Assert.AreEqual(DisplayStyle.None, root.style.display.value, "до показа скрыт");
            Assert.IsInstanceOf<UiRing>(root.Q(ScreenNames.Progress));
            Assert.AreEqual(DisplayStyle.None, root.Q<Label>(ScreenNames.Status).style.display.value, "статус без текста скрыт");
            host.Release();
        }

        [Test]
        public void Loading_progress_and_spin()
        {
            var host = Mounted(ScreenKind.Loading, out var root);
            var ring = root.Q<UiRing>(ScreenNames.Progress);
            var status = root.Q<Label>(ScreenNames.Status);

            host.ShowLoading(true).Forget();
            Assert.IsTrue(host.IsVisible);
            Assert.AreEqual(DisplayStyle.Flex, root.style.display.value);
            Assert.AreEqual(0.25f, ring.value, 1e-4f, "новый показ — прогресс неизвестен, четверть дуги");

            host.Tick(0.25f);
            Assert.AreEqual(90f, ring.style.rotate.value.angle.value, 1e-3f, "неизвестный прогресс крутится");

            host.SetProgress(0.6f, "Загрузка мира");
            Assert.AreEqual(0.6f, ring.value, 1e-4f);
            Assert.AreEqual(StyleKeyword.Null, ring.style.rotate.keyword, "известный прогресс не крутится");
            Assert.AreEqual(DisplayStyle.Flex, status.style.display.value);
            Assert.AreEqual("Загрузка мира", status.text);

            host.Tick(1f);
            Assert.AreEqual(StyleKeyword.Null, ring.style.rotate.keyword);

            host.HideLoading().Forget();
            Assert.IsFalse(host.IsVisible);
            Assert.AreEqual(DisplayStyle.None, root.style.display.value);
            host.Release();
        }

        [Test]
        public void Error_shows_message_and_dismisses_once()
        {
            var host = Mounted(ScreenKind.Error, out var root);
            var dismissed = 0;
            host.Dismissed = () => dismissed++;

            host.ShowError("Покупка не прошла");
            Assert.IsTrue(host.IsVisible);
            Assert.AreEqual("Покупка не прошла", root.Q<Label>(ScreenNames.Message).text);
            Assert.IsFalse(string.IsNullOrEmpty(root.Q<Button>(ScreenNames.Close).text), "подпись «Закрыть» встроенной строкой");

            Call(host, "Dismiss");
            Call(host, "Dismiss");
            Assert.AreEqual(1, dismissed);
            Assert.AreEqual(DisplayStyle.None, root.style.display.value);
            host.Release();
        }

        [Test]
        public void Critical_reboot_fires_once_and_hides_on_restart()
        {
            var host = Mounted(ScreenKind.Critical, out var root);
            var reboots = 0;
            var quits = 0;

            host.ShowCritical("Сервер недоступен", "трассировка", false, () => reboots++, () => quits++);
            Assert.AreEqual(DisplayStyle.None, root.Q<Button>(ScreenNames.Reboot).style.display.value, "без перезапуска кнопки нет");
            Assert.AreEqual(Debug.isDebugBuild ? DisplayStyle.Flex : DisplayStyle.None,
                            root.Q<Label>(ScreenNames.Details).style.display.value, "подробности — только в редакторе и dev-сборке");

            host.ShowCritical("Сервер недоступен", null, true, () => reboots++, () => quits++);
            Assert.AreEqual(DisplayStyle.Flex, root.Q<Button>(ScreenNames.Reboot).style.display.value);
            Call(host, "InvokeReboot");
            Call(host, "InvokeReboot");
            Call(host, "InvokeQuit");
            Assert.AreEqual(1, reboots, "повторное нажатие ничего не делает");
            Assert.AreEqual(0, quits, "после перезапуска выход уже не зовётся");

            host.HideNow();
            Assert.IsFalse(host.IsVisible);
            Assert.AreEqual(DisplayStyle.None, root.style.display.value);
            host.Release();
        }

        // ------------------------------------------------------------------ перезапуск

        private struct Token
        {
            public int Value;
        }

        [Test]
        public void Restart_state_carries_once_and_merges()
        {
            AppRestartState.ResetForTests();
            try
            {
                Assert.IsNull(AppRestartState.TakeLast(out var none));
                Assert.IsNull(none);

                var info = AppRestartState.Begin(RestartReason.Update, "^UPDATE", new AppCarryOver().Set(new Token { Value = 7 }));
                AppRestartState.MergeCarry(new AppCarryOver().Set("второй"));
                Assert.AreEqual(1, info.Count);

                var last = AppRestartState.TakeLast(out var carry);
                Assert.AreEqual(RestartReason.Update, last?.Reason);
                Assert.AreEqual("^UPDATE", last?.Message);
                Assert.IsTrue(carry.TryGet<Token>(out var token) && token.Value == 7);
                Assert.IsTrue(carry.TryGet<string>(out var second) && second == "второй");

                Assert.IsNull(AppRestartState.TakeLast(out _), "сведения и багаж забираются один раз");

                var next = AppRestartState.Begin(RestartReason.Server, null, null);
                Assert.AreEqual(2, next.Count, "номер растёт с запуска приложения");
                AppRestartState.TakeLast(out var empty);
                Assert.AreEqual(0, empty.Count, "без багажа — пустой, не null");
            }
            finally
            {
                AppRestartState.ResetForTests();
            }
        }

        // ------------------------------------------------------------------ генератор реестра

        private static readonly HashSet<string> ActionClasses = new(StringComparer.Ordinal)
        {
            "to-a__navigation", "to-back-page__navigation", "signal-button",
        };

        [Test]
        public void Registry_counts_action_elements_that_are_not_buttons()
        {
            const string uxml = @"<ui:UXML xmlns:ui=""UnityEngine.UIElements"" xmlns:ac=""Exerussus.AppCore.Signals"">
  <ui:VisualElement name=""dimmer"" class=""pause__dimmer to-back-page__navigation""/>
  <ui:Button name=""go"" class=""to-a__navigation""/>
  <ac:SignalButton name=""buy"" class=""signal-button""/>
  <ui:Instance template=""card"" class=""to-a__navigation""/>
  <ui:Label class=""title""/>
</ui:UXML>";

            var classes = AppRegistry.ReadActionClasses(uxml, ActionClasses, out var elements);
            Assert.AreEqual("signal-button to-a__navigation to-back-page__navigation", classes);
            Assert.AreEqual(2, elements, "затемнение и экземпляр шаблона; кнопки не считаются");
        }

        [Test]
        public void Registry_marks_broken_uxml_as_unknown()
        {
            var classes = AppRegistry.ReadActionClasses("<ui:UXML><oops", ActionClasses, out var elements);
            Assert.AreEqual(string.Empty, classes);
            Assert.AreEqual(-1, elements, "неразборчивая вёрстка — проверять все элементы");
        }
    }
}
