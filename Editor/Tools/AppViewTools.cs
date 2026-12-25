using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using Exerussus.AppCore.Navigation;
using Exerussus.AppCore.Screens;
using Exerussus.AppCore.Views;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.UIElements;
using Object = UnityEngine.Object;

namespace Exerussus.AppCore.Editor
{
    /// <summary>
    /// Инструменты вью без окон и диалогов: создание, удаление, свойства в реестре, скрины, раннер, генерация.
    /// Их зовут страница App в Nexus и команды <c>nexus app.*</c>.
    /// </summary>
    /// <remarks>
    /// В 7.0 вью — строки реестра (<see cref="NavigationSettings"/>), а не объекты сцены: инструменты пишут реестр,
    /// вёрстку и код. В сцене только <see cref="AppRunner"/>.
    /// </remarks>
    public static class AppViewTools
    {
        // ============================================================ отчёт и опции

        public sealed class Report
        {
            public readonly List<string> Lines = new();
            public readonly List<string> Warnings = new();
            public bool NeedsCompile;
            public bool SceneDirty;
            public string ScenePath;
            public string ObjectPath;

            public void Add(string line) => Lines.Add(line);
            public void Warn(string line) => Warnings.Add(line);
        }

        public sealed class CreateOptions
        {
            public bool Controller;

            /// <summary>Владелец фрагмента: <c>page:id</c>, <c>popup:id</c> или просто id.</summary>
            public string Owner;

            public string HostId;

            /// <summary>Размонтировать при скрытии. <c>null</c> — не менять (у нового фрагмента — нет).</summary>
            public bool? UnmountOnHide;
            public bool MakeDefault;

            /// <summary>«Назад» страницы: <c>none</c>, <c>previous</c>, <c>page:id</c>. Пусто — не менять.</summary>
            public string Back;

            /// <summary>Курсор страницы: <c>keep</c>, <c>lock</c>, <c>unlock</c>. Пусто — не менять.</summary>
            public string Cursor;

            /// <summary>Платформа интерфейса. Пусто — общее (у фрагмента — платформа владельца).</summary>
            public string Platform;
        }

        public sealed class DeleteOptions
        {
            public bool Files = true;
            public bool Force;
            public bool Unregister = true;
            public bool StripClasses;
        }

        public sealed class ViewInfo
        {
            public ViewKind Kind;
            public string Id;

            /// <summary>Платформа интерфейса; пусто — общее.</summary>
            public string Platform = string.Empty;
            public bool Registered;
            public int Position = -1;
            public string Uxml;
            public bool UxmlExists;
            public bool TreeAssigned;
            public bool ControllerExists;
            public bool ControllerCompiled;

            public PageBackAction Back;
            public string BackTarget;
            public PageCursorMode Cursor;

            public ViewKind OwnerKind;
            public string Owner;
            public string Host;
            public bool UnmountOnHide;
        }

        // ============================================================ раннер

        public static AppRunner FindRunner()
        {
            var runners = Object.FindObjectsByType<AppRunner>(FindObjectsInactive.Include)
                .Where(r => r != null && r.gameObject.scene.IsValid() && !EditorUtility.IsPersistent(r)).ToList();

            if (runners.Count == 1) return runners[0];
            if (runners.Count == 0) throw new AppToolException("В открытых сценах нет AppRunner — создайте: app.runner.create (или откройте сцену приложения).");
            throw new AppToolException("AppRunner в открытых сценах несколько: " + string.Join(", ", runners.Select(r => PathOf(r))) + ".");
        }

        public static AppRunner TryFindRunner()
        {
            try { return FindRunner(); }
            catch (AppToolException) { return null; }
        }

        public static AppRunner CreateRunner(string name, Report report)
        {
            if (TryFindRunner() != null) throw new AppToolException("AppRunner уже есть в сцене: " + PathOf(FindRunner()));

            var go = new GameObject(string.IsNullOrWhiteSpace(name) ? "App" : name.Trim());
            Undo.RegisterCreatedObjectUndo(go, "Create AppRunner");
            var runner = Undo.AddComponent<AppRunner>(go);

            var panel = AssetDatabase.LoadMainAssetAtPath(AppCorePaths.PanelSettingsPath);
            if (panel != null)
            {
                if (!AssignFirstReference(go, panel)) report.Warn("Panel Settings не назначены автоматически — назначьте в PanelRenderer: " + AppCorePaths.PanelSettingsPath);
            }
            else
            {
                report.Warn("Нет " + AppCorePaths.PanelSettingsPath + " — назначьте Panel Settings в PanelRenderer.");
            }

            MarkSceneDirty(go, report);
            report.ObjectPath = PathOf(runner);
            report.Add("✓ AppRunner: " + report.ObjectPath);
            return runner;
        }

        /// <summary>Поля раннера с объектами проекта (<c>[SerializeReference]</c>).</summary>
        public static readonly string[] RunnerReferenceFields = { "bootstrapper", "inputAdapter", "appServiceRegistry" };

        /// <summary>Тип объекта в поле раннера; <c>null</c> — пусто.</summary>
        public static string RunnerFieldValue(AppRunner runner, string field)
        {
            var so = new SerializedObject(runner);
            var prop = so.FindProperty(RunnerField(field).Name);
            return prop?.managedReferenceValue?.GetType().FullName;
        }

        /// <summary>
        /// Ставит в поле раннера новый объект типа <paramref name="typeName"/> (наследник типа поля). Пустой тип при
        /// единственном наследнике — он. <c>none</c> — очистить поле.
        /// </summary>
        public static object SetRunnerField(string field, string typeName, Report report)
        {
            var runner = FindRunner();
            var info = RunnerField(field);

            var so = new SerializedObject(runner);
            var prop = so.FindProperty(info.Name) ?? throw new AppToolException($"Поле раннера «{info.Name}» не сериализуется.");

            if (string.Equals(typeName, "none", StringComparison.OrdinalIgnoreCase))
            {
                prop.managedReferenceValue = null;
                so.ApplyModifiedProperties();
                MarkSceneDirty(runner, report);
                report.Add($"✓ AppRunner.{info.Name} очищено");
                return null;
            }

            var type = ResolveType(info.FieldType, typeName);
            var current = prop.managedReferenceValue;
            if (current != null && current.GetType() == type)
            {
                report.Add($"AppRunner.{info.Name} уже {type.Name}");
                return current;
            }

            var instance = Activator.CreateInstance(type);
            Undo.RecordObject(runner, "Set AppRunner Field");
            prop.managedReferenceValue = instance;
            so.ApplyModifiedProperties();
            MarkSceneDirty(runner, report);
            report.Add($"✓ AppRunner.{info.Name} = {type.FullName}" + (current != null ? $" (было {current.GetType().Name}: поля прежнего объекта не перенесены)" : string.Empty));
            return instance;
        }

        /// <summary>Платформа интерфейса сцены в поле раннера; <c>none</c> — без отбора.</summary>
        public static void SetRunnerPlatform(string platform, Report report)
        {
            var runner = FindRunner();
            var s = AppRegistry.Require();
            platform = AppPlatforms.Normalize(s, platform);

            var so = new SerializedObject(runner);
            var prop = so.FindProperty("platform") ?? throw new AppToolException("Поле раннера «platform» не сериализуется.");
            if (prop.stringValue == platform)
            {
                report.Add("AppRunner.platform уже " + (platform.Length == 0 ? "пусто" : platform));
                return;
            }

            prop.stringValue = platform;
            so.ApplyModifiedProperties();
            MarkSceneDirty(runner, report);
            report.Add("✓ AppRunner.platform = " + (platform.Length == 0 ? "(пусто)" : platform));
        }

        private static FieldInfo RunnerField(string field)
        {
            foreach (var name in RunnerReferenceFields)
            {
                if (!string.Equals(name, field, StringComparison.OrdinalIgnoreCase)) continue;
                var f = typeof(AppRunner).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
                if (f != null) return f;
            }

            throw new AppToolException($"Поле «{field}» не из списка: {string.Join(", ", RunnerReferenceFields)}. Скрины в 7.0 — в реестре: app.screen.set.");
        }

        private static Type ResolveType(Type baseType, string typeName)
        {
            var candidates = TypeCache.GetTypesDerivedFrom(baseType)
                .Where(t => !t.IsAbstract && !t.IsGenericType && !typeof(Object).IsAssignableFrom(t) && t.GetConstructor(Type.EmptyTypes) != null)
                .ToList();

            if (string.IsNullOrWhiteSpace(typeName))
            {
                if (candidates.Count == 1) return candidates[0];
                throw new AppToolException(candidates.Count == 0
                    ? $"Наследников {baseType.Name} нет — создайте класс-наследник ([Serializable], конструктор без параметров)."
                    : $"Укажите тип (--type): {string.Join(", ", candidates.Select(t => t.FullName))}.");
            }

            var all = candidates.Where(t => t.Name == typeName || t.FullName == typeName).ToList();
            if (all.Count == 1) return all[0];
            if (all.Count == 0) throw new AppToolException($"Нет неабстрактного класса «{typeName}», наследника {baseType.Name}, с конструктором без параметров.");
            throw new AppToolException($"«{typeName}» неоднозначен: {string.Join(", ", all.Select(t => t.FullName))}.");
        }

        // ============================================================ вью: создание

        public static Report CreateView(ViewKind kind, string id, CreateOptions options)
        {
            options ??= new CreateOptions();
            id = (id ?? string.Empty).Trim();
            var report = new Report();

            // Проверки — до любых изменений.
            if (options.MakeDefault && kind != ViewKind.Page) throw new AppToolException("Стартовой может быть только страница.");
            if ((!string.IsNullOrEmpty(options.Back) || !string.IsNullOrEmpty(options.Cursor)) && kind != ViewKind.Page)
                throw new AppToolException("«Назад» и курсор есть только у страниц.");

            var registered = AppCoreAssets.GetIds(kind).Contains(id);
            if (!registered)
            {
                var problem = AppNavigation.CheckNewId(kind, id);
                if (problem != null) throw new AppToolException(problem);
            }

            (ViewKind kind, string id) owner = default;
            if (kind == ViewKind.Fragment)
            {
                if (string.IsNullOrWhiteSpace(options.Owner)) throw new AppToolException("Фрагменту нужен владелец: id страницы или попапа (--in).");
                owner = ResolveOwner(options.Owner);
            }

            if (options.Controller) CheckController(kind, id);
            if (kind == ViewKind.Page) ParsePageOptions(AppCoreAssets.RequireNavigationSettings(), id, options.Back, options.Cursor, out _, out _, out _);

            // Платформа. У уже зарегистрированного вью без явной — остаётся прежней.
            var settings = AppCoreAssets.RequireNavigationSettings();
            var platform = options.Platform;
            if (string.IsNullOrWhiteSpace(platform))
            {
                if (registered) platform = settings.PlatformOf(kind, settings.IndexOf(kind, id));
                else if (kind == ViewKind.Fragment) platform = settings.PlatformOf(owner.kind, settings.IndexOf(owner.kind, owner.id));
            }

            platform = AppPlatforms.Normalize(settings, platform);
            if (kind == ViewKind.Fragment) AppPlatforms.CheckOwner(settings, owner.kind, owner.id, id, platform);

            // Код — до реестра: папка с чужим asmref или своим asmdef — отказ, пока ничего не изменено.
            if (settings.Platforms.Count > 0) AppPlatforms.PlaceCode(settings.Platforms, kind, id, platform, report);
            var moved = report.NeedsCompile;

            // 1. реестр
            if (!registered)
            {
                AppNavigation.Register(kind, id);
                report.NeedsCompile = true;
                report.Add($"✓ id «{id}» зарегистрирован → {AppNavigation.TargetsClass(platform)}.{AppNavigation.NavTargetName(kind, id)}");
            }
            else
            {
                report.Add($"id «{id}» уже зарегистрирован");
            }

            if (settings.PlatformOf(kind, settings.IndexOf(kind, id)) != platform)
            {
                AppRegistry.SetPlatform(kind, id, platform);
                AppNavigation.Regenerate(settings);
                report.NeedsCompile = true;
                report.Add("✓ платформа: " + (platform.Length == 0 ? "общее" : platform));
            }
            else if (moved && registered)
            {
                // Код переехал между сборками — фабрики тоже.
                AppNavigation.Regenerate(settings);
            }

            // 2. вёрстка
            var uxmlExisted = File.Exists(AppCorePaths.ViewUxmlPath(kind, id));
            if (!ViewScaffold.EnsureUxml(kind, id, out var uxmlPath)) throw new AppToolException("Не удалось создать вёрстку " + uxmlPath);
            report.Add((uxmlExisted ? "вёрстка есть: " : "✓ вёрстка: ") + uxmlPath);
            if (AppRegistry.SyncOne(kind, id)) report.Add("✓ вёрстка проставлена в реестр");

            // 3. свойства в реестре
            if (kind == ViewKind.Fragment)
            {
                AppRegistry.EditFragment(id, row =>
                {
                    row.OwnerKind = owner.kind;
                    row.Owner = owner.id;
                    if (!string.IsNullOrWhiteSpace(options.HostId)) row.Host = options.HostId.Trim();
                    if (options.UnmountOnHide.HasValue) row.UnmountOnHide = options.UnmountOnHide.Value;
                    return row;
                });
                report.Add($"✓ владелец: {KindName(owner.kind)} «{owner.id}»" + (string.IsNullOrWhiteSpace(options.HostId) ? string.Empty : $", хост «{options.HostId.Trim()}»"));
            }

            if (kind == ViewKind.Page && (!string.IsNullOrEmpty(options.Back) || !string.IsNullOrEmpty(options.Cursor) || options.MakeDefault))
            {
                var set = SetPageOptions(id, options.Back, options.Cursor, options.MakeDefault);
                report.Lines.AddRange(set.Lines);
                report.Warnings.AddRange(set.Warnings);
            }

            // 4. контроллер
            if (options.Controller) AddController(kind, id, report);
            return report;
        }

        private static void CheckController(ViewKind kind, string id)
        {
            if (AppNavigation.IsReservedId(kind, id))
                throw new AppToolException($"У вью «{id}» контроллера быть не может: он назывался бы как базовый класс {ViewCodeGenerator.BaseTypeName(kind)}. Переименуйте id.");
        }

        /// <summary>Создаёт контроллер вью (если его нет), его <c>.Elements.cs</c> и обновляет фабрику.</summary>
        public static void AddController(ViewKind kind, string id, Report report)
        {
            CheckController(kind, id);

            var path = AppCorePaths.ControllerPath(kind, id);
            var existed = File.Exists(path);

            // Код вью платформы обязан лечь в её сборку — до файла контроллера: фабрика строится по сборке его папки.
            var s = AppCoreAssets.FindNavigationSettings();
            var platform = s != null && s.IndexOf(kind, id) >= 0 ? s.PlatformOf(kind, s.IndexOf(kind, id)) : string.Empty;
            if (s != null && s.Platforms.Count > 0) AppPlatforms.PlaceCode(s.Platforms, kind, id, platform, report);
            if (ViewCodeGenerator.GenerateController(kind, id, out var message)) report.NeedsCompile = true;
            report.Add((existed ? "контроллер есть: " : "✓ контроллер: ") + message);
        }

        // ============================================================ вью: удаление

        public static Report DeleteView(ViewKind kind, string id, DeleteOptions options)
        {
            options ??= new DeleteOptions();
            id = (id ?? string.Empty).Trim();
            var report = new Report();

            var dir = AppCorePaths.ViewDir(kind, id);
            var registered = AppCoreAssets.GetIds(kind).Contains(id);
            if (!registered)
            {
                // Папку называет имя типа, и регистр в нём ничего не значит: «Login» указал бы на файлы живого «login».
                var settings = AppCoreAssets.FindNavigationSettings();
                var owner = settings != null ? AppNavigation.TypeTwin(settings, kind, id) : null;
                if (owner != null) throw new AppToolException($"Вью {kind} «{id}» нет, а папка {dir} — у «{owner}». Нужно удалить его — укажите id точно: {owner}.");
            }

            if (!registered && !AssetDatabase.IsValidFolder(dir))
                throw new AppToolException($"Вью {kind} «{id}» нет: ни в реестре, ни на диске ({dir}).");

            List<string> extra = null;
            if (options.Files && AssetDatabase.IsValidFolder(dir))
            {
                extra = ForeignFiles(kind, id, dir);
                if (extra.Count > 0 && !options.Force)
                    throw new AppToolException($"В {dir} есть не только файлы вью: {string.Join(", ", extra)} — удалите их сами или добавьте --force.");
            }

            // Ссылки в коде — до удаления: после него проект может не собраться.
            foreach (var hit in FindCodeReferences(kind, id, dir)) report.Warn("ссылка в коде: " + hit);

            // Фрагменты удаляемого владельца остаются в реестре без владельца — предупреждаем.
            var s = AppCoreAssets.FindNavigationSettings();
            if (s != null && kind != ViewKind.Fragment)
                foreach (var row in AppRegistry.Fragments(s).Where(r => r.OwnerKind == kind && r.Owner == id))
                    report.Warn($"фрагмент «{row.Id}» остался без владельца — app.delete fragment {row.Id} или app.fragment.set {row.Id} --in …");

            if (options.Files && AssetDatabase.IsValidFolder(dir))
            {
                var hadCode = File.Exists(AppCorePaths.ControllerPath(kind, id));
                if (!AssetDatabase.DeleteAsset(dir)) throw new AppToolException("Не удалось удалить " + dir);
                if (hadCode) report.NeedsCompile = true;
                report.Add("✓ удалена папка " + dir + (extra != null && extra.Count > 0 ? $" (вместе с: {string.Join(", ", extra)})" : string.Empty));
            }

            if (options.Unregister && registered)
            {
                var cls = AppNavigation.ClassOf(s, kind, id);
                var uses = cls != null && !options.StripClasses ? AppNavigation.CountClassUses(cls) : 0;
                AppNavigation.Unregister(kind, id, options.StripClasses, out var stripped);
                report.NeedsCompile = true;
                report.Add($"✓ id «{id}» убран из реестра (NavTargets, Navigation.uss, фабрика)");
                if (stripped > 0) report.Add($"✓ класс .{cls} снят в {stripped} uxml");
                if (uses > 0) report.Warn($"класс .{cls} остался на {uses} элемент(ах) uxml — снять: --strip-classes");
            }
            else if (options.Files)
            {
                // Контроллер удалён, id остался — фабрика не должна ссылаться на исчезнувший класс.
                if (ViewCodeGenerator.WriteControllerFactory(AppCoreAssets.FindNavigationSettings(), out _)) report.NeedsCompile = true;
            }

            return report;
        }

        private static List<string> ForeignFiles(ViewKind kind, string id, string dir)
        {
            var known = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                Path.GetFileName(AppCorePaths.ViewUxmlPath(kind, id)),
                Path.GetFileName(AppCorePaths.ControllerPath(kind, id)),
                Path.GetFileName(AppCorePaths.ControllerElementsPath(kind, id)),
            };

            // Asmref, которым вью приписан к сборке платформы, — тоже его файл.
            var settings = AppCoreAssets.FindNavigationSettings();
            if (settings != null)
                foreach (var platform in settings.Platforms) known.Add(platform.Assembly + ".asmref");

            var extra = new List<string>();
            foreach (var file in Directory.GetFiles(dir, "*", SearchOption.AllDirectories))
            {
                var name = Path.GetFileName(file);
                if (name.EndsWith(".meta", StringComparison.OrdinalIgnoreCase)) continue;
                if (known.Contains(name) || ViewCodeGenerator.IsFactoryFile(file)) continue;   // фабрику генератор положит к другому вью
                extra.Add(file.Replace('\\', '/').Substring(dir.Length + 1));
            }

            return extra;
        }

        public static List<string> FindCodeReferences(ViewKind kind, string id, string excludeDir = null)
        {
            var hits = new List<string>();
            var target = new Regex(@"\bNavTargets\w*\s*\.\s*" + Regex.Escape(AppNavigation.NavTargetName(kind, id)) + @"\b");
            var controller = new Regex(@"\b" + Regex.Escape(AppNaming.ControllerName(id, kind)) + @"\b");
            var exclude = excludeDir?.Replace('\\', '/').TrimEnd('/') + "/";

            foreach (var file in Directory.GetFiles("Assets", "*.cs", SearchOption.AllDirectories))
            {
                var path = file.Replace('\\', '/');
                if (exclude != null && path.StartsWith(exclude, StringComparison.OrdinalIgnoreCase)) continue;
                if (string.Equals(path, AppCorePaths.NavTargetsPath, StringComparison.OrdinalIgnoreCase)) continue;
                if (ViewCodeGenerator.IsFactoryFile(path) || AppNavigation.IsPlatformTargetFile(path)) continue;

                string[] lines;
                try { lines = File.ReadAllLines(path); }
                catch (IOException) { continue; }

                for (var i = 0; i < lines.Length; i++)
                {
                    if (!target.IsMatch(lines[i]) && !controller.IsMatch(lines[i])) continue;
                    hits.Add($"{path}:{i + 1}");
                    if (hits.Count >= 20) return hits;
                }
            }

            return hits;
        }

        // ============================================================ свойства в реестре

        /// <summary>Разбор «Назад» и курсора. Отдельно от записи: создание вью проверяет их до первой правки. Цель «Назад» — любая страница, и сама эта тоже.</summary>
        private static void ParsePageOptions(NavigationSettings s, string id, string back, string cursor, out PageBackAction? backAction, out string backTarget, out PageCursorMode? cursorMode)
        {
            backAction = null;
            backTarget = null;
            cursorMode = null;
            if (!string.IsNullOrWhiteSpace(back))
            {
                var b = back.Trim();
                if (b.StartsWith("page:", StringComparison.OrdinalIgnoreCase))
                {
                    backTarget = b.Substring(5).Trim();
                    if (backTarget != id && s.IndexOf(ViewKind.Page, backTarget) < 0) throw new AppToolException($"Страница «{backTarget}» не зарегистрирована.");
                    backAction = PageBackAction.ToPage;
                }
                else if (Enum.TryParse<PageBackAction>(b, true, out var action) && action != PageBackAction.ToPage)
                {
                    backAction = action;
                }
                else
                {
                    throw new AppToolException("--back: none, previous или page:<id>");
                }
            }

            if (!string.IsNullOrWhiteSpace(cursor))
            {
                if (!Enum.TryParse<PageCursorMode>(cursor.Trim(), true, out var mode)) throw new AppToolException("--cursor: keep, lock или unlock");
                cursorMode = mode;
            }
        }

        /// <summary>«Назад», курсор, стартовая страница.</summary>
        public static Report SetPageOptions(string id, string back, string cursor, bool makeDefault)
        {
            var report = new Report();
            var s = AppRegistry.Require();
            if (s.IndexOf(ViewKind.Page, id) < 0) throw new AppToolException($"Страница «{id}» не зарегистрирована.");

            ParsePageOptions(s, id, back, cursor, out var backAction, out var backTarget, out var cursorMode);

            if (backAction.HasValue || cursorMode.HasValue)
            {
                AppRegistry.EditPage(id, row =>
                {
                    if (backAction.HasValue)
                    {
                        row.Back = backAction.Value;
                        row.BackTarget = backAction == PageBackAction.ToPage ? backTarget : string.Empty;
                    }

                    if (cursorMode.HasValue) row.Cursor = cursorMode.Value;
                    return row;
                });

                if (backAction.HasValue) report.Add("✓ «Назад»: " + back.Trim());
                if (backAction == PageBackAction.ToPage)
                {
                    var own = s.PlatformOf(ViewKind.Page, s.IndexOf(ViewKind.Page, id));
                    var target = s.PlatformOf(ViewKind.Page, s.IndexOf(ViewKind.Page, backTarget));
                    if (!AppPlatforms.Visible(false, own, target)) report.Warn($"«Назад» ведёт через границу платформ: «{id}» — {AppPlatforms.Name(own)}, «{backTarget}» — {AppPlatforms.Name(target)}. Билд не соберётся.");
                }
                if (cursorMode.HasValue) report.Add("✓ курсор: " + cursorMode.Value);
            }

            if (makeDefault)
            {
                AppRegistry.OrderPages(new[] { id });
                AppNavigation.Regenerate();
                report.NeedsCompile = true;
                report.Add("✓ стартовая страница (первая в реестре)");
            }

            return report;
        }

        /// <summary>Владелец, хост и <c>unmountOnHide</c> фрагмента.</summary>
        public static Report SetFragmentOptions(string id, string owner, string host, bool? unmountOnHide)
        {
            var report = new Report();
            var s = AppRegistry.Require();
            if (s.IndexOf(ViewKind.Fragment, id) < 0) throw new AppToolException($"Фрагмент «{id}» не зарегистрирован.");

            (ViewKind kind, string id) resolved = default;
            if (!string.IsNullOrWhiteSpace(owner)) resolved = ResolveOwner(owner);

            AppRegistry.EditFragment(id, row =>
            {
                if (resolved.id != null)
                {
                    row.OwnerKind = resolved.kind;
                    row.Owner = resolved.id;
                }

                if (host != null) row.Host = host.Trim();
                if (unmountOnHide.HasValue) row.UnmountOnHide = unmountOnHide.Value;
                return row;
            });

            if (resolved.id != null)
            {
                report.Add($"✓ владелец: {KindName(resolved.kind)} «{resolved.id}»");
                var own = s.PlatformOf(ViewKind.Fragment, s.IndexOf(ViewKind.Fragment, id));
                var expected = s.PlatformOf(resolved.kind, s.IndexOf(resolved.kind, resolved.id));
                if (own != expected) report.Warn($"фрагмент «{id}» — {AppPlatforms.Name(own)}, а владелец — {AppPlatforms.Name(expected)}: app.platform.set fragment {id} --platform {(expected.Length == 0 ? "none" : expected)}");
            }
            if (host != null) report.Add(host.Trim().Length == 0 ? "✓ хост: единственный хост владельца" : $"✓ хост: «{host.Trim()}»");
            if (unmountOnHide.HasValue) report.Add("✓ unmountOnHide: " + (unmountOnHide.Value ? "да" : "нет"));
            return report;
        }

        /// <summary>
        /// Скрин в реестре: вёрстка, тип контроллера, тайминги, выключение. <paramref name="clear"/> — вернуть
        /// по умолчанию (своя вёрстка по канону или стандартная пакета).
        /// </summary>
        public static Report SetScreen(ScreenKind kind, string uxml, string controllerType, float? fadeSeconds, bool clear,
                                       float? showDelay = null, float? minVisible = null, bool? off = null)
        {
            var report = new Report();
            var s = AppRegistry.Require();

            if (clear)
            {
                AppRegistry.SetScreen(kind, NavigationSettings.ScreenRow.Default(kind));
                foreach (var line in AppScreens.Sync(s, out _)) report.Add(line);
                report.NeedsCompile = ViewCodeGenerator.WriteControllerFactory(s, out _);
                report.Add($"✓ скрин {AppScreens.Name(kind)}: по умолчанию");
                return report;
            }

            var row = s.GetScreen(kind);

            if (off.HasValue)
            {
                row.Off = off.Value;
                report.Add(off.Value ? $"✓ скрин {AppScreens.Name(kind)} выключен" : $"✓ скрин {AppScreens.Name(kind)} включён");
            }

            if (uxml != null)
            {
                if (uxml.Trim().Length == 0)
                {
                    row.Tree = null;
                }
                else
                {
                    var tree = AssetDatabase.LoadAssetAtPath<VisualTreeAsset>(uxml.Trim());
                    row.Tree = tree != null ? tree : throw new AppToolException($"Вёрстки {uxml} нет.");
                }

                report.Add("✓ вёрстка: " + (row.Tree != null ? uxml.Trim() : "по умолчанию"));
            }

            if (controllerType != null)
            {
                var type = controllerType.Trim();
                if (type.Length == 0 || string.Equals(type, "none", StringComparison.OrdinalIgnoreCase))
                {
                    row.ControllerType = string.Empty;
                    report.Add("✓ контроллер: нет (поведение по умолчанию)");

                    // Канон главнее пустой строки: файл по канону вернёт контроллер при этой же сверке.
                    var canonicalPath = AppCorePaths.ScreenControllerPath(kind);
                    if (File.Exists(canonicalPath))
                        report.Warn($"{canonicalPath} есть — контроллер по канону подключится снова; чтобы остаться без контроллера, удалите файл");
                }
                else
                {
                    var expected = kind switch
                    {
                        ScreenKind.Loading => typeof(LoadingScreenController),
                        ScreenKind.Error => typeof(ErrorScreenController),
                        _ => typeof(CriticalScreenController),
                    };

                    var resolved = ResolveType(expected, type);
                    for (var t = resolved; t != null; t = t.DeclaringType)
                        if (t.IsNestedPrivate || t.IsNestedFamily) throw new AppToolException($"«{resolved.FullName}» вложен как private — фабрика контроллеров его не создаст.");
                    row.ControllerType = resolved.FullName;
                    report.Add("✓ контроллер: " + resolved.FullName);
                }

            }

            if (fadeSeconds.HasValue)
            {
                row.FadeSeconds = Mathf.Max(0f, fadeSeconds.Value);
                report.Add("✓ затухание: " + row.FadeSeconds.ToString("0.##", CultureInfo.InvariantCulture) + " с");
            }

            if (showDelay.HasValue)
            {
                row.ShowDelay = Mathf.Max(0f, showDelay.Value);
                report.Add("✓ порог показа: " + row.ShowDelay.ToString("0.##", CultureInfo.InvariantCulture) + " с");
            }

            if (minVisible.HasValue)
            {
                row.MinVisible = Mathf.Max(0f, minVisible.Value);
                report.Add("✓ минимум показа: " + row.MinVisible.ToString("0.##", CultureInfo.InvariantCulture) + " с");
            }

            AppRegistry.SetScreen(kind, row);

            // Снятая вёрстка или включённый скрин — снова стандартная или своя по канону.
            var synced = AppScreens.Sync(s, out var controllersChanged);
            foreach (var line in synced) report.Add(line);
            if (controllerType != null || controllersChanged)
                report.NeedsCompile = ViewCodeGenerator.WriteControllerFactory(AppRegistry.Require(), out _);
            return report;
        }

        /// <summary>Порядок страниц: перечисленные — первыми. Первая — стартовая.</summary>
        public static Report OrderPages(IReadOnlyList<string> ids)
        {
            var report = new Report();
            AppRegistry.OrderPages(ids);
            report.Add(AppNavigation.Regenerate());
            report.NeedsCompile = true;
            report.Add("✓ порядок страниц: " + string.Join(", ", AppCoreAssets.GetIds(ViewKind.Page)));
            return report;
        }

        // ============================================================ обзор, генерация

        public static List<ViewInfo> ListViews()
        {
            var list = new List<ViewInfo>();
            var s = AppCoreAssets.FindNavigationSettings();
            if (s == null) return list;

            for (var i = 0; i < s.Pages.Count; i++)
            {
                var row = s.GetPage(i);
                var info = Info(ViewKind.Page, row.Id, i, row.Tree != null);
                info.Back = row.Back;
                info.BackTarget = row.BackTarget;
                info.Cursor = row.Cursor;
                list.Add(info);
            }

            for (var i = 0; i < s.Popups.Count; i++)
            {
                var row = s.GetPopup(i);
                list.Add(Info(ViewKind.Popup, row.Id, i, row.Tree != null));
            }

            for (var i = 0; i < s.Fragments.Count; i++)
            {
                var row = s.GetFragment(i);
                var info = Info(ViewKind.Fragment, row.Id, i, row.Tree != null);
                info.OwnerKind = row.OwnerKind;
                info.Owner = row.Owner;
                info.Host = row.Host;
                info.UnmountOnHide = row.UnmountOnHide;
                list.Add(info);
            }

            return list;
        }

        private static ViewInfo Info(ViewKind kind, string id, int position, bool treeAssigned) => new()
        {
            Kind = kind,
            Id = id,
            Platform = AppCoreAssets.FindNavigationSettings()?.PlatformOf(kind, position) ?? string.Empty,
            Registered = true,
            Position = position,
            Uxml = AppCorePaths.ViewUxmlPath(kind, id),
            UxmlExists = File.Exists(AppCorePaths.ViewUxmlPath(kind, id)),
            TreeAssigned = treeAssigned,
            ControllerExists = File.Exists(AppCorePaths.ControllerPath(kind, id)),
            ControllerCompiled = FindControllerType(kind, id) != null,
        };

        /// <summary>Скомпилированный тип контроллера вью по канону имени; <c>null</c> — нет.</summary>
        public static Type FindControllerType(ViewKind kind, string id)
        {
            var name = AppNaming.ControllerName(id, kind);
            var ns = AppCorePaths.ControllersNamespace(kind);
            Type byName = null;

            foreach (var t in TypeCache.GetTypesDerivedFrom<AppViewController>())
            {
                if (t.Name != name) continue;
                if (t.Namespace == ns) return t;
                byName ??= t;
            }

            return byName;
        }

        /// <summary>
        /// Всё сгенерированное — к реестру: записи навигации, Navigation.uss, вёрстка и классы действий в реестре,
        /// NavTargets, фабрика контроллеров, <c>.Elements.cs</c> всех вью.
        /// </summary>
        public static Report GenerateAll()
        {
            var report = new Report();
            var before = Snapshot();
            var s = AppCoreAssets.FindNavigationSettings();
            if (s != null) foreach (var line in AppScreens.Sync(s, out _)) report.Add(line);
            report.Add(AppNavigation.Regenerate());

            var elements = 0;
            foreach (var kind in new[] { ViewKind.Page, ViewKind.Popup, ViewKind.Fragment })
                foreach (var id in AppCoreAssets.GetIds(kind))
                    if (ViewCodeGenerator.RegenerateElements(kind, id, out _))
                        elements++;

            report.Add($"✓ .Elements.cs обновлено: {elements}");
            if (elements > 0 || before != Snapshot()) report.NeedsCompile = true;
            return report;
        }

        private static string Snapshot()
        {
            var a = File.Exists(AppCorePaths.NavTargetsPath) ? File.ReadAllText(AppCorePaths.NavTargetsPath) : string.Empty;
            var sb = new System.Text.StringBuilder(a);
            if (File.Exists(AppCorePaths.ControllersFactoryPath)) sb.Append('\n').Append(File.ReadAllText(AppCorePaths.ControllersFactoryPath));
            foreach (var path in AppNavigation.FindPlatformTargetFiles()) sb.Append('\n').Append(path).Append('\n').Append(File.ReadAllText(path));
            foreach (var path in ViewCodeGenerator.FindFactoryFiles()) sb.Append('\n').Append(path).Append('\n').Append(File.ReadAllText(path));
            return sb.ToString();
        }

        // ============================================================ общее

        /// <summary>Владелец фрагмента: <c>page:id</c>, <c>popup:id</c> или id, однозначный среди страниц и попапов.</summary>
        public static (ViewKind kind, string id) ResolveOwner(string owner)
        {
            var value = (owner ?? string.Empty).Trim();
            var pages = AppCoreAssets.GetIds(ViewKind.Page);
            var popups = AppCoreAssets.GetIds(ViewKind.Popup);

            if (value.StartsWith("page:", StringComparison.OrdinalIgnoreCase))
            {
                var id = value.Substring(5).Trim();
                return pages.Contains(id) ? (ViewKind.Page, id) : throw new AppToolException($"Страница «{id}» не зарегистрирована.");
            }

            if (value.StartsWith("popup:", StringComparison.OrdinalIgnoreCase))
            {
                var id = value.Substring(6).Trim();
                return popups.Contains(id) ? (ViewKind.Popup, id) : throw new AppToolException($"Попап «{id}» не зарегистрирован.");
            }

            var isPage = pages.Contains(value);
            var isPopup = popups.Contains(value);
            if (isPage && isPopup) throw new AppToolException($"«{value}» — и страница, и попап: укажите page:{value} или popup:{value}.");
            if (isPage) return (ViewKind.Page, value);
            if (isPopup) return (ViewKind.Popup, value);
            throw new AppToolException($"Владелец «{value}» (страница или попап) не зарегистрирован.");
        }

        public static string KindName(ViewKind kind) => kind switch
        {
            ViewKind.Popup => "popup",
            ViewKind.Fragment => "fragment",
            _ => "page",
        };

        public static string PathOf(Component c)
        {
            if (c == null) return "(нет)";
            var t = c.transform;
            var path = t.name;
            while (t.parent != null)
            {
                t = t.parent;
                path = t.name + "/" + path;
            }

            return c.gameObject.scene.name + ":" + path;
        }

        private static void MarkSceneDirty(Component c, Report report) => MarkSceneDirty(c != null ? c.gameObject : null, report);

        private static void MarkSceneDirty(GameObject go, Report report)
        {
            if (go == null || !go.scene.IsValid()) return;
            EditorSceneManager.MarkSceneDirty(go.scene);
            report.SceneDirty = true;
            report.ScenePath = go.scene.path;
        }

        private static bool AssignFirstReference(GameObject go, Object asset)
        {
            var typeName = asset.GetType().Name;
            foreach (var component in go.GetComponents<Component>())
            {
                if (component == null || component is AppRunner) continue;
                var so = new SerializedObject(component);
                var it = so.GetIterator();
                while (it.NextVisible(true))
                {
                    if (it.propertyType != SerializedPropertyType.ObjectReference) continue;
                    if (it.type != $"PPtr<{typeName}>" && it.type != $"PPtr<${typeName}>") continue;
                    it.objectReferenceValue = asset;
                    so.ApplyModifiedPropertiesWithoutUndo();
                    return true;
                }
            }

            return false;
        }
    }

    public sealed class AppToolException : Exception
    {
        public AppToolException(string message) : base(message)
        {
        }
    }
}
