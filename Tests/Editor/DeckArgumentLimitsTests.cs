using Exerussus.AppCore.Deck;
using NUnit.Framework;

namespace Exerussus.AppCore.Tests
{
    /// <summary>Аргументы команд не превращаются молча в другое значение: числа вне границ, цель, кавычки.</summary>
    public sealed class DeckArgumentLimitsTests
    {
        private readonly object _owner = new object();
        private string _got;

        [SetUp]
        public void SetUp()
        {
            _got = null;
            AppDeck.Command("test.int").Args("count:int").Run(ctx => _got = ctx.GetInt("count").ToString()).Register(_owner);
            AppDeck.Command("test.float").Args("v:float").Run(ctx => _got = ctx.GetFloat("v").ToString("0.#")).Register(_owner);
            AppDeck.Command("test.path").Args("path:string").Run(ctx => _got = ctx.GetString("path")).Register(_owner);
            AppDeck.Command("test.target").Args("who:target").Run(ctx => _got = ctx.GetTarget("who").IsValid + "|" + ctx.GetString("who")).Register(_owner);
        }

        [TearDown]
        public void TearDown() => AppDeck.UnregisterAll(_owner);

        [TestCase("3000000000")]
        [TestCase("1e30")]
        [TestCase("99999999999999999999")]
        public void Int_out_of_range_is_an_error(string value)
        {
            Assert.IsFalse(AppDeck.ExecuteCaptured("test.int " + value, out var output));
            Assert.IsNull(_got);
            StringAssert.Contains("count", output);
        }

        [TestCase("NaN")]
        [TestCase("1e999")]
        [TestCase("1e39")]
        public void Float_must_be_finite(string value)
        {
            Assert.IsFalse(AppDeck.ExecuteCaptured("test.float " + value, out _));
            Assert.IsNull(_got);
        }

        [Test]
        public void Backslash_in_quotes_escapes_only_quote_and_itself()
        {
            Assert.IsTrue(AppDeck.ExecuteCaptured("test.path \"C:\\Users\\my docs\"", out _));
            Assert.AreEqual("C:\\Users\\my docs", _got);
            Assert.IsTrue(AppDeck.ExecuteCaptured("test.path \"a\\\"b\\\\c\"", out _));
            Assert.AreEqual("a\"b\\c", _got);
        }

        [Test]
        public void Only_single_dollar_is_the_selected_target()
        {
            Assert.IsTrue(AppDeck.ExecuteCaptured("test.target $hero", out _));
            Assert.AreEqual("False|$hero", _got);
        }
    }
}
