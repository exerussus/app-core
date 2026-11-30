using System.Globalization;
using Exerussus.AppCore.Deck;
using NUnit.Framework;

namespace Exerussus.AppCore.Tests
{
    /// <summary>Именованные аргументы команд: после позиционных, как в Python; кавычки после «=»; ошибки.</summary>
    public sealed class DeckNamedArgsTests
    {
        private readonly object _owner = new object();
        private string _got;

        [SetUp]
        public void SetUp()
        {
            _got = null;
            AppDeck.Command("test.named")
                   .Args("who:string speed:float=1 mode:fast|slow=slow note?:rest")
                   .Run(ctx => _got = $"{ctx.GetString("who")}|{ctx.GetFloat("speed").ToString(CultureInfo.InvariantCulture)}|{ctx.GetString("mode")}|{ctx.GetString("note")}")
                   .Register(_owner);
        }

        [TearDown]
        public void TearDown() => AppDeck.UnregisterAll(_owner);

        [Test]
        public void PositionalOnly()
        {
            Assert.IsTrue(AppDeck.ExecuteCaptured("test.named me 2 fast", out _));
            Assert.AreEqual("me|2|fast|", _got);
        }

        [Test]
        public void NamedAfterPositional()
        {
            Assert.IsTrue(AppDeck.ExecuteCaptured("test.named me mode=fast", out _));
            Assert.AreEqual("me|1|fast|", _got);
        }

        [Test]
        public void NamedInAnyOrderAndQuoted()
        {
            Assert.IsTrue(AppDeck.ExecuteCaptured("test.named note=\"a b; c\" who=bot speed=0.5", out _));
            Assert.AreEqual("bot|0.5|slow|a b; c", _got);
        }

        [Test]
        public void PositionalAfterNamedFails()
        {
            Assert.IsFalse(AppDeck.ExecuteCaptured("test.named who=me 2", out _));
            Assert.IsNull(_got);
        }

        [Test]
        public void SameArgumentTwiceFails()
        {
            Assert.IsFalse(AppDeck.ExecuteCaptured("test.named me who=bot", out _));
            Assert.IsNull(_got);
        }

        [Test]
        public void UnknownNameIsPositionalValue()
        {
            Assert.IsTrue(AppDeck.ExecuteCaptured("test.named x=1", out _));
            Assert.AreEqual("x=1|1|slow|", _got);
        }
    }
}
