using Exerussus.AppCore.Editor.Build;
using NUnit.Framework;

namespace Exerussus.AppCore.Tests
{
    /// <summary>Шаг «Публикация на proto-host»: имена, аргументы командной строки, ответы ph --json.</summary>
    public sealed class ProtoHostCliTests
    {
        [TestCase("plain", "plain")]
        [TestCase("", "\"\"")]
        [TestCase(@"C:\My Game\Web", "\"C:\\My Game\\Web\"")]
        [TestCase(@"C:\My Game\", "\"C:\\My Game\\\\\"")]
        [TestCase("a\"b", "\"a\\\"b\"")]
        public void QuotesArguments(string arg, string expected) => Assert.AreEqual(expected, ProtoHostCli.Quote(arg));

        [Test]
        public void ChecksNames()
        {
            Assert.IsTrue(ProtoHostCli.IsServer("s1"));
            Assert.IsFalse(ProtoHostCli.IsServer(""));
            Assert.IsFalse(ProtoHostCli.IsServer("s1 --yes"));
            Assert.IsTrue(ProtoHostCli.IsSite("my-game"));
            Assert.IsFalse(ProtoHostCli.IsSite("My_Game"));
            Assert.IsFalse(ProtoHostCli.IsSite("-s"));
        }

        [Test]
        public void ReadsPublishAnswer()
        {
            var answer = ProtoHostCli.ParsePublish(
                "{\n \"bytes\": 72000000, \"files\": 17, \"sentBytes\": 1024, \"sentFiles\": 2,\n" +
                " \"site\": { \"id\": \"game\", \"release\": 3, \"domainUrls\": [\"https://game.example/\"], \"releases\": [{ \"release\": 3 }] } }");
            Assert.AreEqual(3, answer.site.release);
            Assert.AreEqual(2, answer.sentFiles);
            Assert.AreEqual("https://game.example/", answer.site.domainUrls[0]);
            Assert.IsNull(ProtoHostCli.ParsePublish("ошибка"));
            Assert.IsNull(ProtoHostCli.ParsePublish("{}"));
        }

        [Test]
        public void ReadsErrors()
        {
            Assert.AreEqual("нет сервера", ProtoHostCli.ErrorText("{ \"error\": \"нет сервера\", \"code\": 1 }", 1));
            Assert.AreEqual("ph: код 255", ProtoHostCli.ErrorText("", 255));
            Assert.AreEqual("ssh: timeout", ProtoHostCli.ErrorText("ssh: timeout\n", 1));
        }
    }
}
