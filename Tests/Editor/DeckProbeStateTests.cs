using System;
using Exerussus.AppCore.Deck;
using NUnit.Framework;
using UnityEngine;

namespace Exerussus.AppCore.Tests
{
    /// <summary>Включение проб: опечатка не останавливает работающую, отказ при входе в скоуп не стирает память.</summary>
    public sealed class DeckProbeStateTests
    {
        private const string MemoryKey = "AppCore.Probes.Memory";
        private const string Scope = "test.scope";

        private sealed class Bot : IProbe
        {
            public bool Refuse;
            public int Disabled;
            public Action OnDisable;
            public string Id => "test.bot";
            public string Purpose => "";
            public string Signature => "aggr:float=1";
            public void Enable(CommandContext args) { if (Refuse) args.Error("нет героя"); }
            public void Disable() { Disabled++; OnDisable?.Invoke(); }
        }

        private readonly object _owner = new object();
        private string _saved;
        private Bot _bot;

        [SetUp]
        public void SetUp()
        {
            _saved = PlayerPrefs.GetString(MemoryKey, null);
            _bot = new Bot();
            Probes.Register(_bot, _owner, Scope);
            Probes.Enter(Scope, _owner);
        }

        [TearDown]
        public void TearDown()
        {
            ProbeRegistry.DisableById(_bot.Id);
            Probes.Exit(_owner);
            Probes.Unregister(_owner);
            if (string.IsNullOrEmpty(_saved)) PlayerPrefs.DeleteKey(MemoryKey);
            else PlayerPrefs.SetString(MemoryKey, _saved);
        }

        [Test]
        public void Typo_keeps_the_running_probe()
        {
            Assert.IsTrue(ProbeRegistry.EnableById(_bot.Id, "0.7", false));
            Assert.IsFalse(ProbeRegistry.EnableById(_bot.Id, "abc", false));
            Assert.IsTrue(ProbeRegistry.IsEnabled(_bot.Id));
            Assert.AreEqual(0, _bot.Disabled);
        }

        [Test]
        public void Refusal_on_scope_enter_does_not_forget()
        {
            Assert.IsTrue(ProbeRegistry.EnableById(_bot.Id, "0.7", false));
            Probes.Exit(_owner);
            _bot.Refuse = true;
            Probes.Enter(Scope, _owner);
            Assert.IsFalse(ProbeRegistry.IsEnabled(_bot.Id));

            Probes.Exit(_owner);
            _bot.Refuse = false;
            Probes.Enter(Scope, _owner);
            Assert.IsTrue(ProbeRegistry.IsEnabled(_bot.Id));
        }

        [Test]
        public void Disable_may_unregister_probes()
        {
            Assert.IsTrue(ProbeRegistry.EnableById(_bot.Id, null, false));
            _bot.OnDisable = () => Probes.Unregister(_owner);
            Assert.DoesNotThrow(() => Probes.Exit(_owner));
            Assert.AreEqual(1, _bot.Disabled);
        }
    }
}
