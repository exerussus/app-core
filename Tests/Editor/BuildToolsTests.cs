using System.Collections.Generic;
using Exerussus.AppCore.Editor.Build;
using NUnit.Framework;

namespace Exerussus.AppCore.Tests
{
    /// <summary>Строка процесса и номера сборок iOS.</summary>
    public sealed class BuildToolsTests
    {
        [TestCase("plain", "plain")]
        [TestCase("", "\"\"")]
        [TestCase("a b", "\"a b\"")]
        [TestCase("C:\\dir with space\\", "\"C:\\dir with space\\\\\"")]
        [TestCase("say \"hi\"", "\"say \\\"hi\\\"\"")]
        public void Windows_quoting(string arg, string expected) => Assert.AreEqual(expected, CommandLine.Quote(arg));

        [Test]
        public void Shell_quoting_expands_nothing() => Assert.AreEqual("'a'\\''b $HOME'", CommandLine.QuoteShell("a'b $HOME"));

        [TestCase("1.2.9", "1.2.10", -1)]
        [TestCase("1.2", "1.2.1", -1)]
        [TestCase("20261225001", "7", 1)]
        [TestCase("abc", "1", -1)]
        public void Ios_builds_compare_by_parts(string a, string b, int sign) =>
            Assert.AreEqual(sign, System.Math.Sign(VersionBumper.CompareIosBuild(a, b)));

        [TestCase("", "1")]
        [TestCase("7", "8")]
        [TestCase("1.2.17", "1.2.18")]
        [TestCase("20261225001", "20261225002")]
        [TestCase("1.2b", null)]
        public void Ios_next_build(string build, string next) => Assert.AreEqual(next, VersionBumper.NextIosBuild(build));

        [Test]
        public void Ios_oldest_carrier_does_not_win()
        {
            var carriers = new List<VersionCarrier> { new VersionCarrier { IosBuild = "1.2.9" }, new VersionCarrier { IosBuild = "1.2.10" } };
            Assert.AreEqual("1.2.10", VersionBumper.IosBuild(carriers));
        }
    }
}
