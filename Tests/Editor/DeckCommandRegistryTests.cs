using System;
using Exerussus.AppCore.Deck;
using NUnit.Framework;

namespace Exerussus.AppCore.Tests
{
    /// <summary>Реестр команд держит имена отсортированными без пересборки: после любых регистраций и снятий поиск верен.</summary>
    public sealed class DeckCommandRegistryTests
    {
        [Test]
        public void Search_stays_correct_after_random_changes()
        {
            var registry = new CommandRegistry();
            var random = new Random(7);
            var alive = new System.Collections.Generic.SortedSet<string>(StringComparer.OrdinalIgnoreCase);
            for (var i = 0; i < 2000; i++)
            {
                var name = "cmd." + random.Next(300);
                if (random.Next(3) == 0)
                {
                    Assert.AreEqual(alive.Remove(name), registry.Unregister(name));
                }
                else
                {
                    registry.Register(new CommandSpec(name, "", Array.Empty<ArgSpec>()), _ => { }, this);
                    alive.Add(name);
                }
            }

            Assert.AreEqual(alive.Count, registry.SortedCount);
            var at = 0;
            foreach (var name in alive)
            {
                Assert.AreEqual(name, registry.Spec(registry.SortedSlot(at)).Name);
                Assert.AreEqual(registry.SortedSlot(at), registry.Find(name.AsSpan()));
                at++;
            }

            registry.PrefixRange("cmd.1".AsSpan(), out var first, out var count);
            var expected = 0;
            foreach (var name in alive) if (name.StartsWith("cmd.1", StringComparison.OrdinalIgnoreCase)) expected++;
            Assert.AreEqual(expected, count);
            Assert.AreEqual(alive.Count, registry.UnregisterAll(this));
            Assert.AreEqual(0, registry.SortedCount);
        }
    }
}
