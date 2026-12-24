using System;
using Exerussus.AppCore.Signals;
using NUnit.Framework;
using UnityEngine.TestTools;

namespace Exerussus.AppCore.Tests
{
    /// <summary>Шина сигналов: отписка снимает ровно свою подписку, круг сигналов не роняет стек.</summary>
    public sealed class AppSignalsTests
    {
        [Test]
        public void Dispose_removes_exactly_its_own_subscription()
        {
            var order = "";
            Action<string> same = _ => order += "a";
            var first = AppSignals.Subscribe("test.signals.same", same);
            var middle = AppSignals.Subscribe("test.signals.same", _ => order += "b");
            var last = AppSignals.Subscribe("test.signals.same", same);
            try
            {
                last.Dispose();
                AppSignals.Raise("test.signals.same");
                Assert.AreEqual("ab", order, "снята последняя подписка, а не первая с тем же методом");
            }
            finally
            {
                first.Dispose();
                middle.Dispose();
                last.Dispose();
            }

            Assert.AreEqual(0, AppSignals.SubscriberCount("test.signals.same"));
        }

        [Test]
        public void Unsubscribing_inside_dispatch_does_not_call_the_removed()
        {
            var calls = 0;
            IDisposable second = null;
            var first = AppSignals.Subscribe("test.signals.inside", () => second.Dispose());
            second = AppSignals.Subscribe("test.signals.inside", () => calls++);
            AppSignals.Raise("test.signals.inside");
            first.Dispose();
            Assert.AreEqual(0, calls);
            Assert.AreEqual(0, AppSignals.SubscriberCount("test.signals.inside"));
        }

        [Test]
        public void Signals_raising_each_other_are_cut_off()
        {
            LogAssert.Expect(UnityEngine.LogType.Error, new System.Text.RegularExpressions.Regex("вложенных рассылок"));
            var a = AppSignals.Subscribe("test.signals.a", () => AppSignals.Raise("test.signals.b"));
            var b = AppSignals.Subscribe("test.signals.b", () => AppSignals.Raise("test.signals.a"));
            try { Assert.DoesNotThrow(() => AppSignals.Raise("test.signals.a")); }
            finally
            {
                a.Dispose();
                b.Dispose();
            }
        }

        [Test]
        public void Signal_after_a_cut_circle_is_delivered()
        {
            LogAssert.Expect(UnityEngine.LogType.Error, new System.Text.RegularExpressions.Regex("вложенных рассылок"));
            var closed = 0;
            var loop = AppSignals.Subscribe("test.signals.loop", () => AppSignals.Raise("test.signals.loop"));
            var close = AppSignals.Subscribe("test.signals.close", () => closed++);
            var click = AppSignals.Subscribe("test.signals.click", () =>
            {
                AppSignals.Raise("test.signals.loop");
                AppSignals.Raise("test.signals.close");
            });
            try { AppSignals.Raise("test.signals.click"); }
            finally
            {
                loop.Dispose();
                close.Dispose();
                click.Dispose();
            }

            Assert.AreEqual(1, closed);
        }
    }
}
