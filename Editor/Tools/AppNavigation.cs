using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Exerussus.AppCore.Navigation;
using Exerussus.AppCore.Views;
using UnityEditor;

namespace Exerussus.AppCore.Editor
{
    /// <summary>
    /// Реестр id вью и всё, что из него генерируется: записи навигации в <see cref="NavigationSettings"/>,
    /// <c>Navigation.uss</c>, <c>NavTargets.cs</c>. Без окон и диалогов — для инструментов (CLI, автоматизация).
    /// </summary>
    /// <remarks>
    /// Формат сгенерированных файлов совпадает со страницей App в Nexus: оба пути пишут одно и то же, файлы
    /// не «дёргаются» между ними.
    /// </remarks>
    public static class AppNavigation
    {
        /// <summary>Стандартная цель «назад» — класс есть всегда.</summary>
        public const string BackTargetId = "back-page";

        public const string DefaultPostfix = "__navigation";

        /// <summary>Класс «назад» — свой у AppCore, аффиксы проекта на него не действуют.</summary>
        public const string BackClassName = global::Exerussus.AppCore.Views.ViewTable.BackClass;

        /// <summary>Класс кнопки-сигнала.</summary>
        public const string SignalClassName = global::Exerussus.AppCore.Views.ViewTable.SignalClass;

        public static readonly Regex ValidClassRx = new(@"^[A-Za-z_][A-Za-z0-9_\-]*$", RegexOptions.Compiled);

        /// <summary>Допустимый id: латиница, цифры, «_» и «-», не пустой, без пробелов.</summary>
        public static readonly Regex ValidIdRx = new(@"^[A-Za-z0-9_\-]+$", RegexOptions.Compiled);

        public static string DefaultPrefix(ViewKind kind) => kind == ViewKind.Popup ? "open-" : "to-";

        public static string Compose(string prefix, string postfix, string id)
            => $"{prefix}{(id ?? string.Empty).Trim().ToLowerInvariant()}{postfix}";

        /// <summary>Аффиксы вида из NavigationSettings; пусто — дефолт.</summary>
        public static (string prefix, string postfix) Affixes(NavigationSettings s, ViewKind kind)
        {
            string p = null, q = null;
            if (s != null)
            {
                p = kind == ViewKind.Popup ? s.PopupPrefix : s.PagePrefix;
                q = kind == ViewKind.Popup ? s.PopupPostfix : s.PagePostfix;
            }

            return (string.IsNullOrEmpty(p) ? DefaultPrefix(kind) : p, string.IsNullOrEmpty(q) ? DefaultPostfix : q);
        }

        /// <summary>Навигационный класс вью (у фрагментов классов нет — null).</summary>
        public static string ClassOf(NavigationSettings s, ViewKind kind, string id)
        {
            if (kind == ViewKind.Fragment) return null;
            var (prefix, postfix) = Affixes(s, kind);
            return Compose(prefix, postfix, id);
        }

        /// <summary>Индекс id вью (позиция в реестре + 1), как в <c>NavTargets</c>. 0 — id нет в реестре.</summary>
        public static int IndexOf(NavigationSettings s, ViewKind kind, string id) => s != null ? s.IndexOf(kind, id) + 1 : 0;

        // ============================================================ реестр

        /// <summary>Контроллер с таким id назывался бы как базовый класс пакета (<c>app</c> → <c>AppPageController</c>) и сломал бы все остальные.</summary>
        public static bool IsReservedId(ViewKind kind, string id) =>
            string.Equals(AppNaming.ControllerName((id ?? string.Empty).Trim(), kind), ViewCodeGenerator.BaseTypeName(kind), StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// Зарегистрированный id с тем же именем типа (<c>null</c> — нет). Папка вью, контроллер и <c>.Elements.cs</c> называются
        /// по типу, а на Windows и macOS регистр в путях не различается: <c>gameover</c> затёр бы файлы <c>game_over</c>.
        /// </summary>
        public static string TypeTwin(NavigationSettings s, ViewKind kind, string id)
        {
            var type = AppNaming.TypeName(id, kind);
            foreach (var existing in s.GetIds(kind))
                if (existing != id && string.Equals(AppNaming.TypeName(existing, kind), type, StringComparison.OrdinalIgnoreCase))
                    return existing;
            return null;
        }

        /// <summary>Проблема id для вида (null — id годится): формат, повтор, совпадение класса.</summary>
        public static string CheckNewId(ViewKind kind, string id)
        {
            id = (id ?? string.Empty).Trim();
            if (id.Length == 0) return "пустой id";
            if (!ValidIdRx.IsMatch(id)) return $"id «{id}»: только латиница, цифры, «_» и «-»";
            if (IsReservedId(kind, id)) return $"id «{id}» занят самим AppCore: контроллер назывался бы как его базовый класс {ViewCodeGenerator.BaseTypeName(kind)}";

            var s = AppCoreAssets.FindNavigationSettings();
            if (s == null) return null;
            if (s.GetIds(kind).Contains(id)) return $"id «{id}» уже зарегистрирован ({kind})";

            var twin = TypeTwin(s, kind, id);
            if (twin != null)
                return $"id «{id}» даёт то же имя типа «{AppNaming.TypeName(id, kind)}», что и «{twin}» ({kind}): у них были бы общие папка и контроллер";

            var cls = ClassOf(s, kind, id);
            if (cls == null) return null;
            if (!ValidClassRx.IsMatch(cls)) return $"класс «{cls}» недопустим";
            if (cls is global::Exerussus.AppCore.Views.ViewTable.BackClass or global::Exerussus.AppCore.Views.ViewTable.SignalClass) return $"класс «{cls}» занят самим AppCore («назад», сигнал)";
            foreach (var other in new[] { ViewKind.Page, ViewKind.Popup })
                foreach (var existing in s.GetIds(other))
                    if (string.Equals(ClassOf(s, other, existing), cls, StringComparison.Ordinal))
                        return $"класс «{cls}» уже занят ({other} «{existing}»)";
            return null;
        }

        /// <summary>Добавить id в реестр и перегенерировать навигацию. <c>false</c> — уже был.</summary>
        public static bool Register(ViewKind kind, string id)
        {
            id = (id ?? string.Empty).Trim();
            var s = AppCoreAssets.RequireNavigationSettings();
            if (s.GetIds(kind).Contains(id)) return false;

            var problem = CheckNewId(kind, id);
            if (problem != null) throw new InvalidOperationException(problem);

            var ids = new List<string>(s.GetIds(kind)) { id };
            Undo.RecordObject(s, "Register App View Id");
            s.EditorSetIds(kind, ids);
            Regenerate(s);
            return true;
        }

        /// <summary>
        /// Убрать id из реестра и перегенерировать навигацию. <paramref name="stripClasses"/> — снять его
        /// навигационный класс со всех uxml проекта (число правок — в <paramref name="uxmlChanged"/>).
        /// </summary>
        public static bool Unregister(ViewKind kind, string id, bool stripClasses, out int uxmlChanged)
        {
            uxmlChanged = 0;
            var s = AppCoreAssets.FindNavigationSettings();
            if (s == null || !s.GetIds(kind).Contains(id)) return false;

            var cls = ClassOf(s, kind, id);
            var ids = new List<string>(s.GetIds(kind));
            ids.RemoveAll(x => string.Equals(x, id, StringComparison.Ordinal));
            Undo.RecordObject(s, "Unregister App View Id");
            s.EditorSetIds(kind, ids);
            Regenerate(s);

            if (stripClasses && cls != null)
                uxmlChanged = RewriteClassInAllUxml(new Dictionary<string, string>(StringComparer.Ordinal) { [cls] = null });
            return true;
        }

        /// <summary>Перезаписать записи навигации, <c>Navigation.uss</c> и <c>NavTargets.cs</c> из реестра.</summary>
        public static string Regenerate(NavigationSettings s = null)
        {
            s ??= AppCoreAssets.RequireNavigationSettings();
            s.EditorSetEntries(BuildEntries(s));
            EditorUtility.SetDirty(s);
            AssetDatabase.SaveAssetIfDirty(s);

            WriteNavigationUss(s);
            var synced = AppRegistry.SyncAll(s);

            // Скрины — тоже: новый реестр сразу получает стандартную вёрстку пакета, а не код-фолбэк.
            var screens = AppScreens.Sync(s, out var screenControllers);
            if (screenControllers) ViewCodeGenerator.WriteControllerFactory(s, out _);

            WriteNavTargets(s, out var report);
            return report + (synced > 0 ? $"; реестр: обновлено строк {synced}" : string.Empty) +
                   (screens.Count > 0 ? "; " + string.Join("; ", screens) : string.Empty);
        }

        // ============================================================ Navigation.uss

        /// <summary>Полностью перезаписывает Navigation.uss: класс на каждую страницу и попап + стандартные.</summary>
        public static bool WriteNavigationUss(NavigationSettings s)
        {
            var sb = new StringBuilder();
            sb.AppendLine("/* ============================================================");
            sb.AppendLine("   Navigation.uss — AUTO-GENERATED by Nexus / App.");
            sb.AppendLine("   One class per id: prefix + id.ToLower() + postfix.");
            sb.AppendLine("   Rebuilt from scratch on every Apply. Do not hand-edit.");
            sb.AppendLine("   ============================================================ */");
            sb.AppendLine();

            AppendSection(sb, s, ViewKind.Page, "Pages (PageId)", "PageId");
            AppendSection(sb, s, ViewKind.Popup, "Popups (PopupId)", "PopupId");

            // Имя «назад» от аффиксов проекта не зависит: раннер знает только его.
            sb.AppendLine("/* ----- standard navigation classes (always present) ----- */");
            sb.Append('.').Append(global::Exerussus.AppCore.Views.ViewTable.BackClass).AppendLine(" {");
            sb.AppendLine("}");

            var changed = AppCoreAssets.WriteTextIfChanged(AppCorePaths.NavigationUssPath, sb.ToString());
            if (changed) AssetDatabase.ImportAsset(AppCorePaths.NavigationUssPath);
            return changed;
        }

        private static void AppendSection(StringBuilder sb, NavigationSettings s, ViewKind kind, string title, string uidType)
        {
            var ids = s != null ? s.GetIds(kind) : Array.Empty<string>();
            if (ids.Count == 0) return;

            var (prefix, postfix) = Affixes(s, kind);
            sb.AppendLine($"/* ---- {title} ---- */");
            sb.AppendLine();

            foreach (var id in ids)
            {
                sb.AppendLine($".{Compose(prefix, postfix, id)} {{");
                sb.AppendLine($"    /* -> {uidType} \"{id}\" #{IndexOf(s, kind, id)} */");
                sb.AppendLine("}");
                sb.AppendLine();
            }
        }

        /// <summary>Записи «класс → цель» для рантайма (NavigationLink).</summary>
        public static List<NavigationSettings.NavigationEntry> BuildEntries(NavigationSettings s)
        {
            var entries = new List<NavigationSettings.NavigationEntry>();
            foreach (var kind in new[] { ViewKind.Page, ViewKind.Popup })
            {
                var (prefix, postfix) = Affixes(s, kind);
                foreach (var id in s.GetIds(kind))
                    entries.Add(new NavigationSettings.NavigationEntry
                    {
                        ClassName = Compose(prefix, postfix, id),
                        Bound = true,
                        Kind = kind == ViewKind.Popup ? NavigationSettings.EntryKind.Popup : NavigationSettings.EntryKind.Page,
                        Page = id,
                    });
            }

            return entries;
        }

        // ============================================================ NavTargets.cs

        /// <summary>Перезаписывает NavTargets.cs: PageId, PopupId и FragmentId на каждый id.</summary>
        public static bool WriteNavTargets(NavigationSettings s, out string report)
        {
            var pages = s != null ? s.Pages : Array.Empty<string>();
            var popups = s != null ? s.Popups : Array.Empty<string>();
            var fragments = s != null ? s.Fragments : Array.Empty<string>();

            // Фабрика зависит от того же реестра — пишется всегда, в том числе пустой: иначе после удаления
            // последнего вью в ней остался бы new удалённого класса.
            var changed = ViewCodeGenerator.WriteControllerFactory(s, out var factoryReport);

            var files = BuildTargetFiles(s);
            var written = new List<string>();
            foreach (var (path, text) in files)
            {
                if (!AppCoreAssets.WriteTextIfChanged(path, text)) continue;
                AssetDatabase.ImportAsset(path);
                written.Add(path);
            }

            foreach (var stale in StaleTargetFiles(s, files))
            {
                if (!AssetDatabase.DeleteAsset(stale)) File.Delete(stale);
                written.Add("удалён " + stale);
            }

            changed |= written.Count > 0;
            var lost = LostPlatforms(s);
            if (lost.Count > 0) factoryReport += $"; ВНИМАНИЕ: сборок платформ нет ({string.Join(", ", lost)}) — их id не записаны, прежние файлы не тронуты";
            if (files.Count == 0)
            {
                report = "Id нет — NavTargets.cs не тронут" + (written.Count > 0 ? ", " + string.Join(", ", written) : string.Empty) + "; " + factoryReport;
                return changed;
            }

            report = $"NavTargets: {pages.Count} PageId, {popups.Count} PopupId, {fragments.Count} FragmentId" +
                     (written.Count > 0 ? " → " + string.Join(", ", written) : " (без изменений)") + "; " + factoryReport;
            return changed;
        }

        private const string TargetsMarker = "// <auto-generated> Generated by App (Nexus) editor. Do not edit by hand. </auto-generated>";
        private const string TargetsFilePrefix = "NavTargets.";

        /// <summary>
        /// Файлы id: общие — в <c>NavTargets.cs</c>, платформы — в <c>NavTargets.&lt;Платформа&gt;.cs</c> рядом с asmdef её
        /// сборки: код другой платформы такого имени не видит. Файл платформы есть и без вью — по нему сборка не пуста.
        /// Платформа без найденной сборки пропускается, о ней скажет проверка.
        /// </summary>
        public static List<(string path, string text)> BuildTargetFiles(NavigationSettings s)
        {
            var files = new List<(string, string)>();
            var common = BuildNavTargets(s);
            if (common != null) files.Add((AppCorePaths.NavTargetsPath, common));
            if (s == null || s.Platforms.Count == 0) return files;

            var map = AsmdefMap.Read();
            foreach (var platform in s.Platforms)
            {
                var dir = map.Find(platform.Assembly)?.Dir;
                if (!string.IsNullOrEmpty(dir)) files.Add((dir + "/" + TargetsFilePrefix + AppNaming.TypeName(platform.Id) + ".cs", BuildNavTargets(s, platform.Id)));
            }

            return files;
        }

        /// <summary>Платформы, чьей сборки в проекте нет (asmdef переименован, удалён, не читается), и платформы вью, которых нет в реестре.</summary>
        private static List<string> LostPlatforms(NavigationSettings s)
        {
            var lost = new List<string>();
            if (s == null || s.Platforms.Count == 0 && !AppPlatforms.AnyPlatformView(s)) return lost;
            var map = AsmdefMap.Read();
            foreach (var platform in s.Platforms)
                if (map.Find(platform.Assembly) == null) lost.Add($"{platform.Id} → {platform.Assembly}");
            foreach (var kind in new[] { ViewKind.Page, ViewKind.Popup, ViewKind.Fragment })
                for (var i = 0; i < s.GetIds(kind).Count; i++)
                {
                    var own = s.PlatformOf(kind, i);
                    if (own.Length > 0 && s.IndexOfPlatform(own) < 0 && !lost.Contains(own + " → нет в реестре")) lost.Add(own + " → нет в реестре");
                }

            return lost;
        }

        /// <summary>
        /// Файлы id платформ на диске, которых нет в плане (платформу убрали или её сборка переехала). Пока хоть одна сборка
        /// не нашлась, лишних нет: чей это файл, не понять, а с ним пропали бы и id.
        /// </summary>
        private static List<string> StaleTargetFiles(NavigationSettings s, List<(string path, string text)> planned)
        {
            var result = new List<string>();
            if (LostPlatforms(s).Count > 0) return result;
            foreach (var path in FindPlatformTargetFiles())
                if (planned.All(f => !string.Equals(f.path, path, StringComparison.OrdinalIgnoreCase))) result.Add(path);
            return result;
        }

        /// <summary>Сгенерированные файлы id платформ в <c>Assets</c>: по имени, метке в первой строке и классу.</summary>
        public static List<string> FindPlatformTargetFiles()
        {
            var result = new List<string>();
            foreach (var guid in AssetDatabase.FindAssets("NavTargets t:MonoScript", new[] { "Assets" }))
            {
                var path = AssetDatabase.GUIDToAssetPath(guid);
                if (IsPlatformTargetFile(path) && !result.Contains(path)) result.Add(path);
            }

            result.Sort(StringComparer.Ordinal);
            return result;
        }

        internal static bool IsPlatformTargetFile(string path)
        {
            if (string.Equals(path, AppCorePaths.NavTargetsPath, StringComparison.OrdinalIgnoreCase)) return false;
            var name = Path.GetFileName(path);
            // «NavTargets.cs» под другим asmdef — чужая копия, а не файл платформы: у того между точками есть имя.
            if (name.Length <= TargetsFilePrefix.Length + ".cs".Length) return false;
            if (!name.StartsWith(TargetsFilePrefix, StringComparison.Ordinal) || !name.EndsWith(".cs", StringComparison.Ordinal)) return false;
            var platform = name.Substring(TargetsFilePrefix.Length, name.Length - TargetsFilePrefix.Length - ".cs".Length);
            try
            {
                var text = File.ReadAllText(path);
                return text.StartsWith(TargetsMarker, StringComparison.Ordinal) && Regex.IsMatch(text, @"\bclass NavTargets" + Regex.Escape(platform) + @"\s");
            }
            catch (IOException) { return false; }
        }

        /// <summary>Класс с id вью: общие — <c>NavTargets</c>, платформы — <c>NavTargetsMobile</c>.</summary>
        public static string TargetsClass(string platform) =>
            "NavTargets" + (string.IsNullOrEmpty(platform) ? string.Empty : AppNaming.TypeName(platform));

        /// <summary>Текст NavTargets.cs (общие вью); <c>null</c> — в реестре нет ни одного id. Индексы = позиции в реестре.</summary>
        public static string BuildNavTargets(NavigationSettings s) => BuildNavTargets(s, string.Empty);

        /// <summary>Текст файла id платформы; пустая — общие вью.</summary>
        public static string BuildNavTargets(NavigationSettings s, string platform)
        {
            var pages = s != null ? s.Pages : Array.Empty<string>();
            var popups = s != null ? s.Popups : Array.Empty<string>();
            var fragments = s != null ? s.Fragments : Array.Empty<string>();
            if (string.IsNullOrEmpty(platform) && pages.Count + popups.Count + fragments.Count == 0) return null;

            var body = new StringBuilder();
            body.AppendLine(TargetsMarker);
            body.AppendLine("using Exerussus.AppCore.Navigation;");
            body.AppendLine("using Exerussus.AppCore.Views;");
            body.AppendLine();
            body.AppendLine($"namespace {AppCorePaths.GeneratedNamespace}");
            body.AppendLine("{");
            body.AppendLine($"    public static partial class {TargetsClass(platform)}");
            body.AppendLine("    {");

            var used = new HashSet<string>(StringComparer.Ordinal);
            var blocks = 0;
            blocks += Emit(body, used, s, ViewKind.Page, platform, "PageId", "_Page", blocks);
            blocks += Emit(body, used, s, ViewKind.Popup, platform, "PopupId", "_Popup", blocks);
            blocks += Emit(body, used, s, ViewKind.Fragment, platform, "FragmentId", "_Fragment", blocks);

            body.AppendLine("    }");
            body.AppendLine("}");
            return body.ToString();
        }

        /// <summary>
        /// Сгенерированные файлы совпадают с реестром. Id — позиции в реестре, поэтому Undo, слияние веток
        /// или ручная правка ассета без перегенерации тихо сдвигают NavTargets на чужие вью.
        /// </summary>
        public static bool IsGeneratedUpToDate(NavigationSettings s, out string stale)
        {
            stale = EntriesUpToDate(s) ? null : AppCorePaths.NavigationSettingsPath + " (классы навигации)";
            if (stale != null) return false;

            var targets = BuildTargetFiles(s);
            foreach (var (path, text) in targets)
                if (!SameText(path, text)) { stale = path; break; }

            if (stale == null)
            {
                var old = StaleTargetFiles(s, targets);
                if (old.Count > 0) stale = old[0];
            }

            if (stale == null)
            {
                var factories = ViewCodeGenerator.BuildControllerFactories(s);
                foreach (var f in factories)
                    if (!SameText(f.Path, f.Text)) { stale = f.Path; break; }

                if (stale == null)
                {
                    var leftovers = ViewCodeGenerator.StaleFactoryFiles(factories);
                    if (leftovers.Count > 0) stale = leftovers[0];
                }
            }
            return stale == null;
        }

        /// <summary>Записи «класс → цель» в ассете — те, что следуют из его же id. Слияние веток легко теряет часть.</summary>
        public static bool EntriesUpToDate(NavigationSettings s)
        {
            if (s == null) return true;
            var expected = new HashSet<(string, NavigationSettings.EntryKind, string)>();
            foreach (var e in BuildEntries(s)) expected.Add((e.ClassName, e.Kind, e.Page));
            var count = 0;
            foreach (var e in s.Entries)
            {
                if (!e.Bound || !expected.Contains((e.ClassName, e.Kind, e.Page))) return false;
                count++;
            }

            return count == expected.Count;
        }

        private static bool SameText(string path, string expected)
        {
            if (!File.Exists(path)) return false;
            return string.Equals(File.ReadAllText(path).Replace("\r\n", "\n"), expected.Replace("\r\n", "\n"), StringComparison.Ordinal);
        }

        /// <summary>Имя поля NavTargets для id: <c>main_menu</c> → <c>MainMenu_Page</c> (без учёта дублей).</summary>
        public static string NavTargetName(ViewKind kind, string id) => AppNaming.TypeName(id) + kind switch
        {
            ViewKind.Popup => "_Popup",
            ViewKind.Fragment => "_Fragment",
            _ => "_Page",
        };

        private static int Emit(StringBuilder sb, HashSet<string> used, NavigationSettings s, ViewKind kind, string platform,
                                string type, string suffix, int blocksBefore)
        {
            var ids = s.GetIds(kind);
            var any = false;

            for (var i = 0; i < ids.Count; i++)
            {
                if (!string.Equals(s.PlatformOf(kind, i), platform, StringComparison.Ordinal)) continue;
                if (!any && blocksBefore > 0) sb.AppendLine();
                any = true;
                var ident = Unique(used, AppNaming.TypeName(ids[i]) + suffix);
                sb.AppendLine($"        public static readonly {type} {ident} = new {type}({i + 1}); // \"{Escape(ids[i])}\"");
            }

            return any ? 1 : 0;
        }

        private static string Unique(HashSet<string> used, string ident)
        {
            var baseId = ident;
            var i = 2;
            while (!used.Add(ident)) ident = baseId + "_" + i++;
            return ident;
        }

        private static string Escape(string s) => (s ?? string.Empty).Replace("\\", "\\\\").Replace("\"", "\\\"");

        // ============================================================ uxml: классы

        private static readonly Regex ClassAttrRx =
            new(@"class\s*=\s*(?<q>[""'])(?<val>.*?)\k<q>", RegexOptions.Compiled | RegexOptions.Singleline);

        private static readonly char[] WS = { ' ', '\t', '\n', '\r' };

        /// <summary>
        /// Переименовать (значение — новый класс) или снять (null) классы во всех uxml проекта одним проходом.
        /// Возвращает число изменённых файлов.
        /// </summary>
        public static int RewriteClassInAllUxml(Dictionary<string, string> map)
        {
            var changedFiles = 0;
            foreach (var guid in AssetDatabase.FindAssets("t:VisualTreeAsset", new[] { "Assets" }))
            {
                var path = AssetDatabase.GUIDToAssetPath(guid);
                if (string.IsNullOrEmpty(path) || !path.EndsWith(".uxml", StringComparison.OrdinalIgnoreCase)) continue;

                string text;
                try
                {
                    text = File.ReadAllText(path);
                }
                catch (IOException)
                {
                    continue;
                }

                var result = RewriteTokens(text, map, out var changed);
                if (!changed) continue;
                File.WriteAllText(path, result);
                AssetDatabase.ImportAsset(path);
                changedFiles++;
            }

            return changedFiles;
        }

        /// <summary>Сколько раз класс стоит в uxml проекта.</summary>
        public static int CountClassUses(string cls)
        {
            var count = 0;
            foreach (var guid in AssetDatabase.FindAssets("t:VisualTreeAsset", new[] { "Assets" }))
            {
                var path = AssetDatabase.GUIDToAssetPath(guid);
                if (string.IsNullOrEmpty(path) || !path.EndsWith(".uxml", StringComparison.OrdinalIgnoreCase)) continue;
                try
                {
                    foreach (Match m in ClassAttrRx.Matches(File.ReadAllText(path)))
                        foreach (var t in m.Groups["val"].Value.Split(WS, StringSplitOptions.RemoveEmptyEntries))
                            if (string.Equals(t, cls, StringComparison.Ordinal))
                                count++;
                }
                catch (IOException)
                {
                    // нечитаемый файл — пропускаем
                }
            }

            return count;
        }

        /// <summary>Единый проход: каждый токен ищется в map ровно один раз → цепочки X→Y→Z не возникают.</summary>
        public static string RewriteTokens(string text, Dictionary<string, string> map, out bool changed)
        {
            var any = false;
            var result = ClassAttrRx.Replace(text, m =>
            {
                var grp = m.Groups["val"];
                var parts = grp.Value.Split(WS, StringSplitOptions.RemoveEmptyEntries);
                var list = new List<string>(parts.Length);
                var local = false;

                foreach (var t in parts)
                {
                    if (map.TryGetValue(t, out var repl))
                    {
                        local = true;
                        if (repl == null) continue;
                        if (!list.Contains(repl)) list.Add(repl);
                    }
                    else if (!list.Contains(t))
                    {
                        list.Add(t);
                    }
                }

                if (!local) return m.Value;
                any = true;

                var rel = grp.Index - m.Index;
                return m.Value.Substring(0, rel) + string.Join(" ", list) + m.Value.Substring(rel + grp.Length);
            });

            changed = any;
            return result;
        }
    }
}
