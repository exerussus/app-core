using System.Collections.Generic;
using System.Linq;
using Exerussus.AppCore.Editor;
using Exerussus.AppCore.Navigation;
using Exerussus.AppCore.Views;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.UIElements;

namespace Exerussus.AppCore.Tests
{
    /// <summary>Платформы интерфейса: отбор вью раннером, id по сборкам и правила разделения.</summary>
    public sealed class PlatformTests
    {
        private NavigationSettings _s;
        private VisualTreeAsset _tree;

        [SetUp]
        public void SetUp()
        {
            _tree = ScriptableObject.CreateInstance<VisualTreeAsset>();
            _s = ScriptableObject.CreateInstance<NavigationSettings>();
            _s.EditorSetPages(new[]
            {
                new NavigationSettings.PageRow { Id = "world", Tree = _tree, Platform = "desktop" },
                new NavigationSettings.PageRow { Id = "world_mobile", Tree = _tree, Platform = "mobile" },
                new NavigationSettings.PageRow { Id = "login", Tree = _tree },
            });
            _s.EditorSetPopups(new[]
            {
                new NavigationSettings.PopupRow { Id = "squad", Tree = _tree, Platform = "desktop" },
                new NavigationSettings.PopupRow { Id = "squad_mobile", Tree = _tree, Platform = "mobile" },
            });
            _s.EditorSetFragments(new[]
            {
                new NavigationSettings.FragmentRow { Id = "admin", Tree = _tree, OwnerKind = ViewKind.Page, Owner = "world", Platform = "desktop" },
            });
            Platforms(false);
            _s.EditorSetEntries(AppNavigation.BuildEntries(_s));
        }

        [TearDown]
        public void TearDown()
        {
            Object.DestroyImmediate(_s);
            Object.DestroyImmediate(_tree);
        }

        private void Platforms(bool required) => _s.EditorSetPlatforms(new[]
        {
            new NavigationSettings.PlatformRow { Id = "desktop", Assembly = "Game.Desktop" },
            new NavigationSettings.PlatformRow { Id = "mobile", Assembly = "Game.Mobile" },
        }, required);

        private ViewTable Table(string platform)
        {
            var table = ViewTable.Build(_s, platform, out var error);
            Assert.IsNotNull(table, error);
            return table;
        }

        // ------------------------------------------------------------------ раннер

        [Test]
        public void Table_HidesOtherPlatform_AndKeepsNumbers()
        {
            var t = Table("mobile");
            Assert.IsFalse(t.TryFind(ViewKind.Page, "world", out _));
            Assert.IsTrue(t.TryFind(ViewKind.Page, "world_mobile", out var at));
            Assert.AreEqual(1, at);
            Assert.AreEqual(-1, t.SlotOf(new PageId(1)), "id чужой страницы");
            Assert.AreEqual(1, t.SlotOf(new PageId(2)));
            Assert.IsTrue(t.TryFind(ViewKind.Page, "login", out _), "общая видна всем");
            Assert.AreEqual(-1, t.SlotOf(new PopupId(1)));
            Assert.AreEqual(-1, t.SlotOf(new FragmentId(1)));
            Assert.IsNull(t.Trees[0]);
        }

        [Test]
        public void Table_StartPage_IsFirstOfPlatform()
        {
            Assert.AreEqual(0, Table("desktop").FirstPage());
            Assert.AreEqual(1, Table("mobile").FirstPage());
            Assert.AreEqual(0, Table("").FirstPage());
            Assert.AreEqual("world_mobile", AppPlatforms.FirstPage(_s, "mobile"), "подсказки считают так же, как раннер");

            _s.EditorSetIds(ViewKind.Page, new[] { "login", "world", "world_mobile" });
            Assert.AreEqual(0, Table("mobile").FirstPage(), "общая раньше своей");
            Assert.AreEqual("login", AppPlatforms.FirstPage(_s, "mobile"));
        }

        [Test]
        public void Table_UnknownPlatformOfView_IsLoud()
        {
            _s.EditorSetPopups(new[] { new NavigationSettings.PopupRow { Id = "squad", Tree = _tree, Platform = "dekstop" } });
            UnityEngine.TestTools.LogAssert.Expect(LogType.Error, new System.Text.RegularExpressions.Regex("dekstop"));
            Assert.IsFalse(Table("desktop").TryFind(ViewKind.Popup, "squad", out _));
        }

        [Test]
        public void Table_WithoutPlatform_SeesAll_UnlessRequired()
        {
            var t = Table("");
            Assert.IsTrue(t.TryFind(ViewKind.Page, "world", out _));
            Assert.IsTrue(t.TryFind(ViewKind.Page, "world_mobile", out _));

            Platforms(true);
            Assert.IsNull(ViewTable.Build(_s, "", out var error));
            Assert.IsNotNull(error);
            Assert.IsNull(ViewTable.Build(_s, "tablet", out _), "неизвестная платформа");
        }

        // ------------------------------------------------------------------ реестр и id

        [Test]
        public void Registry_KeepsPlatform_WhenIdsChange()
        {
            _s.EditorSetIds(ViewKind.Page, new[] { "login", "world_phone", "world" }, new Dictionary<string, string> { ["world_phone"] = "world_mobile" });
            Assert.AreEqual("", _s.PlatformOf(ViewKind.Page, 0));
            Assert.AreEqual("mobile", _s.PlatformOf(ViewKind.Page, 1));
            Assert.AreEqual("desktop", _s.PlatformOf(ViewKind.Page, 2));
        }

        [Test]
        public void Targets_AreSplit_WithRegistryNumbers()
        {
            var common = AppNavigation.BuildNavTargets(_s);
            StringAssert.IsMatch(@"class NavTargets\s", common);
            StringAssert.Contains("Login_Page = new PageId(3)", common);
            StringAssert.DoesNotContain("World", common);

            var mobile = AppNavigation.BuildNavTargets(_s, "mobile");
            StringAssert.Contains("class NavTargetsMobile", mobile);
            StringAssert.Contains("WorldMobile_Page = new PageId(2)", mobile);
            StringAssert.Contains("SquadMobile_Popup = new PopupId(2)", mobile);
            StringAssert.DoesNotContain("World_Page", mobile);
            StringAssert.DoesNotContain("Login_Page", mobile);
        }

        // ------------------------------------------------------------------ правила

        private static AsmdefMap Map(params (string name, string[] refs, bool gated)[] assemblies)
        {
            var map = new AsmdefMap();
            foreach (var (name, refs, gated) in assemblies)
            {
                var entry = new AsmdefMap.Entry { Name = name, Path = "Assets/" + name + "/" + name + ".asmdef" };
                entry.References.AddRange(refs);
                if (gated) entry.Constraints.Add("UNITY_EDITOR || " + name.Replace('.', '_'));
                map.Add(entry);
            }

            return map;
        }

        private static AsmdefMap GoodMap() => Map(
            ("Game", new string[0], false),
            ("Game.Desktop", new[] { "Game" }, true),
            ("Game.Mobile", new[] { "Game" }, true),
            ("Game.Admin", new[] { "Game", "Game.Desktop" }, true));

        private static AppPlatforms.ViewFact View(ViewKind kind, string id, string platform, string assembly) =>
            new() { Kind = kind, Id = id, Platform = platform, Assembly = assembly, HasController = assembly != null };

        private List<string> Check(AsmdefMap map, params AppPlatforms.ViewFact[] views)
        {
            var issues = new List<string>();
            AppPlatforms.CheckRules(_s, map, "Game", views.ToList(), issues);
            return issues;
        }

        [Test]
        public void Rules_GoodLayout_IsClean()
        {
            var admin = View(ViewKind.Fragment, "admin", "desktop", "Game.Admin");
            admin.LinkLabel = "владелец «world»";
            admin.LinkPlatform = "desktop";
            CollectionAssert.IsEmpty(Check(GoodMap(),
                View(ViewKind.Page, "world", "desktop", "Game.Desktop"),
                View(ViewKind.Page, "world_mobile", "mobile", "Game.Mobile"),
                View(ViewKind.Page, "login", "", "Game"), admin));
        }

        [Test]
        public void Rules_ControllerInWrongAssembly()
        {
            Assert.AreEqual(1, Check(GoodMap(), View(ViewKind.Page, "world", "desktop", "Game")).Count, "код в общей сборке");
            Assert.AreEqual(2, Check(GoodMap(), View(ViewKind.Page, "world", "desktop", "Game.Mobile")).Count, "код в сборке чужой платформы");
            Assert.AreEqual(1, Check(GoodMap(), View(ViewKind.Page, "login", "", "Game.Desktop")).Count, "общее вью с кодом платформы");
        }

        [Test]
        public void Rules_PlatformAssemblies_AreGated_AndIndependent()
        {
            var leaking = Map(("Game", new string[0], false), ("Game.Desktop", new[] { "Game" }, false), ("Game.Mobile", new[] { "Game", "Shared" }, true), ("Shared", new[] { "Game.Desktop" }, true));
            var issues = Check(leaking);
            Assert.AreEqual(2, issues.Count, string.Join("\n", issues));
        }

        [Test]
        public void Rules_SameGate_AndNoAppAssembly()
        {
            var map = GoodMap();
            map.Find("Game.Mobile").Constraints[0] = "Game_Desktop||UNITY_EDITOR";
            Assert.AreEqual(1, Check(map).Count, "один define на две платформы");
            map.Find("Game.Mobile").Targets = "Android";
            CollectionAssert.IsEmpty(Check(map), "разные целевые платформы Unity");

            var issues = new List<string>();
            AppPlatforms.CheckRules(_s, GoodMap(), null, new List<AppPlatforms.ViewFact>(), issues);
            Assert.AreEqual(1, issues.Count, "код App без asmdef");
        }

        [Test]
        public void Targets_ForeignCopies_AreNotOurs()
        {
            var dir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "ac_targets");
            System.IO.Directory.CreateDirectory(dir);
            string Write(string name, string text)
            {
                var path = System.IO.Path.Combine(dir, name);
                System.IO.File.WriteAllText(path, text);
                return path;
            }

            try
            {
                Assert.IsFalse(AppNavigation.IsPlatformTargetFile(Write("NavTargets.cs", AppNavigation.BuildNavTargets(_s))), "копия общего файла");
                Assert.IsTrue(AppNavigation.IsPlatformTargetFile(Write("NavTargets.Mobile.cs", AppNavigation.BuildNavTargets(_s, "mobile"))));
                Assert.IsFalse(AppNavigation.IsPlatformTargetFile(Write("NavTargets.Old.cs", AppNavigation.BuildNavTargets(_s, "mobile"))), "класс не того имени");
            }
            finally { System.IO.Directory.Delete(dir, true); }
        }

        [Test]
        public void Rules_Links_DoNotCrossPlatforms()
        {
            var page = View(ViewKind.Page, "world", "desktop", "Game.Desktop");
            page.Targets = new List<(string, string)> { ("Popup «squad_mobile»", "mobile"), ("Page «login»", ""), ("Popup «squad»", "desktop") };
            Assert.AreEqual(1, Check(GoodMap(), page).Count);

            var common = View(ViewKind.Page, "login", "", "Game");
            common.Targets = new List<(string, string)> { ("Page «world»", "desktop") };
            Assert.AreEqual(1, Check(GoodMap(), common).Count, "общее не ведёт на платформу");

            var fragment = View(ViewKind.Fragment, "admin", "desktop", "Game.Desktop");
            fragment.LinkLabel = "владелец «login»";
            fragment.LinkPlatform = "";
            Assert.AreEqual(1, Check(GoodMap(), fragment).Count, "фрагмент — строго платформы владельца");
        }

        [Test]
        public void Rules_Required_NoCommonViews()
        {
            var login = View(ViewKind.Page, "login", "", "Game");
            CollectionAssert.IsEmpty(Check(GoodMap(), login));
            Platforms(true);
            Assert.AreEqual(1, Check(GoodMap(), login).Count);
        }
    }
}
