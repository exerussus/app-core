using System;
using System.Collections.Generic;
using Exerussus.AppCore.Localization;
using NUnit.Framework;
using UnityEngine.UIElements;

namespace Exerussus.AppCore.Tests
{
    /// <summary>Плоский биндер: записи, хэндлы, смена языка вне панели, подписки процессора.</summary>
    public sealed class LocBinderTests
    {
        private const string Table = @"@language ru Русский
@language en English

TEST_HELLO
    ru: Привет
    en: Hello

TEST_PIECES
    ru: {0} шт.
    en: {0} pcs
";

        private readonly object _owner = new();

        [SetUp]
        public void SetUp()
        {
            Loc.ResetForTests();
            Loc.OverrideEnabled(true);
            Assert.IsTrue(Loc.AddLayerFromText("test", Table, LocSource.Project, _owner));
            Loc.UseLanguageForTests("ru");
        }

        [TearDown]
        public void TearDown() => Loc.ResetForTests();

        [Test]
        public void Tree_is_translated_and_follows_language_off_panel()
        {
            var root = new VisualElement();
            var label = new Label("^TEST_HELLO");
            root.Add(label);

            var binder = new LocBinder();
            binder.BindTree(root);
            Assert.AreEqual("Привет", label.text);
            Assert.AreEqual(1, binder.BoundCount);

            // Элемент не на панели: обычный текст всё равно пересобирается на новом языке.
            Loc.UseLanguageForTests("en");
            Assert.AreEqual("Hello", label.text);
            binder.Dispose();
        }

        [Test]
        public void Positional_set_updates_only_on_change()
        {
            var label = new Label();
            var binder = new LocBinder();

            binder.Set(label, "^TEST_PIECES", 3);
            Assert.AreEqual("3 шт.", label.text);

            label.text = "чужое";   // тот же аргумент — запись не трогается
            binder.Set(label, "^TEST_PIECES", 3);
            Assert.AreEqual("чужое", label.text);

            binder.Set(label, "^TEST_PIECES", 4);
            Assert.AreEqual("4 шт.", label.text);

            Loc.UseLanguageForTests("en");
            Assert.AreEqual("4 pcs", label.text);
            binder.Dispose();
        }

        [Test]
        public void Raw_text_releases_binding()
        {
            var label = new Label();
            var binder = new LocBinder();
            binder.Set(label, "^TEST_HELLO");
            Assert.AreEqual(1, binder.BoundCount);

            binder.SetRaw(label, "как есть");
            Assert.AreEqual(0, binder.BoundCount);

            Loc.UseLanguageForTests("en");
            Assert.AreEqual("как есть", label.text);
            binder.Dispose();
        }

        [Test]
        public void Many_entries_switch_to_index_and_stay_consistent()
        {
            var binder = new LocBinder();
            var labels = new List<Label>();
            for (var i = 0; i < 40; i++)
            {
                var label = new Label();
                labels.Add(label);
                binder.Set(label, "^TEST_PIECES", i);
            }

            Assert.AreEqual(40, binder.BoundCount);

            binder.Set(labels[35], "^TEST_PIECES", 35);   // тот же — без новой записи
            Assert.AreEqual(40, binder.BoundCount);

            binder.Release(labels[10]);
            Assert.AreEqual(39, binder.BoundCount);

            // Освобождённое место переиспользуется: массив не растёт.
            var slots = binder.SlotCount;
            var extra = new Label();
            binder.Set(extra, "^TEST_HELLO");
            Assert.AreEqual(40, binder.BoundCount);
            Assert.AreEqual(slots, binder.SlotCount, "новая запись встала на освобождённое место");

            Loc.UseLanguageForTests("en");
            Assert.AreEqual("35 pcs", labels[35].text);
            Assert.AreEqual("Hello", extra.text);
            Assert.AreEqual("10 шт.", labels[10].text, "отвязанный элемент язык не меняет");
            binder.Dispose();
        }

        [Test]
        public void Handle_goes_stale_after_release_and_clear()
        {
            var processor = new TrackingProcessor();
            var binder = new LocBinder(null, processor);
            var label = new Label();

            binder.Set(label, "Счёт: $");
            Assert.AreEqual("Счёт: 7", label.text);
            var handle = processor.Last;
            Assert.IsTrue(handle.IsValid);
            Assert.AreSame(label, handle.Element);

            binder.Release(label);
            Assert.IsFalse(handle.IsValid);
            Assert.IsNull(handle.Element);
            Assert.DoesNotThrow(() => handle.Invalidate());

            // Новая запись на том же месте старым хэндлом не задевается.
            var other = new Label();
            binder.Set(other, "Ещё: $");
            Assert.IsFalse(handle.IsValid);

            var current = processor.Last;
            binder.Clear();
            Assert.IsFalse(current.IsValid);
            binder.Dispose();
        }

        [Test]
        public void Tracked_subscriptions_are_dropped_for_element_off_panel()
        {
            var processor = new TrackingProcessor();
            var binder = new LocBinder(null, processor);
            var label = new Label();

            // Элемент вне панели: разбор подписался, но подписка снята до прицепления.
            binder.Set(label, "Счёт: $");
            Assert.AreEqual(1, processor.Tracked);
            Assert.AreEqual(1, processor.Disposed);

            // Подписка вне разбора не принимается.
            var late = new Sub(processor);
            processor.Last.Track(late);
            Assert.AreEqual(2, processor.Disposed);
            binder.Dispose();
        }

        [Test]
        public void Release_from_subscription_dispose_is_safe()
        {
            var processor = new TrackingProcessor();
            var binder = new LocBinder(null, processor);
            var label = new Label();

            // Подписка при снятии сама отвязывает элемент: элемент вне панели, запись засыпает прямо в Set, и Dispose
            // подписки заходит в биндер посреди сборки.
            processor.OnDispose = () => binder.Release(label);
            Assert.DoesNotThrow(() => binder.Set(label, "Счёт: $"));
            Assert.AreEqual(0, binder.BoundCount);
            binder.Release(label);
            Assert.AreEqual(0, binder.BoundCount, "повторное освобождение ничего не меняет");

            processor.OnDispose = null;
            var other = new Label();
            binder.Set(other, "^TEST_HELLO");
            Assert.AreEqual(1, binder.BoundCount, "свободный список цел после повторного входа");
            Assert.AreEqual("Привет", other.text);
            binder.Dispose();
        }

        [Test]
        public void Handles_compare_by_entry()
        {
            var processor = new TrackingProcessor();
            var binder = new LocBinder(null, processor);
            var label = new Label();

            binder.Set(label, "Счёт: $");
            var first = processor.Last;
            var list = new List<LocBinding> { first };
            Assert.IsTrue(list.Contains(processor.Last));
            Assert.IsTrue(list.Remove(first));

            binder.Release(label);
            binder.Set(label, "Счёт: $");
            Assert.IsFalse(first.Equals(processor.Last), "новая запись на том же месте — другой хэндл");
            binder.Dispose();
        }

        private sealed class TrackingProcessor : ILocTextProcessor
        {
            public LocBinding Last;
            public int Tracked;
            public int Disposed;
            public Action OnDispose;

            public bool Wants(string template) => template != null && template.Contains("$");

            public object Prepare(string text, LocBinding binding)
            {
                Last = binding;
                if (!text.Contains("$")) return null;
                Assert.IsTrue(binding.IsTracking);
                Tracked++;
                binding.Track(new Sub(this));
                return text;
            }

            public string Build(object state, LocBinding binding) => ((string)state).Replace("$", "7");
        }

        private sealed class Sub : IDisposable
        {
            private readonly TrackingProcessor _owner;
            private bool _disposed;
            public Sub(TrackingProcessor owner) => _owner = owner;

            public void Dispose()
            {
                if (_disposed) return;
                _disposed = true;
                _owner.Disposed++;
                _owner.OnDispose?.Invoke();
            }
        }
    }
}
