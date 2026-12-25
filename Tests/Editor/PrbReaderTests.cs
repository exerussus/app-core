using Exerussus.AppCore.Deck;
using NUnit.Framework;

namespace Exerussus.AppCore.Tests
{
    /// <summary>Чтение PRB: время из дельт и абсолютных кадров, словарь, экранирование, фильтры, вывод.</summary>
    public sealed class PrbReaderTests
    {
        private const string Sample =
            "#prb 1 app=My\\sGame v=0.4.2 plat=WindowsEditor run=20261201-0205\n" +
            "@a ai.bot:act act arg\n" +
            "@b combat.hits:hit src dst dmg.2 crit\n" +
            ">100 1600\n" +
            "$1=fireball\n" +
            "a cast $1\n" +
            "b 7 12 34.5 1\n" +
            ">3 50\n" +
            "b 7 12 30 0\n" +
            "! bot lost target\n" +
            ">=500 9000\n" +
            "a say hello\\sworld\n" +
            "b 7 - 1 0\n";

        [Test]
        public void ParsesTimeSymbolsAndEscapes()
        {
            PrbFile file = PrbFile.Parse(Sample);

            Assert.AreEqual("My Game", file.Header["app"]);
            Assert.AreEqual(new[] { "src", "dst", "dmg", "crit" }, file.Schemas["b"].Columns);
            Assert.AreEqual(6, file.Rows.Count);

            Assert.AreEqual("fireball", file.Rows[0].Values[1]);
            Assert.AreEqual(100, file.Rows[0].Frame);
            Assert.AreEqual(103, file.Rows[2].Frame);
            Assert.AreEqual(1650, file.Rows[2].Ms);
            Assert.IsTrue(file.Rows[3].IsNote);
            Assert.AreEqual("bot lost target", file.Rows[3].Values[0]);
            Assert.AreEqual(500, file.Rows[4].Frame);
            Assert.AreEqual("hello world", file.Rows[4].Values[1]);
            Assert.IsNull(file.Rows[5].Values[1]);
        }

        [Test]
        public void SelectsByTagAndWhere()
        {
            PrbFile file = PrbFile.Parse(Sample);

            Assert.AreEqual(3, file.Select(file.ResolveTags("combat.hits"), null, 0).Count);
            Assert.AreEqual(2, file.Select(file.ResolveTags("hit"), "dst=12", 0).Count);
            Assert.AreEqual(1, file.Select(file.ResolveTags("b"), null, 1).Count);
        }

        [Test]
        public void JsonKeepsNumbersAsNumbers()
        {
            PrbFile file = PrbFile.Parse(Sample);
            string json = file.ToJson(file.Select(file.ResolveTags("hit"), null, 1));

            StringAssert.Contains("\"t\":\"hit\"", json);
            StringAssert.Contains("\"dst\":null", json);
            StringAssert.Contains("\"dmg\":1", json);
        }

        [Test]
        public void PrbOutputRoundTrips()
        {
            PrbFile file = PrbFile.Parse(Sample);
            PrbFile again = PrbFile.Parse(file.ToPrb(file.Rows));

            Assert.AreEqual(file.Rows.Count, again.Rows.Count);
            for (var i = 0; i < file.Rows.Count; i++)
            {
                Assert.AreEqual(file.Rows[i].Frame, again.Rows[i].Frame);
                Assert.AreEqual(file.Rows[i].Ms, again.Rows[i].Ms);
                Assert.AreEqual(file.Rows[i].Values, again.Rows[i].Values);
            }
        }

        [Test]
        public void EscapeRoundTrips()
        {
            foreach (string value in new[] { "a b", "$x", "-", "c:\\path", "line\nnext", "тест слово" })
                Assert.AreEqual(value, PrbFile.Unescape(PrbFile.Escape(value)));
        }

        [Test]
        public void Dropped_is_not_a_row_and_survives_rewriting()
        {
            PrbFile file = PrbFile.Parse("#prb 1 app=x\n@a t:r v\n! dropped 7\n>=900 5000\na 1\n");
            Assert.AreEqual(7, file.Dropped);
            Assert.AreEqual(1, file.Rows.Count);
            Assert.AreEqual(900, file.Rows[0].Frame);
            Assert.AreEqual(7, PrbFile.Parse(file.ToPrb(file.Rows)).Dropped);
        }

        [Test]
        public void Absolute_frame_without_tick_means_no_tick()
        {
            PrbFile file = PrbFile.Parse("#prb 1 app=x\n@a t:r v\n>1 10 500\na 1\n>=2 20\na 2\n>=3 30 700\na 3\n");
            Assert.AreEqual(500, file.Rows[0].Tick);
            Assert.AreEqual(-1, file.Rows[1].Tick);
            Assert.AreEqual(700, file.Rows[2].Tick);

            PrbFile again = PrbFile.Parse(file.ToPrb(file.Rows));
            Assert.AreEqual(-1, again.Rows[1].Tick);
            Assert.AreEqual(700, again.Rows[2].Tick);
        }

        [Test]
        public void Torn_last_row_is_marked_not_returned()
        {
            PrbFile file = PrbFile.Parse("#prb 1 app=x\n@a t:r x y dmg\n>1 10\na 1 2 3\na 7 12");
            Assert.IsTrue(file.Truncated);
            Assert.AreEqual(1, file.Rows.Count);
            Assert.IsFalse(PrbFile.Parse("@a t:r x\n>1 10\na 1").Truncated);
        }
    }
}
