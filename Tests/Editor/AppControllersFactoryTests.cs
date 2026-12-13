using System.Collections.Generic;
using Exerussus.AppCore.Editor;
using Exerussus.AppCore.Screens;
using Exerussus.AppCore.Views;
using NUnit.Framework;

namespace Exerussus.AppCore.Tests
{
    /// <summary>
    /// Фабрики контроллеров по сборкам: раскладка генератора по файлам и опрос цепочки фабрик в рантайме.
    /// </summary>
    public sealed class AppControllersFactoryTests
    {
        private const string Main = "Game.App";

        private static ViewCodeGenerator.ViewEntry View(ViewKind kind, string id, string type, string path, string assembly) =>
            new() { Kind = kind, Id = id, Type = type, Path = path, Assembly = assembly };

        [Test]
        public void Plan_WithoutForeignAssemblies_HasOnlyMainFile()
        {
            var views = new List<ViewCodeGenerator.ViewEntry>
            {
                View(ViewKind.Page, "login", "App.Pages.LoginPageController", "Assets/App/Pages/Login/LoginPageController.cs", Main),
                View(ViewKind.Popup, "about", "App.Popups.AboutPopupController", "Assets/App/Popups/About/AboutPopupController.cs", null),
            };

            var files = ViewCodeGenerator.PlanFactories(Main, views, new List<ViewCodeGenerator.ScreenEntry>());

            Assert.AreEqual(1, files.Count);
            Assert.IsTrue(files[0].Main);
            Assert.AreEqual(AppCorePaths.ControllersFactoryPath, files[0].Path);
            Assert.AreEqual(2, files[0].Views);
            StringAssert.Contains("AppControllers.Register(new AppControllersFactory());", files[0].Text);
            StringAssert.Contains("case \"login\": return new global::App.Pages.LoginPageController();", files[0].Text);
        }

        [Test]
        public void Plan_ForeignAssembly_GetsOwnFileNextToFirstController()
        {
            var views = new List<ViewCodeGenerator.ViewEntry>
            {
                View(ViewKind.Page, "world", "App.Pages.WorldPageController", "Assets/App/Pages/World/WorldPageController.cs", Main),
                View(ViewKind.Fragment, "moderation", "App.Fragments.ModerationFragmentController", "Assets/App/Fragments/Moderation/ModerationFragmentController.cs", "Game.App.Admin"),
                View(ViewKind.Fragment, "admin", "App.Fragments.AdminFragmentController", "Assets/App/Fragments/Admin/AdminFragmentController.cs", "Game.App.Admin"),
                View(ViewKind.Popup, "update", "App.Popups.UpdatePopupController", "Assets/App/Popups/Update/UpdatePopupController.cs", "Game.App.Update"),
            };

            var files = ViewCodeGenerator.PlanFactories(Main, views, new List<ViewCodeGenerator.ScreenEntry>());

            Assert.AreEqual(3, files.Count);
            Assert.IsTrue(files[0].Main);
            Assert.AreEqual(1, files[0].Views);
            StringAssert.DoesNotContain("AdminFragmentController", files[0].Text);
            StringAssert.DoesNotContain("UpdatePopupController", files[0].Text);

            var admin = files.Find(f => f.Assembly == "Game.App.Admin");
            Assert.AreEqual("Assets/App/Fragments/Admin/AppControllers.Game.App.Admin.cs", admin.Path);
            Assert.AreEqual(2, admin.Views);
            StringAssert.Contains("AppControllers.Add(new AppControllersFactory_Game_App_Admin());", admin.Text);
            StringAssert.Contains("case \"admin\": return new global::App.Fragments.AdminFragmentController();", admin.Text);
            StringAssert.Contains("case \"moderation\": return new global::App.Fragments.ModerationFragmentController();", admin.Text);

            var update = files.Find(f => f.Assembly == "Game.App.Update");
            Assert.AreEqual("Assets/App/Popups/Update/AppControllers.Game.App.Update.cs", update.Path);
            Assert.AreEqual(1, update.Views);
        }

        [Test]
        public void Plan_ScreenWithoutFile_StaysInMain_ForeignScreenGoesToItsAssembly()
        {
            var screens = new List<ViewCodeGenerator.ScreenEntry>
            {
                new() { Type = "Game.LoadingFx", Path = null, Assembly = null },
                new() { Type = "Game.Admin.CritFx", Path = "Assets/Game/Admin/CritFx.cs", Assembly = "Game.App.Admin" },
            };

            var files = ViewCodeGenerator.PlanFactories(Main, new List<ViewCodeGenerator.ViewEntry>(), screens);

            Assert.AreEqual(2, files.Count);
            Assert.AreEqual(1, files[0].Screens);
            StringAssert.Contains("case \"Game.LoadingFx\": return new global::Game.LoadingFx();", files[0].Text);
            Assert.AreEqual("Assets/Game/Admin/AppControllers.Game.App.Admin.cs", files[1].Path);
            StringAssert.Contains("case \"Game.Admin.CritFx\"", files[1].Text);
        }

        [Test]
        public void Added_Factories_AreAskedAfterMain_AndReAddReplaces()
        {
            var main = AppControllers.Factory;
            var before = AppControllers.AddedCount;
            var first = new Stub("x");
            var again = new Stub("x");
            try
            {
                AppControllers.Register(new Stub(null));
                AppControllers.Add(first);
                AppControllers.Add(again);

                Assert.AreEqual(before + 1, AppControllers.AddedCount, "тот же тип фабрики заменяет запись");
                Assert.IsNotNull(AppControllers.CreateView(ViewKind.Page, "x"));
                Assert.IsNull(AppControllers.CreateView(ViewKind.Page, "y"));
                Assert.AreEqual(0, first.Asked, "заменённая фабрика больше не опрашивается");
                Assert.AreEqual(2, again.Asked);
            }
            finally
            {
                AppControllers.Remove(again);
                AppControllers.Remove(first);
                AppControllers.Register(main);
            }

            Assert.AreEqual(before, AppControllers.AddedCount);
        }

        private sealed class Stub : IAppControllerFactory
        {
            private readonly string _id;
            public int Asked;

            public Stub(string id) => _id = id;

            public AppViewController CreateView(ViewKind kind, string id)
            {
                if (_id == null) return null;
                Asked++;
                return id == _id ? new StubPage() : null;
            }

            public AppScreenController CreateScreen(ScreenKind kind, string controllerType) => null;
        }

        private sealed class StubPage : AppPageController { }
    }
}
