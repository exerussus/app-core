using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using UnityEditor;
using UnityEditor.Compilation;
using UnityEngine;
using UnityEngine.UIElements;
using Exerussus.AppCore.Navigation;
using Exerussus.AppCore.Views;

namespace Exerussus.AppCore.Editor
{
    /// <summary>
    /// Платформы интерфейса: десктоп и телефон со своими вью. Вью платформы компилируется в её сборку (asmref в папке
    /// вью), id лежат в <c>NavTargets&lt;Платформа&gt;</c> внутри этой сборки, в билд идут вью только той платформы, чья
    /// сборка в него входит (<see cref="PlatformBuild"/>). Здесь — правка и правила.
    /// </summary>
    public static class AppPlatforms
    {
        /// <summary>Вью для проверки правил.</summary>
        internal struct ViewFact
        {
            public ViewKind Kind;
            public string Id;
            public string Platform;

            /// <summary>Сборка контроллера; <c>null</c> — контроллера нет.</summary>
            public string Assembly;
            public bool HasController;

            /// <summary>Цель «Назад» страницы или владелец фрагмента: подпись и платформа. <c>null</c> — нет.</summary>
            public string LinkLabel;
            public string LinkPlatform;

            /// <summary>Вью, на которые ведут классы действий вёрстки: подпись и платформа.</summary>
            public List<(string label, string platform)> Targets;
        }

        // ============================================================ чтение

        /// <summary>Платформы, чьи сборки войдут в билд по активному профилю сборки.</summary>
        public static List<string> ActiveInBuild(NavigationSettings s)
        {
            var result = new List<string>();
            if (s == null || s.Platforms.Count == 0) return result;

            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var assembly in CompilationPipeline.GetAssemblies(AssembliesType.PlayerWithoutTestAssemblies)) names.Add(assembly.name);
            foreach (var platform in s.Platforms)
                if (names.Contains(platform.Assembly)) result.Add(platform.Id);
            return result;
        }

        /// <summary>
        /// Платформа, которой принадлежит файл: папка её вью, иначе сборка его папки (ближайший asmdef или asmref), в том
        /// числе поверх сборки платформы. Пусто — общий.
        /// </summary>
        public static string OwnerOf(NavigationSettings s, AsmdefMap map, string path)
        {
            path = path.Replace('\\', '/');
            foreach (var kind in Kinds)
            {
                var ids = s.GetIds(kind);
                for (var i = 0; i < ids.Count; i++)
                    if (Inside(path, AppCorePaths.ViewDir(kind, ids[i]))) return s.PlatformOf(kind, i);
            }

            return PlatformOfAssembly(s, map, map.AssemblyOf(path));
        }

        /// <summary>
        /// Платформа, чья это сборка или на чьей она стоит. Пусто — общая, в том числе сборка поверх нескольких платформ
        /// (точка входа под <c>#if</c>): её файлы ничьи.
        /// </summary>
        private static string PlatformOfAssembly(NavigationSettings s, AsmdefMap map, string assembly)
        {
            var owner = string.Empty;
            foreach (var platform in s.Platforms)
            {
                if (platform.Assembly == assembly) return platform.Id;
                if (!map.Reaches(assembly, platform.Assembly)) continue;
                if (owner.Length > 0) return string.Empty;
                owner = platform.Id;
            }

            return owner;
        }

        /// <summary>Есть ли в реестре вью с платформой: тогда раннеру без платформы в билде показывать нечего.</summary>
        internal static bool AnyPlatformView(NavigationSettings s, Func<string, bool> match = null)
        {
            foreach (var kind in Kinds)
                for (var i = 0; i < s.GetIds(kind).Count; i++)
                {
                    var platform = s.PlatformOf(kind, i);
                    if (platform.Length > 0 && (match == null || match(platform))) return true;
                }

            return false;
        }

        /// <summary>Общие вью реестра: подписи.</summary>
        public static List<string> CommonViews(NavigationSettings s)
        {
            var result = new List<string>();
            foreach (var kind in Kinds)
            {
                var ids = s.GetIds(kind);
                for (var i = 0; i < ids.Count; i++)
                    if (s.PlatformOf(kind, i).Length == 0) result.Add($"{AppViewTools.KindName(kind)} {ids[i]}");
            }

            return result;
        }

        /// <summary>Стартовая страница раннера платформы: первая из общих и своих. <c>null</c> — нет.</summary>
        public static string FirstPage(NavigationSettings s, string platform)
        {
            for (var i = 0; i < s.Pages.Count; i++)
            {
                var own = s.PlatformOf(ViewKind.Page, i);
                if (string.IsNullOrEmpty(platform) || own.Length == 0 || own == platform) return s.Pages[i];
            }

            return null;
        }

        private static bool Inside(string path, string dir) =>
            path.Length > dir.Length && path[dir.Length] == '/' && path.StartsWith(dir, StringComparison.OrdinalIgnoreCase);

        /// <summary>«Без платформы» в аргументах команд.</summary>
        private const string NoneName = "none";

        private static bool InAssets(AsmdefMap.Entry entry) =>
            string.IsNullOrEmpty(entry.Path) || entry.Path.StartsWith("Assets/", StringComparison.OrdinalIgnoreCase);

        internal static readonly ViewKind[] Kinds = { ViewKind.Page, ViewKind.Popup, ViewKind.Fragment };

        // ============================================================ правка

        /// <summary>Объявить платформу и её сборку (повторно — сменить сборку).</summary>
        public static AppViewTools.Report Define(string id, string assembly)
        {
            var s = AppRegistry.Require();
            id = (id ?? string.Empty).Trim();
            assembly = (assembly ?? string.Empty).Trim();
            if (!AppNavigation.ValidIdRx.IsMatch(id)) throw new AppToolException($"Платформа «{id}»: только латиница, цифры, «_» и «-».");
            if (string.Equals(id, NoneName, StringComparison.OrdinalIgnoreCase)) throw new AppToolException($"Имя «{NoneName}» занято: так в командах называется «без платформы».");

            var map = AsmdefMap.Read();
            var entry = map.Find(assembly);
            if (entry == null) throw new AppToolException($"Сборки «{assembly}» нет: создайте asmdef под define платформы.");
            if (!InAssets(entry)) throw new AppToolException($"Сборка «{assembly}» — в {entry.Path}: asmdef платформы лежит в Assets, рядом с ним пишется файл её id.");

            if (map.Reaches(map.AssemblyOf(AppCorePaths.ControllersFactoryPath), assembly))
                throw new AppToolException($"Сборка «{assembly}» — общая: код {AppCorePaths.Root} ссылается на неё или лежит в ней.");

            var rows = s.Platforms.ToList();
            foreach (var row in rows)
            {
                if (row.Id == id) continue;
                if (string.Equals(AppNaming.TypeName(row.Id), AppNaming.TypeName(id), StringComparison.OrdinalIgnoreCase))
                    throw new AppToolException($"Платформа «{id}» даёт то же имя класса, что и «{row.Id}».");
                if (row.Assembly == assembly) throw new AppToolException($"Сборка «{assembly}» уже у платформы «{row.Id}».");
            }

            var at = rows.FindIndex(r => r.Id == id);
            var previous = at >= 0 ? rows[at].Assembly : null;
            var defined = new NavigationSettings.PlatformRow { Id = id, Assembly = assembly };
            if (at >= 0) rows[at] = defined;
            else rows.Add(defined);

            // Сборку сменили — код вью платформы переезжает следом. Сначала проверка всех: отказ ничего не меняет.
            var report = new AppViewTools.Report();
            if (at >= 0)
                foreach (var check in new[] { true, false })
                    foreach (var kind in Kinds)
                        for (var i = 0; i < s.GetIds(kind).Count; i++)
                            if (s.PlatformOf(kind, i) == id) PlaceCode(rows, kind, s.GetIds(kind)[i], id, report, previous, check);

            Save(s, rows, s.RequirePlatform, report);
            report.Lines.Insert(0, $"✓ платформа «{id}» → {assembly}");
            return report;
        }

        /// <summary>Убрать платформу. Пока у неё есть вью — отказ.</summary>
        public static AppViewTools.Report Remove(string id)
        {
            var s = AppRegistry.Require();
            if (s.IndexOfPlatform(id) < 0) throw new AppToolException($"Платформы «{id}» нет.");

            foreach (var kind in Kinds)
            {
                var ids = s.GetIds(kind);
                for (var i = 0; i < ids.Count; i++)
                    if (s.PlatformOf(kind, i) == id) throw new AppToolException($"У платформы «{id}» есть вью ({kind} «{ids[i]}») — сначала смените им платформу или удалите.");
            }

            var report = new AppViewTools.Report();
            Save(s, s.Platforms.Where(p => p.Id != id).ToList(), s.RequirePlatform, report);
            report.Lines.Insert(0, $"✓ платформа «{id}» убрана");
            return report;
        }

        /// <summary>Общих вью быть не должно (да) или можно (нет).</summary>
        public static AppViewTools.Report Require(bool required)
        {
            var s = AppRegistry.Require();
            if (required && s.Platforms.Count == 0) throw new AppToolException("Платформ нет — объявите: app.platform.define <имя> --assembly <сборка>.");
            var report = new AppViewTools.Report();
            Save(s, s.Platforms.ToList(), required, report);
            report.Lines.Insert(0, required ? "✓ платформа обязательна" : "✓ общие вью разрешены");
            var common = required ? CommonViews(s) : new List<string>();
            if (common.Count > 0) report.Warn($"общих вью {common.Count}, билд не соберётся, пока у них нет платформы (app.platform.set): {string.Join(", ", common)}");
            return report;
        }

        private static void Save(NavigationSettings s, List<NavigationSettings.PlatformRow> rows, bool required, AppViewTools.Report report)
        {
            Remember(s.Platforms.Concat(rows).Select(p => p.Assembly));
            Undo.RecordObject(s, "Edit App Platforms");
            s.EditorSetPlatforms(rows, required && rows.Count > 0);
            EditorUtility.SetDirty(s);
            AssetDatabase.SaveAssetIfDirty(s);
            Merge(report, AppViewTools.GenerateAll());
        }

        /// <summary>Сменить платформу вью: строка реестра, asmref в его папке, id и фабрики. Пустая — общее.</summary>
        public static AppViewTools.Report SetView(ViewKind kind, string id, string platform)
        {
            var s = AppRegistry.Require();
            var at = s.IndexOf(kind, id);
            if (at < 0) throw new AppToolException($"{kind} «{id}» не зарегистрирован.");
            platform = Normalize(s, platform);
            if (kind == ViewKind.Fragment) CheckOwner(s, s.GetFragment(at).OwnerKind, s.GetFragment(at).Owner, id, platform);

            var report = new AppViewTools.Report();
            PlaceCode(s.Platforms, kind, id, platform, report);
            AppRegistry.SetPlatform(kind, id, platform);
            Merge(report, AppViewTools.GenerateAll());
            report.NeedsCompile = true;
            if (kind != ViewKind.Fragment)
                for (var i = 0; i < s.Fragments.Count; i++)
                {
                    var row = s.GetFragment(i);
                    if (row.OwnerKind == kind && row.Owner == id && row.Platform != platform)
                        report.Warn($"фрагмент «{row.Id}» этого вью — {Name(row.Platform)}: app.platform.set fragment {row.Id} --platform {(platform.Length == 0 ? "none" : platform)}");
                }

            report.Lines.Insert(0, $"✓ {AppViewTools.KindName(kind)} «{id}»: " + (platform.Length == 0 ? "общее" : "платформа " + platform));
            return report;
        }

        /// <summary>Имя платформы для записи: <c>none</c> и пусто — общее; неизвестная — ошибка; обязательная — не пустая.</summary>
        public static string Normalize(NavigationSettings s, string platform)
        {
            platform = (platform ?? string.Empty).Trim();
            if (string.Equals(platform, NoneName, StringComparison.OrdinalIgnoreCase)) platform = string.Empty;
            if (platform.Length == 0)
            {
                if (s.RequirePlatform) throw new AppToolException("Платформа обязательна (--platform): " + string.Join(", ", s.Platforms.Select(p => p.Id)) + ".");
                return platform;
            }

            if (s.IndexOfPlatform(platform) < 0)
                throw new AppToolException($"Платформы «{platform}» нет: " + (s.Platforms.Count == 0 ? "объявите — app.platform.define." : string.Join(", ", s.Platforms.Select(p => p.Id)) + "."));
            return platform;
        }

        internal static void CheckOwner(NavigationSettings s, ViewKind ownerKind, string owner, string id, string platform)
        {
            var at = s.IndexOf(ownerKind, owner);
            if (at < 0) return;
            var expected = s.PlatformOf(ownerKind, at);
            if (expected != platform)
                throw new AppToolException($"Фрагмент «{id}»: платформа — как у владельца «{owner}» ({Name(expected)}), а не {Name(platform)}. Сначала сменяют владельца (app.fragment.set --in), потом платформу.");
        }

        /// <summary>
        /// Папка вью — в сборку платформы: asmref; у общего вью — без неё. Уже компилируется в неё или в сборку поверх неё
        /// (админка поверх десктопа) — не трогаем. Чужой asmref не переписываем: он поставлен не нами и не просто так.
        /// Своим считается asmref на сборку платформы, на прежнюю её сборку (<paramref name="previous"/>) и на сборку,
        /// которой уже нет. <paramref name="check"/> — только проверка: отказ до изменений.
        /// </summary>
        internal static void PlaceCode(IReadOnlyList<NavigationSettings.PlatformRow> platforms, ViewKind kind, string id, string platform,
                                       AppViewTools.Report report, string previous = null, bool check = false)
        {
            var map = AsmdefMap.Read();
            var dir = AppCorePaths.ViewDir(kind, id);
            var assembly = platform.Length == 0 ? null : platforms.First(p => p.Id == platform).Assembly;
            var current = map.AssemblyOf(AppCorePaths.ControllerPath(kind, id));
            if (assembly != null && map.Reaches(current, assembly)) return;

            var former = FormerAssemblies();
            if (previous != null) former.Add(previous);
            bool Foreign(string name) => platforms.Any(p => map.Reaches(name, p.Assembly));
            var asmref = AsmdefMap.AsmrefIn(dir);
            var target = asmref != null ? map.ReferenceOf(asmref) : null;

            // Asmref на бывшую сборку платформы у общего вью снимаем, только если ставили его сами.
            var leftover = target != null && former.Contains(target) && asmref == $"{dir}/{target}.asmref" && File.ReadAllText(asmref) == AsmrefText(target);
            if (assembly == null && !leftover && !Foreign(current) && (map.Find(current) != null || asmref == null)) return;

            if (Directory.Exists(dir) && Directory.GetFiles(dir, "*.asmdef").Length > 0)
                throw new AppToolException($"В {dir} свой asmdef («{current}»): asmref рядом с ним нельзя. Сошлитесь из него на сборку платформы или уберите его.");

            if (asmref != null)
            {
                if (map.Find(target) == null && map.Broken.Count > 0)
                    throw new AppToolException($"{asmref} ведёт в «{target}», а какая это сборка, не понять: не читается {string.Join(", ", map.Broken)}.");
                if (map.Find(target) != null && !former.Contains(target) && platforms.All(p => p.Assembly != target))
                    throw new AppToolException($"{asmref} ведёт в «{target}» — это не сборка платформы, а код в ней не там. Поправьте ссылки сборок или уберите asmref.");
            }

            // Общее вью: без asmref в папке его сборку решает папка выше.
            if (assembly == null)
            {
                var above = map.AssemblyOf(dir);
                if (Foreign(above)) throw new AppToolException($"{dir} лежит внутри сборки «{above}» — это код платформы, общим вью не станет. Уберите asmdef или asmref выше по папкам.");
            }

            if (check) return;

            if (asmref != null)
            {
                if (!AssetDatabase.DeleteAsset(asmref)) throw new AppToolException("Не удалось удалить " + asmref);
                report.Add("✓ снят " + asmref);
                report.NeedsCompile = true;
            }

            if (assembly == null) return;

            AppCoreAssets.EnsureFolder(dir);
            var path = $"{dir}/{assembly}.asmref";
            AppCoreAssets.WriteTextIfChanged(path, AsmrefText(assembly));
            AssetDatabase.ImportAsset(path);
            report.Add("✓ код в сборке: " + path);
            report.NeedsCompile = true;
        }

        private static string AsmrefText(string assembly) => "{\n    \"reference\": \"" + assembly + "\"\n}\n";

        private const string FormerKey = "Exerussus.AppCore.PlatformAssemblies";

        /// <summary>
        /// Сборки, которые были у платформ за этот сеанс редактора. Undo возвращает реестр к прежней сборке или к «платформ
        /// нет» — asmref на снятую сборку иначе выглядел бы чужим. История Undo живёт столько же.
        /// </summary>
        private static HashSet<string> FormerAssemblies() =>
            new(SessionState.GetString(FormerKey, string.Empty).Split(new[] { '\n' }, StringSplitOptions.RemoveEmptyEntries), StringComparer.Ordinal);

        private static void Remember(IEnumerable<string> assemblies)
        {
            var known = FormerAssemblies();
            known.UnionWith(assemblies.Where(a => !string.IsNullOrEmpty(a)));
            SessionState.SetString(FormerKey, string.Join("\n", known));
        }

        /// <summary>Asmref всех вью — к реестру (после Undo: откат ассета файлов не возвращает). Отказ — предупреждение.</summary>
        internal static void PlaceAll(NavigationSettings s, AppViewTools.Report report)
        {
            if (s == null || s.Platforms.Count == 0 && FormerAssemblies().Count == 0) return;
            foreach (var kind in Kinds)
                for (var i = 0; i < s.GetIds(kind).Count; i++)
                {
                    var platform = s.PlatformOf(kind, i);
                    if (platform.Length > 0 && s.IndexOfPlatform(platform) < 0) continue;
                    try { PlaceCode(s.Platforms, kind, s.GetIds(kind)[i], platform, report); }
                    catch (AppToolException e) { report.Warn(e.Message); }
                }
        }

        private static void Merge(AppViewTools.Report into, AppViewTools.Report from)
        {
            into.Lines.AddRange(from.Lines);
            into.Warnings.AddRange(from.Warnings);
            into.NeedsCompile |= from.NeedsCompile;
        }

        // ============================================================ правила

        /// <summary>Нарушения разделения платформ. Пусто — платформ нет или всё разложено верно.</summary>
        public static List<string> Collect(NavigationSettings s)
        {
            var issues = new List<string>();
            if (s == null || s.Platforms.Count == 0 && !AnyPlatformView(s)) return issues;

            var map = AsmdefMap.Read();
            var main = map.AssemblyOf(AppCorePaths.ControllersFactoryPath);
            CheckRules(s, map, main, Facts(s, map), issues);
            CheckFiles(s, map, issues);
            CheckScreens(s, map, issues);
            CheckShared(s, map, issues);
            return issues;
        }

        /// <summary>
        /// Реестр — то, что лежит в файлах: вёрстка по канону, свежие классы действий, id и фабрики. Билд берёт вёрстку из
        /// реестра, а проверки читают файлы: без этой сверки урезанный или разошедшийся после слияния ассет собрался бы молча.
        /// </summary>
        internal static List<string> CheckRegistry(NavigationSettings s)
        {
            var issues = new List<string>();
            var classes = AppRegistry.ActionClassSet(s);
            foreach (var kind in Kinds)
            {
                var ids = s.GetIds(kind);
                for (var i = 0; i < ids.Count; i++)
                    if (AppRegistry.IsOutOfSync(s, kind, i, classes))
                        issues.Add($"{kind} «{ids[i]}»: вёрстка или классы действий в реестре не совпадают с файлами (app.generate).");
            }

            if (!AppNavigation.IsGeneratedUpToDate(s, out var stale)) issues.Add($"{stale} не совпадает с реестром (app.generate).");
            return issues;
        }

        private static List<ViewFact> Facts(NavigationSettings s, AsmdefMap map)
        {
            var byClass = new Dictionary<string, (string label, string platform)>(StringComparer.Ordinal);
            foreach (var kind in new[] { ViewKind.Page, ViewKind.Popup })
            {
                var ids = s.GetIds(kind);
                for (var i = 0; i < ids.Count; i++) byClass[AppNavigation.ClassOf(s, kind, ids[i])] = ($"{kind} «{ids[i]}»", s.PlatformOf(kind, i));
            }

            var classes = AppRegistry.ActionClassSet(s);
            var facts = new List<ViewFact>();
            foreach (var kind in Kinds)
            {
                var ids = s.GetIds(kind);
                for (var i = 0; i < ids.Count; i++)
                {
                    var controller = AppCorePaths.ControllerPath(kind, ids[i]);
                    var fact = new ViewFact
                    {
                        Kind = kind,
                        Id = ids[i],
                        Platform = s.PlatformOf(kind, i),
                        HasController = File.Exists(controller),
                        Targets = new List<(string, string)>(),
                    };
                    if (fact.HasController) fact.Assembly = map.AssemblyOf(controller);

                    string actions;
                    switch (kind)
                    {
                        case ViewKind.Page:
                        {
                            var row = s.GetPage(i);
                            actions = row.Actions;
                            var target = row.Back == PageBackAction.ToPage ? s.IndexOf(ViewKind.Page, row.BackTarget) : -1;
                            if (target >= 0) (fact.LinkLabel, fact.LinkPlatform) = ($"цель «Назад» «{row.BackTarget}»", s.PlatformOf(ViewKind.Page, target));
                            break;
                        }
                        case ViewKind.Popup:
                            actions = s.GetPopup(i).Actions;
                            break;
                        default:
                        {
                            var row = s.GetFragment(i);
                            actions = row.Actions;
                            var owner = s.IndexOf(row.OwnerKind, row.Owner);
                            if (owner >= 0) (fact.LinkLabel, fact.LinkPlatform) = ($"владелец «{row.Owner}»", s.PlatformOf(row.OwnerKind, owner));
                            break;
                        }
                    }

                    // Раннер собирает действия и внутри вложенных шаблонов, а колонка реестра — только по файлу вью.
                    var found = new SortedSet<string>((actions ?? string.Empty).Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries), StringComparer.Ordinal);
                    foreach (var file in LayoutFiles(AppCorePaths.ViewUxmlPath(kind, ids[i])))
                        found.UnionWith(AppRegistry.ReadActionClasses(File.ReadAllText(file), classes).Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries));
                    foreach (var cls in found)
                        if (byClass.TryGetValue(cls, out var target)) fact.Targets.Add(target);
                    facts.Add(fact);
                }
            }

            return facts;
        }

        /// <summary>Правила на данных, без файлов проекта: сборки платформ, вью и их связи.</summary>
        internal static void CheckRules(NavigationSettings s, AsmdefMap map, string mainAssembly, List<ViewFact> views, List<string> issues)
        {
            var platforms = s.Platforms;
            var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var assemblies = new HashSet<string>(StringComparer.Ordinal);
            var gates = new Dictionary<string, string>(StringComparer.Ordinal);
            if (platforms.Count > 0 && string.IsNullOrEmpty(mainAssembly))
                issues.Add($"У {AppCorePaths.Root} нет asmdef: код в Assembly-CSharp видит сборки платформ, а они его — нет.");
            for (var i = 0; i < platforms.Count; i++)
            {
                var p = platforms[i];
                if (string.IsNullOrWhiteSpace(p.Id)) { issues.Add("Платформа без имени в реестре."); continue; }
                if (!ids.Add(AppNaming.TypeName(p.Id))) issues.Add($"Платформа «{p.Id}»: имя повторяется.");

                var entry = map.Find(p.Assembly);
                if (entry == null) { issues.Add($"Платформа «{p.Id}»: сборки «{p.Assembly}» нет (app.platform.define)."); continue; }
                if (!assemblies.Add(p.Assembly)) issues.Add($"Платформа «{p.Id}»: сборка «{p.Assembly}» уже у другой платформы.");
                if (entry.Constraints.Count == 0)
                    issues.Add($"Платформа «{p.Id}»: у сборки «{p.Assembly}» нет Define Constraints — платформу в билде отличают по ним.");
                else
                {
                    if (gates.TryGetValue(entry.Gate, out var other)) issues.Add($"Платформы «{other}» и «{p.Id}»: у сборок одинаковые Define Constraints — в билд попадут обе.");
                    else gates.Add(entry.Gate, p.Id);
                }

                if (!InAssets(entry)) issues.Add($"Платформа «{p.Id}»: asmdef в {entry.Path}, а должен лежать в Assets.");
                if (map.Reaches(mainAssembly, p.Assembly)) issues.Add($"Общая сборка «{mainAssembly}» ссылается на сборку платформы «{p.Id}».");

                for (var j = 0; j < platforms.Count; j++)
                    if (j != i && platforms[j].Assembly != p.Assembly && map.Reaches(p.Assembly, platforms[j].Assembly))
                        issues.Add($"Сборка платформы «{p.Id}» ссылается на сборку платформы «{platforms[j].Id}».");
            }

            foreach (var v in views)
            {
                var label = $"{v.Kind} «{v.Id}»";
                var at = string.IsNullOrEmpty(v.Platform) ? -1 : s.IndexOfPlatform(v.Platform);
                if (!string.IsNullOrEmpty(v.Platform) && at < 0)
                {
                    issues.Add($"{label}: платформы «{v.Platform}» нет в реестре (app.platform.set).");
                    continue;
                }

                if (platforms.Count == 0) continue;
                if (at < 0 && s.RequirePlatform) issues.Add($"{label}: не указана платформа (app.platform.set {AppViewTools.KindName(v.Kind)} {v.Id} --platform …).");

                if (v.HasController)
                {
                    if (at >= 0 && !map.Reaches(v.Assembly, platforms[at].Assembly))
                        issues.Add($"{label}: контроллер в сборке «{v.Assembly ?? "Assembly-CSharp"}», а платформа «{v.Platform}» — это «{platforms[at].Assembly}» (app.platform.set).");
                    for (var i = 0; i < platforms.Count; i++)
                        if (i != at && map.Reaches(v.Assembly, platforms[i].Assembly))
                            issues.Add($"{label} ({Name(v.Platform)}): контроллер в сборке «{v.Assembly}» — это код платформы «{platforms[i].Id}».");
                }

                if (v.LinkLabel != null && !Visible(v.Kind == ViewKind.Fragment, v.Platform, v.LinkPlatform))
                    issues.Add($"{label} ({Name(v.Platform)}): {v.LinkLabel} — {Name(v.LinkPlatform)}.");

                if (v.Targets == null) continue;
                foreach (var (target, platform) in v.Targets)
                    if (!Visible(false, v.Platform, platform)) issues.Add($"{label} ({Name(v.Platform)}): вёрстка ведёт на {target} — {Name(platform)}.");
            }
        }

        /// <summary>Видна ли цель из вью: общая — всем, своей платформы — своим. Фрагмент и владелец — строго одной.</summary>
        internal static bool Visible(bool same, string from, string to)
        {
            from ??= string.Empty;
            to ??= string.Empty;
            return from == to || !same && to.Length == 0;
        }

        internal static string Name(string platform) => string.IsNullOrEmpty(platform) ? "общее" : $"платформа «{platform}»";

        /// <summary>Вёрстка вью не тянет стили, шаблоны, картинки и типы элементов другой платформы.</summary>
        private static void CheckFiles(NavigationSettings s, AsmdefMap map, List<string> issues)
        {
            if (s.Platforms.Count == 0) return;
            var tags = ElementAssemblies();
            foreach (var kind in Kinds)
            {
                var ids = s.GetIds(kind);
                for (var i = 0; i < ids.Count; i++)
                    CheckLayout(s, map, tags, $"{kind} «{ids[i]}»", AppCorePaths.ViewUxmlPath(kind, ids[i]), s.PlatformOf(kind, i), issues);
            }
        }

        private static void CheckLayout(NavigationSettings s, AsmdefMap map, Dictionary<string, string> tags, string label, string uxml, string platform, List<string> issues)
        {
            if (string.IsNullOrEmpty(uxml) || !File.Exists(uxml)) return;
            foreach (var (path, owner) in ForeignFiles(s, map, AssetDatabase.GetDependencies(uxml, true), platform, true))
                issues.Add($"{label} ({Name(platform)}): вёрстка берёт {path} — {Name(owner)}.");

            CheckTypes(s, map, tags, label, uxml, platform, issues);
        }

        /// <summary>Uxml компилятор не проверяет: в редакторе есть обе сборки, а в билде тип элемента просто не найдётся.</summary>
        private static void CheckTypes(NavigationSettings s, AsmdefMap map, Dictionary<string, string> tags, string label, string uxml, string platform, List<string> issues)
        {
            foreach (var (tag, assembly) in LayoutTypes(uxml, tags))
            {
                var owner = PlatformOfAssembly(s, map, assembly);
                if (owner.Length > 0 && owner != platform) issues.Add($"{label} ({Name(platform)}): в вёрстке тип {tag} из сборки «{assembly}» — {Name(owner)}.");
            }
        }

        /// <summary>Файл вёрстки и все вложенные в него шаблоны.</summary>
        private static IEnumerable<string> LayoutFiles(string uxml) =>
            File.Exists(uxml)
                ? AssetDatabase.GetDependencies(uxml, true).Where(p => p.EndsWith(".uxml", StringComparison.OrdinalIgnoreCase) && File.Exists(p))
                : Array.Empty<string>();

        /// <summary>Типы вёрстки (теги и атрибуты вида «Тип, Сборка») и их сборки, вместе с вложенными шаблонами.</summary>
        private static List<(string type, string assembly)> LayoutTypes(string uxml, Dictionary<string, string> tags)
        {
            var result = new List<(string, string)>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var file in LayoutFiles(uxml))
            {
                XDocument doc;
                try { doc = XDocument.Parse(File.ReadAllText(file)); }
                catch (System.Xml.XmlException) { continue; }   // о неразбираемой вёрстке говорит валидатор

                foreach (var el in doc.Descendants())
                {
                    var ns = el.Name.NamespaceName;
                    var tag = ns.Length > 0 ? ns + "." + el.Name.LocalName : el.Name.LocalName;
                    if (tags.TryGetValue(tag, out var assembly) && seen.Add(tag)) result.Add((tag, assembly));

                    foreach (var attribute in el.Attributes())
                    {
                        if (!attribute.Name.LocalName.EndsWith("type", StringComparison.OrdinalIgnoreCase)) continue;
                        var parts = attribute.Value.Split(',');
                        if (parts.Length >= 2 && seen.Add(attribute.Value)) result.Add((parts[0].Trim(), parts[1].Trim()));
                    }
                }
            }

            return result;
        }

        /// <summary>Сборки типов, доступных вёрстке: полное имя тега → сборка.</summary>
        private static Dictionary<string, string> ElementAssemblies()
        {
            var result = new Dictionary<string, string>(StringComparer.Ordinal);
            void Add(Type type, string name)
            {
                var assembly = type.Assembly.GetName().Name;
                var ns = string.IsNullOrEmpty(type.Namespace) ? string.Empty : type.Namespace + ".";
                result[ns + type.Name] = assembly;
                if (type.FullName != null) result[type.FullName.Replace('+', '.')] = assembly;
                if (!string.IsNullOrEmpty(name)) result[ns + name] = assembly;
            }

            foreach (var type in TypeCache.GetTypesWithAttribute<UxmlElementAttribute>())
                Add(type, (Attribute.GetCustomAttribute(type, typeof(UxmlElementAttribute), false) as UxmlElementAttribute)?.name);
            foreach (var type in TypeCache.GetTypesWithAttribute<UxmlObjectAttribute>()) Add(type, null);
            return result;
        }

        /// <summary>
        /// Скрины (загрузка, ошибка, крит) — общие: ни код, ни файлы платформ им не доступны. Выключенный — тоже: его
        /// вёрстка остаётся в реестре и едет в билд, а контроллер — в фабрике.
        /// </summary>
        private static void CheckScreens(NavigationSettings s, AsmdefMap map, List<string> issues)
        {
            if (s.Platforms.Count == 0) return;
            var tags = ElementAssemblies();
            foreach (var kind in AppScreens.Kinds)
            {
                var row = s.GetScreen(kind);
                if (row.Tree != null) CheckLayout(s, map, tags, $"Скрин {AppScreens.Name(kind)}", AssetDatabase.GetAssetPath(row.Tree), string.Empty, issues);

                var typeName = row.ControllerType?.Trim();
                if (string.IsNullOrEmpty(typeName)) continue;
                foreach (var type in TypeCache.GetTypesDerivedFrom<Screens.AppScreenController>())
                {
                    if (type.FullName != typeName) continue;
                    foreach (var platform in s.Platforms)
                        if (map.Reaches(type.Assembly.GetName().Name, platform.Assembly))
                            issues.Add($"Скрин {AppScreens.Name(kind)} (общее): контроллер в сборке «{type.Assembly.GetName().Name}» — это код платформы «{platform.Id}».");
                }
            }
        }

        /// <summary>Общие тема, настройки панели и шаблоны UI-сервисов: действуют на вью всех платформ и едут в любой билд.</summary>
        private static void CheckShared(NavigationSettings s, AsmdefMap map, List<string> issues)
        {
            if (s.Platforms.Count == 0) return;
            var tags = ElementAssemblies();
            foreach (var shared in new[] { AppCorePaths.AppThemePath, AppCorePaths.PanelSettingsPath, AppCorePaths.UiSettingsPath })
            {
                if (!File.Exists(shared)) continue;
                var files = AssetDatabase.GetDependencies(shared, true);
                foreach (var (path, owner) in ForeignFiles(s, map, files, string.Empty)) issues.Add($"{shared} (общее): берёт {path} — {Name(owner)}.");
                foreach (var uxml in files)
                    if (uxml.EndsWith(".uxml", StringComparison.OrdinalIgnoreCase)) CheckTypes(s, map, tags, $"{shared}, {uxml}", uxml, string.Empty, issues);
            }
        }

        /// <summary>
        /// Файлы платформ, кроме своей. Код — только по просьбе (<paramref name="scripts"/>): у компонентов сцены под define
        /// другой платформы это обычное дело, а во вёрстке — тип, которого в билде не будет.
        /// </summary>
        internal static List<(string path, string owner)> ForeignFiles(NavigationSettings s, AsmdefMap map, IEnumerable<string> paths, string own, bool scripts = false)
        {
            var result = new List<(string, string)>();
            foreach (var path in paths)
            {
                if (!scripts && path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase)) continue;
                var owner = OwnerOf(s, map, path);
                if (owner.Length > 0 && owner != own) result.Add((path, owner));
            }

            return result;
        }
    }
}
