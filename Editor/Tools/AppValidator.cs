using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;
using Exerussus.AppCore.Build;
using Exerussus.AppCore.Navigation;
using Exerussus.AppCore.Screens;
using Exerussus.AppCore.Views;

namespace Exerussus.AppCore.Editor
{
    /// <summary>
    /// Проверка раскладки AppCore: единственные ассеты, реестр вью, вёрстка, контроллеры, фабрика, сцена.
    /// </summary>
    /// <summary>Дополнительная проверка для <c>app.validate</c> из другой сборки (UI-набор и т.п.).</summary>
    public interface IAppValidatorCheck
    {
        void Collect(List<AppValidator.Issue> issues);
    }

    public static class AppValidator
    {
        public sealed class Issue
        {
            public string Message;
            public UnityEngine.Object Context;
        }

        public static List<Issue> Collect()
        {
            var issues = new List<Issue>();

            CheckSingleton<NavigationSettings>(AppCorePaths.NavigationSettingsPath, issues);
            CheckSingleton<BuildInfo>(AppCorePaths.BuildInfoPath, issues);
            CheckSingleton<AppTextSettings>(AppCorePaths.TextSettingsPath, issues);

            var s = AppCoreAssets.FindNavigationSettings();
            if (s != null)
            {
                CheckRegistry(s, issues);
                foreach (var message in AppPlatforms.Collect(s)) issues.Add(new Issue { Message = message, Context = s });
            }

            CheckScenes(s, issues);

            // Проверки подключаемых сборок (UI-набор и др.): находятся по интерфейсу, ядро о них не знает.
            foreach (var type in TypeCache.GetTypesDerivedFrom<IAppValidatorCheck>())
            {
                if (type.IsAbstract || type.GetConstructor(Type.EmptyTypes) == null) continue;
                try { ((IAppValidatorCheck)Activator.CreateInstance(type)).Collect(issues); }
                catch (Exception e) { issues.Add(new Issue { Message = $"Проверка {type.Name} упала: {e.Message}" }); }
            }

            return issues;
        }

        /// <summary>
        /// Колонки действий реестра — производные от вёрстки. Устаревший счёт элементов раннер принимает на веру:
        /// заниженный тихо выключает затемнение, поэтому расхождение — ошибка.
        /// </summary>
        private static void CheckActions(NavigationSettings s, ViewKind kind, int index, string id, string uxml,
                                         HashSet<string> actionClasses, List<Issue> issues)
        {
            string actions;
            int? elements;
            switch (kind)
            {
                case ViewKind.Page: { var r = s.GetPage(index); actions = r.Actions; elements = r.ActionElements; break; }
                case ViewKind.Popup: { var r = s.GetPopup(index); actions = r.Actions; elements = r.ActionElements; break; }
                default: { var r = s.GetFragment(index); actions = r.Actions; elements = r.ActionElements; break; }
            }

            string found;
            int count;
            try { found = AppRegistry.ReadActionClasses(File.ReadAllText(uxml), actionClasses, out count); }
            catch (Exception) { return; }
            if (count < 0) return;

            if (!string.Equals(found, actions ?? string.Empty, StringComparison.Ordinal) || elements != count)
                issues.Add(new Issue { Message = $"{kind} «{id}»: классы действий в реестре не совпадают с вёрсткой (app.generate).", Context = s });
        }

        private static void CheckRegistry(NavigationSettings s, List<Issue> issues)
        {
            if (s.Pages.Count == 0) issues.Add(new Issue { Message = "В реестре нет ни одной страницы.", Context = s });

            var actionClasses = AppRegistry.ActionClassSet(s);

            foreach (var kind in new[] { ViewKind.Page, ViewKind.Popup, ViewKind.Fragment })
            {
                var ids = s.GetIds(kind);
                var seen = new HashSet<string>(StringComparer.Ordinal);

                for (var i = 0; i < ids.Count; i++)
                {
                    var id = ids[i];
                    if (string.IsNullOrWhiteSpace(id))
                    {
                        issues.Add(new Issue { Message = $"{kind}: пустой id на позиции {i}.", Context = s });
                        continue;
                    }

                    if (!seen.Add(id)) issues.Add(new Issue { Message = $"{kind}: id «{id}» в реестре дважды.", Context = s });
                    if (AppNavigation.IsReservedId(kind, id) && File.Exists(AppCorePaths.ControllerPath(kind, id)))
                        issues.Add(new Issue { Message = $"{kind}: id «{id}» занят — контроллер назывался бы как базовый класс {ViewCodeGenerator.BaseTypeName(kind)}.", Context = s });
                    var twin = AppNavigation.TypeTwin(s, kind, id);
                    if (twin != null && string.CompareOrdinal(id, twin) < 0)
                        issues.Add(new Issue { Message = $"{kind}: у «{id}» и «{twin}» одно имя типа — общие папка и контроллер. Переименуйте один (Nexus → App → Editor).", Context = s });

                    var uxml = AppCorePaths.ViewUxmlPath(kind, id);
                    if (!File.Exists(uxml)) issues.Add(new Issue { Message = $"{kind} «{id}»: нет вёрстки {uxml} (app.uxml).", Context = s });
                    else
                    {
                        CheckNames($"{kind} «{id}»", uxml, issues);
                        CheckActions(s, kind, i, id, uxml, actionClasses, issues);
                    }

                    var tree = kind switch
                    {
                        ViewKind.Page => s.GetPage(i).Tree,
                        ViewKind.Popup => s.GetPopup(i).Tree,
                        _ => s.GetFragment(i).Tree,
                    };

                    if (tree == null)
                        issues.Add(new Issue { Message = $"{kind} «{id}»: в реестре не проставлена вёрстка (app.generate).", Context = s });
                    else if (AssetDatabase.GetAssetPath(tree) != uxml)
                        issues.Add(new Issue { Message = $"{kind} «{id}»: вёрстка в реестре не по канону — {AssetDatabase.GetAssetPath(tree)} (app.generate).", Context = s });

                    if (tree != null) CheckZones($"{kind} «{id}»", tree, kind != ViewKind.Fragment, issues);

                    CheckController(kind, id, issues);
                }
            }

            for (var i = 0; i < s.Pages.Count; i++)
            {
                var row = s.GetPage(i);
                if (row.Back == PageBackAction.ToPage && s.IndexOf(ViewKind.Page, row.BackTarget) < 0)
                    issues.Add(new Issue { Message = $"Страница «{row.Id}»: цель «Назад» «{row.BackTarget}» не зарегистрирована.", Context = s });
            }

            for (var i = 0; i < s.Fragments.Count; i++)
            {
                var row = s.GetFragment(i);
                if (row.OwnerKind != ViewKind.Page && row.OwnerKind != ViewKind.Popup)
                {
                    issues.Add(new Issue { Message = $"Фрагмент «{row.Id}»: владелец — только страница или попап.", Context = s });
                    continue;
                }

                if (s.IndexOf(row.OwnerKind, row.Owner) < 0)
                {
                    issues.Add(new Issue { Message = $"Фрагмент «{row.Id}»: владелец {row.OwnerKind} «{row.Owner}» не зарегистрирован (app.fragment.set).", Context = s });
                    continue;
                }

                // Хосты — по развёрнутому дереву, как их видит раннер: с шаблонами (ui:Instance) и любыми кавычками.
                var ownerAt = s.IndexOf(row.OwnerKind, row.Owner);
                var ownerTree = row.OwnerKind == ViewKind.Page ? s.GetPage(ownerAt).Tree : s.GetPopup(ownerAt).Tree;
                if (ownerTree == null) continue;

                var hosts = ReadHosts(ownerTree);
                if (hosts == null) continue;
                if (hosts.Count == 0)
                    issues.Add(new Issue { Message = $"Фрагмент «{row.Id}»: во вёрстке владельца «{row.Owner}» нет FragmentHost.", Context = s });
                else if (!string.IsNullOrEmpty(row.Host) && !hosts.Contains(row.Host))
                    issues.Add(new Issue { Message = $"Фрагмент «{row.Id}»: у владельца «{row.Owner}» нет хоста «{row.Host}».", Context = s });
                else if (string.IsNullOrEmpty(row.Host) && hosts.Count > 1)
                    issues.Add(new Issue { Message = $"Фрагмент «{row.Id}»: у владельца «{row.Owner}» несколько хостов — укажите хост (app.fragment.set --host).", Context = s });
            }

            foreach (ScreenKind kind in Enum.GetValues(typeof(ScreenKind)))
            {
                var row = s.GetScreen(kind);
                if (row.Off) continue;

                if (row.Tree == null)
                    issues.Add(new Issue { Message = $"Скрин {AppScreens.Name(kind)}: в реестре нет вёрстки — покажется код-фолбэк (app.generate поставит стандартную).", Context = s });

                if (row.Tree != null) CheckZones($"Экран {kind}", row.Tree, true, issues);

                // Без контроллера вёрстка работает только по договору имён.
                if (row.Tree != null && string.IsNullOrEmpty(row.ControllerType)) CheckScreenNames(kind, row.Tree, issues);

                // Подключён свой контроллер — файл по каноническому пути может быть чем угодно (например, его базой).
                var own = row.ControllerType?.Trim();
                if ((string.IsNullOrEmpty(own) || own == AppCorePaths.ScreenControllerFullName(kind)) && File.Exists(AppCorePaths.ScreenControllerPath(kind)))
                {
                    var problem = AppScreens.CanonicalProblem(kind);
                    if (problem != null) issues.Add(new Issue { Message = $"Скрин {AppScreens.Name(kind)}: {AppCorePaths.ScreenControllerPath(kind)} — {problem}; контроллер не подключён.", Context = s });
                }

                if (string.IsNullOrEmpty(row.ControllerType)) continue;

                var type = FindType(row.ControllerType.Trim());
                if (type == null)
                {
                    issues.Add(new Issue { Message = $"Скрин {kind}: тип контроллера «{row.ControllerType}» не найден.", Context = s });
                    continue;
                }

                var expected = kind switch
                {
                    ScreenKind.Loading => typeof(LoadingScreenController),
                    ScreenKind.Error => typeof(ErrorScreenController),
                    _ => typeof(CriticalScreenController),
                };

                if (!expected.IsAssignableFrom(type) || type.IsAbstract)
                    issues.Add(new Issue { Message = $"Скрин {kind}: «{type.FullName}» — не наследник {expected.Name} или абстрактный.", Context = s });
            }

            if (!File.Exists(AppCorePaths.ControllersFactoryPath))
                issues.Add(new Issue { Message = $"Нет фабрики контроллеров {AppCorePaths.ControllersFactoryPath} (app.generate).", Context = s });
            else if (!AppNavigation.IsGeneratedUpToDate(s, out var stale))
                issues.Add(new Issue { Message = $"{stale} не совпадает с реестром — id сдвинулись (Undo, слияние, ручная правка). Перегенерируйте: app.generate.", Context = s });
        }

        private static void CheckController(ViewKind kind, string id, List<Issue> issues)
        {
            var path = AppCorePaths.ControllerPath(kind, id);
            if (!File.Exists(path)) return;

            var name = AppNaming.ControllerName(id, kind);
            var code = File.ReadAllText(path);
            var head = Regex.Match(code, @"(?<mods>(?:\b\w+\s+)*)class\s+" + Regex.Escape(name) + @"\b(?<rest>[^{]*)");
            if (!head.Success)
            {
                issues.Add(new Issue { Message = $"{kind} «{id}»: в {path} нет класса {name}." });
                return;
            }

            var mods = head.Groups["mods"].Value;
            if (!Regex.IsMatch(mods, @"\bsealed\b") || !Regex.IsMatch(mods, @"\bpartial\b"))
                issues.Add(new Issue { Message = $"{kind} «{id}»: {name} должен быть sealed partial." });

            if (Regex.IsMatch(head.Groups["rest"].Value, @"\bMonoBehaviour\b"))
                issues.Add(new Issue { Message = $"{kind} «{id}»: {name} — MonoBehaviour; в 7.0 контроллер — обычный класс." });
        }

        private static void CheckScreenNames(ScreenKind kind, VisualTreeAsset tree, List<Issue> issues)
        {
            VisualElement root;
            try { root = tree.Instantiate(); }
            catch (Exception) { return; }   // о неразбираемой вёрстке уже сказал CheckZones

            foreach (var (name, type) in AppScreens.RequiredNames(kind))
            {
                var element = root.Q(name);
                if (element == null)
                    issues.Add(new Issue { Message = $"Скрин {AppScreens.Name(kind)}: без контроллера нужен элемент «{name}» ({type.Name}).", Context = tree });
                else if (!type.IsInstanceOfType(element))
                    issues.Add(new Issue { Message = $"Скрин {AppScreens.Name(kind)}: «{name}» — {element.GetType().Name}, нужен {type.Name}.", Context = tree });
            }
        }

        /// <summary>Id хостов фрагментов в развёрнутом дереве вью. null — вёрстка не разбирается (об этом скажет CheckZones).</summary>
        private static List<string> ReadHosts(VisualTreeAsset tree)
        {
            VisualElement root;
            try { root = tree.Instantiate(); }
            catch (Exception) { return null; }

            var list = new List<string>();
            root.Query<FragmentHost>().ForEach(h => list.Add(h.HostId ?? string.Empty));
            return list;
        }

        /// <summary>Повтор имени элемента — поле в .Elements.cs не создаётся; uxml, который не разбирается, — тоже ошибка.</summary>
        private static void CheckNames(string label, string uxmlPath, List<Issue> issues)
        {
            var asset = AssetDatabase.LoadAssetAtPath<VisualTreeAsset>(uxmlPath);
            try
            {
                ViewCodeGenerator.ReadNamedElements(File.ReadAllText(uxmlPath), out var duplicates, out _);
                if (duplicates.Count > 0)
                    issues.Add(new Issue { Message = $"{label}: повторяющиеся имена элементов ({string.Join(", ", duplicates)}) — полей для них в .Elements.cs нет. Переименуйте.", Context = asset });
            }
            catch (Exception e)
            {
                issues.Add(new Issue { Message = $"{label}: вёрстка не разбирается — {e.Message.Split('\n')[0]}", Context = asset });
            }
        }

        private static Type FindType(string fullName) =>
            TypeCache.GetTypesDerivedFrom<AppScreenController>().FirstOrDefault(t => t.FullName == fullName);

        /// <summary>
        /// Полная и безопасная зоны. В полной — только фон: текст и интерактив там уезжают под вырез.
        /// Элементы вне слоёв молча попадают в безопасную зону — пусть это будет решением, а не случайностью.
        /// Bleed работает только внутри безопасной зоны.
        /// </summary>
        internal static void CheckZones(string label, VisualTreeAsset tree, bool expectLayers, List<Issue> issues)
        {
            VisualElement root;
            try { root = tree.Instantiate(); }
            catch (Exception e)
            {
                issues.Add(new Issue { Message = $"{label}: вёрстка не разворачивается — {e.Message.Split('\n')[0]}", Context = tree });
                return;
            }

            var hasLayers = false;
            var loose = 0;
            foreach (var child in root.Children())
            {
                if (child is FullLayer || child is SafeLayer) hasLayers = true;
                else loose++;
            }

            if (expectLayers && hasLayers && loose > 0)
                issues.Add(new Issue { Message = $"{label}: элементов вне FullLayer и SafeLayer — {loose}, они уйдут в безопасную зону. Разложите по слоям явно.", Context = tree });

            foreach (var full in root.Query<FullLayer>().ToList())
            {
                var content = full.Query<VisualElement>().Where(e => e != full && (e is TextElement || e.focusable)).ToList();
                if (content.Count == 0) continue;

                var names = string.Join(", ", content.Take(3).Select(e => string.IsNullOrEmpty(e.name) ? e.GetType().Name : e.name));
                issues.Add(new Issue { Message = $"{label}: в FullLayer текст или интерактив ({content.Count}: {names}) — под вырезом он не читается и не нажимается. Перенесите в SafeLayer; фон до края — через Bleed.", Context = tree });
            }

            foreach (var bleed in root.Query<Bleed>().ToList())
            {
                var inSafe = false;
                for (var e = bleed.parent; e != null; e = e.parent)
                    if (e is SafeLayer) { inSafe = true; break; }

                if (!inSafe)
                    issues.Add(new Issue { Message = $"{label}: Bleed «{bleed.name}» вне SafeLayer — выходить за край ему не из чего.", Context = tree });
            }
        }

        /// <summary>Сцены: один раннер, под ним нет пропавших скриптов (остатки объектов вью 6.x).</summary>
        private static void CheckScenes(NavigationSettings s, List<Issue> issues)
        {
            var runners = UnityEngine.Object.FindObjectsByType<AppRunner>(FindObjectsInactive.Include)
                .Where(r => r != null && r.gameObject.scene.IsValid() && !EditorUtility.IsPersistent(r)).ToList();

            if (runners.Count > 1)
                issues.Add(new Issue { Message = "AppRunner в открытых сценах несколько: " + string.Join(", ", runners.Select(r => AppViewTools.PathOf(r))) + "." });

            foreach (var runner in runners)
            {
                if (s != null && runner.Platform.Length == 0 && (s.RequirePlatform || s.Platforms.Count > 0 && AppPlatforms.AnyPlatformView(s)))
                    issues.Add(new Issue { Message = $"{AppViewTools.PathOf(runner)}: у раннера не задана платформа (app.runner.platform).", Context = runner });
                else if (s != null && runner.Platform.Length > 0 && s.IndexOfPlatform(runner.Platform) < 0)
                    issues.Add(new Issue { Message = $"{AppViewTools.PathOf(runner)}: платформы «{runner.Platform}» нет в реестре (app.runner.platform).", Context = runner });

                if (runner.TryGetComponent<PanelRenderer>(out var panel) && panel.panelSettings == null)
                    issues.Add(new Issue { Message = $"{AppViewTools.PathOf(runner)}: у PanelRenderer нет Panel Settings — приложение не запустится.", Context = runner });

                foreach (var t in runner.GetComponentsInChildren<Transform>(true))
                {
                    var broken = BrokenComponents(t.gameObject);
                    if (broken == 0) continue;

                    var hint = t == runner.transform
                        ? "остаток компонентов 6.x (бутстраппер, реестр сервисов, ввод — теперь поля раннера)"
                        : "остаток объектов вью 6.x";
                    issues.Add(new Issue { Message = $"{AppViewTools.PathOf(t)}: пропавших скриптов {broken} — {hint} (app.validate --fix).", Context = t.gameObject });
                }
            }
        }

        /// <summary>
        /// Компоненты, которые не поднимаются: скрипт пропал или класс больше не MonoBehaviour
        /// (в 7.0 так стало с бутстраппером, вводом и реестром сервисов).
        /// </summary>
        private static int BrokenComponents(GameObject go)
        {
            var count = 0;
            foreach (var c in go.GetComponents<Component>())
                if (c == null) count++;
            return count;
        }

        /// <summary>
        /// Чистка сцен после 6.x: объекты под раннером, на которых остались только пропавшие скрипты
        /// (бывшие вью и скрины), удаляются; с остальных, включая сам раннер, снимаются пропавшие компоненты.
        /// Сцена помечается изменённой, сохранение — отдельным шагом.
        /// </summary>
        public static List<string> FixScenes()
        {
            var lines = new List<string>();
            var runners = UnityEngine.Object.FindObjectsByType<AppRunner>(FindObjectsInactive.Include)
                .Where(r => r != null && r.gameObject.scene.IsValid() && !EditorUtility.IsPersistent(r)).ToList();

            foreach (var runner in runners)
            {
                var dirty = false;
                foreach (var t in runner.GetComponentsInChildren<Transform>(true))
                {
                    if (t == null) continue;
                    var go = t.gameObject;
                    var broken = BrokenComponents(go);
                    if (broken == 0) continue;

                    var path = AppViewTools.PathOf(t);
                    if (t != runner.transform && OnlyBroken(go))
                    {
                        Undo.DestroyObjectImmediate(go);
                        lines.Add($"✓ {path}: удалён объект вью 6.x");
                    }
                    else
                    {
                        RemoveBroken(go);
                        var left = BrokenComponents(go);
                        if (left < broken) lines.Add($"✓ {path}: снято пропавших компонентов {broken - left}");
                        if (left > 0)
                            lines.Add($"! {path}: {left} компонент(а) редактор снять не может (класс жив, но не MonoBehaviour) — " +
                                      "сохраните сцену, закройте её и удалите эти MonoBehaviour из .unity: запись в m_Component и блок --- !u!114 с их fileID");
                        if (left == broken) continue;
                    }

                    dirty = true;
                }

                if (dirty) UnityEditor.SceneManagement.EditorSceneManager.MarkSceneDirty(runner.gameObject.scene);
            }

            return lines;
        }

        /// <summary>На объекте нет ничего живого, кроме Transform, и нет детей с живыми компонентами.</summary>
        private static bool OnlyBroken(GameObject go)
        {
            foreach (var t in go.GetComponentsInChildren<Transform>(true))
            foreach (var c in t.GetComponents<Component>())
                if (c != null && c is not Transform) return false;
            return true;
        }

        private static void RemoveBroken(GameObject go)
        {
            // Пропавший скрипт снимается штатно. Класс, который жив, но больше не MonoBehaviour
            // (бутстраппер и реестр сервисов 6.x), Unity пропавшим не считает и снять не даёт.
            Undo.RegisterCompleteObjectUndo(go, "AppCore: пропавшие скрипты");
            GameObjectUtility.RemoveMonoBehavioursWithMissingScript(go);
        }

        [MenuItem("Exerussus/App/Validate", false, 10)]
        public static void RunFromMenu()
        {
            var issues = Collect();
            if (issues.Count == 0)
            {
                Debug.Log("[AppCore] Проверка: всё по канону.");
                return;
            }

            foreach (var issue in issues) Debug.LogWarning("[AppCore] " + issue.Message, issue.Context);
        }

        [MenuItem("Exerussus/App/Generate", false, 11)]
        public static void GenerateFromMenu()
        {
            var report = AppViewTools.GenerateAll();
            foreach (var line in report.Lines) Debug.Log("[AppCore] " + line);
            foreach (var warning in report.Warnings) Debug.LogWarning("[AppCore] " + warning);
        }

        private static void CheckSingleton<T>(string canonical, List<Issue> issues) where T : ScriptableObject
        {
            var paths = AppCoreAssets.FindAllPaths<T>();

            if (!paths.Contains(canonical))
                issues.Add(new Issue { Message = $"Нет {typeof(T).Name} по пути {canonical}." });

            foreach (var path in paths)
                if (path != canonical)
                    issues.Add(new Issue
                    {
                        Message = $"Лишний {typeof(T).Name}: {path}. Экземпляр должен быть один — {canonical}.",
                        Context = AssetDatabase.LoadAssetAtPath<T>(path),
                    });
        }
    }
}
