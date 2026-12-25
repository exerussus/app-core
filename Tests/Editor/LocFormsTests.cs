using Exerussus.AppCore.Localization;
using NUnit.Framework;
using UnityEngine.TestTools;

namespace Exerussus.AppCore.Tests
{
    /// <summary>Формы числа по цепочке языков, буквальные скобки без аргументов, предел ключей вне таблицы.</summary>
    public sealed class LocFormsTests
    {
        private const string Table = @"@language en English
@language ru Русский

TEST_FILES
    en: {0} files
    en.one: {0} file

TEST_HINT
    en: Press {{E}}
    ru: Нажмите {{E}}
";

        [SetUp]
        public void SetUp()
        {
            Loc.ResetForTests();
            Loc.OverrideEnabled(true);
            Assert.IsTrue(Loc.AddLayerFromText("test.forms", Table, LocSource.Project, this));
            Loc.UseLanguageForTests("ru");
        }

        [TearDown]
        public void TearDown() => Loc.ResetForTests();

        [Test]
        public void Untranslated_plural_uses_rules_of_its_own_language()
        {
            Assert.AreEqual("1 file", Loc.Plural("^TEST_FILES", 1));
            Assert.AreEqual("2 files", Loc.Plural("^TEST_FILES", 2));
            Assert.AreEqual("21 files", Loc.Plural("^TEST_FILES", 21));
        }

        [Test]
        public void Doubled_braces_are_literal_without_arguments()
        {
            Assert.AreEqual("Нажмите {E}", Loc.Get("^TEST_HINT"));
            Assert.AreEqual("Нажмите {E}", Loc.GetKey("TEST_HINT"));
        }

        [Test]
        public void Keys_outside_the_table_stay_correct_after_the_cache_is_trimmed()
        {
            LogAssert.ignoreFailingMessages = true;
            Assert.IsTrue(Loc.AddResolver("test.forms", (string key, string language, out string text) =>
            {
                text = key.StartsWith("item.") ? "имя " + key : null;
                return text != null;
            }, this));

            for (var i = 0; i < 10000; i++) Assert.AreEqual("имя item." + i, Loc.GetKey("item." + i));
            Assert.AreEqual("имя item.1", Loc.GetKey("item.1"));
            Assert.AreEqual("Нажмите {E}", Loc.GetKey("TEST_HINT"));
        }

        [Test]
        public void Nested_braces_stay_paired()
        {
            Assert.IsTrue(Loc.AddLayerFromText("test.nested", "TEST_NESTED\n    ru: {cost:{0}} и {{x}}\n", LocSource.Project, this));
            Assert.AreEqual("{cost:{0}} и {x}", Loc.Get("^TEST_NESTED"));
            Assert.AreEqual("{cost:{0}} и {{x}}", Loc.Pattern("^TEST_NESTED"));
        }

        [Test]
        public void Decoration_receives_the_pattern()
        {
            Assert.IsTrue(Loc.AddLayerFromText("test.decor", "TEST_DECOR\n    ru: {{E}} {0}\n", LocSource.Project, this));
            var label = new UnityEngine.UIElements.Label();
            var binder = new LocBinder();
            binder.Set(label, "^TEST_DECOR", s => string.Format(s, 9));
            Assert.AreEqual("{E} 9", label.text);
            binder.Set(label, "^TEST_HINT", s => "<b>" + s + "</b>");
            Assert.AreEqual("<b>Нажмите {E}</b>", label.text);
            binder.Dispose();
        }

        [Test]
        public void Mod_does_not_change_plural_rule_even_when_header_is_empty()
        {
            LogAssert.ignoreFailingMessages = true;
            Assert.IsTrue(Loc.AddLayerFromText("test.ru", "TEST_RU\n    ru.one: файл\n    ru.few: файла\n    ru: файлов\n", LocSource.Project, this));
            Assert.IsTrue(Loc.AddLayerFromText("test.mod", "@language ru Русский plural=none\n\nMOD_KEY\n    ru: x\n", LocSource.Mod, this));
            Assert.AreEqual("файл", Loc.Plural("^TEST_RU", 1));
            Assert.AreEqual("файла", Loc.Plural("^TEST_RU", 2));
        }
    }
}
