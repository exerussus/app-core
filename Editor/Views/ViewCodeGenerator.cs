using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using UnityEditor;
using UnityEngine;
using Exerussus.AppCore.Views;
using Unity.Scripting.LifecycleManagement;

namespace Exerussus.AppCore.Editor
{
    /// <summary>
    /// Кодогенерация вью: контроллер <c>&lt;Type&gt;&lt;Kind&gt;Controller</c> и его вторая половина
    /// <c>.Elements.cs</c> с типизированными полями всех именованных элементов uxml.
    /// </summary>
    /// <remarks>
    /// <para>
    /// В поля попадает КАЖДЫЙ элемент с атрибутом <c>name</c>: уникальное имя в вёрстке — это
    /// уже намерение к ней привязаться, отдельная пометка не нужна. Повтор имени — ошибка
    /// валидатора, и поле для такого имени не создаётся.
    /// </para>
    /// <para>
    /// Тип поля берётся из uxml как есть: namespace xml-тега в UXML — это namespace C#-типа
    /// (<c>ui:Button</c> → <c>UnityEngine.UIElements.Button</c>, <c>ac:FragmentHost</c> →
    /// <c>Exerussus.AppCore.Views.FragmentHost</c>).
    /// </para>
    /// </remarks>
    [NoAutoStaticsCleanup]
    public static class ViewCodeGenerator
    {
        public sealed class NamedElement
        {
            public string Name;
            public string TypeName;
            public string Field;
        }

        private const string DefaultUiNamespace = "UnityEngine.UIElements";

        private static readonly HashSet<string> SkippedTags = new(StringComparer.Ordinal)
        {
            "UXML", "Template", "Style", "AttributeOverrides",
        };

        // ============================================================ разбор uxml

        /// <summary>Именованные элементы вёрстки. Повторы имён — в <paramref name="duplicates"/>.</summary>
        public static List<NamedElement> ReadNamedElements(string uxmlText, out List<string> duplicates,
                                                          out List<string> skipped)
        {
            duplicates = new List<string>();
            skipped = new List<string>();
            var result = new List<NamedElement>();
            if (string.IsNullOrWhiteSpace(uxmlText)) return result;

            var doc = XDocument.Parse(uxmlText, LoadOptions.None);
            var byName = new Dictionary<string, int>(StringComparer.Ordinal);

            foreach (var el in doc.Descendants())
            {
                var local = el.Name.LocalName;
                if (SkippedTags.Contains(local)) continue;

                var name = ((string)el.Attribute("name"))?.Trim();
                if (string.IsNullOrEmpty(name)) continue;

                byName.TryGetValue(name, out var count);
                byName[name] = count + 1;
            }

            var usedFields = new HashSet<string>(StringComparer.Ordinal);
            var emitted = new HashSet<string>(StringComparer.Ordinal);

            foreach (var el in doc.Descendants())
            {
                var local = el.Name.LocalName;
                if (SkippedTags.Contains(local)) continue;

                var name = ((string)el.Attribute("name"))?.Trim();
                if (string.IsNullOrEmpty(name)) continue;

                if (byName[name] > 1)
                {
                    if (!duplicates.Contains(name)) duplicates.Add(name);
                    continue;
                }

                var ns = el.Name.NamespaceName;
                if (string.IsNullOrEmpty(ns)) ns = DefaultUiNamespace;

                // Редакторные элементы не существуют в плеере — рантайм-поле под них не скомпилируется.
                if (ns.StartsWith("UnityEditor", StringComparison.Ordinal))
                {
                    skipped.Add(name);
                    continue;
                }

                // Свой элемент без xmlns UI Toolkit пишет полным именем в самом теге.
                var fullTag = string.IsNullOrEmpty(el.Name.NamespaceName) && local.IndexOf('.') > 0 ? local : $"{ns}.{local}";

                // Имя есть и у того, что элементом не является (колонка MultiColumnListView): поле такого типа не скомпилируется.
                if (local != "Instance" && !TryGetFieldType(fullTag, out fullTag))
                {
                    skipped.Add(name);
                    continue;
                }

                var typeName = local == "Instance"
                    ? "global::UnityEngine.UIElements.TemplateContainer"
                    : $"global::{fullTag}";

                if (!emitted.Add(name)) continue;

                result.Add(new NamedElement
                {
                    Name = name,
                    TypeName = typeName,
                    Field = Unique(usedFields, "_" + ToCamel(name)),
                });
            }

            return result;
        }

        // Тип, которого ещё нет (uxml и .cs пришли вместе), пропускать нельзя — контроллер не собрался бы, и он так и не
        // появился бы. Пропускается найденный тип, который не элемент, и тег, который именем типа быть не может.
        private static bool TryGetFieldType(string tag, out string typeName)
        {
            typeName = tag;
            foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
            {
                Type type;
                try { type = assembly.GetType(tag, false); }
                catch (Exception) { continue; }
                if (type != null) return typeof(UnityEngine.UIElements.VisualElement).IsAssignableFrom(type);
            }

            // [UxmlElement("mana-bar")]: в теге имя из атрибута, а не имя типа
            var dot = tag.LastIndexOf('.');
            var ns = dot > 0 ? tag.Substring(0, dot) : string.Empty;
            var local = tag.Substring(dot + 1);
            foreach (var type in TypeCache.GetTypesWithAttribute<UnityEngine.UIElements.UxmlElementAttribute>())
            {
                if ((type.Namespace ?? string.Empty) != ns || type.FullName == null) continue;
                foreach (var attribute in type.GetCustomAttributes(typeof(UnityEngine.UIElements.UxmlElementAttribute), false))
                {
                    if (((UnityEngine.UIElements.UxmlElementAttribute)attribute).name != local) continue;
                    typeName = type.FullName.Replace('+', '.');
                    return true;
                }
            }

            foreach (var c in local)
                if (!char.IsLetterOrDigit(c) && c != '_') return false;
            return true;
        }

        // ============================================================ контроллер

        /// <summary>Базовый класс контроллера для вида вью.</summary>
        public static string BaseTypeName(ViewKind kind) => kind switch
        {
            ViewKind.Popup => nameof(AppPopupController),
            ViewKind.Fragment => nameof(AppFragmentController),
            _ => nameof(AppPageController),
        };

        /// <summary>
        /// Создаёт контроллер (если его нет) и его половину с элементами.
        /// Существующий файл контроллера не перезаписывается — только помечается <c>partial</c>.
        /// </summary>
        /// <returns><c>true</c>, если на диске что-то изменилось (будет перекомпиляция).</returns>
        public static bool GenerateController(ViewKind kind, string id, out string message)
        {
            var controllerPath = AppCorePaths.ControllerPath(kind, id);
            var className = AppNaming.ControllerName(id, kind);
            var changed = false;

            if (!File.Exists(controllerPath))
            {
                var code = BuildControllerFile(AppCorePaths.ControllersNamespace(kind), className, BaseTypeName(kind));
                AppCoreAssets.WriteTextIfChanged(controllerPath, code);
                changed = true;
            }
            else
            {
                changed |= EnsurePartial(controllerPath, className);
            }

            changed |= RegenerateElements(kind, id, out var elementsMessage);
            changed |= WriteControllerFactory(AppCoreAssets.FindNavigationSettings(), out _);

            if (changed) AssetDatabase.Refresh();
            message = $"{className}: {controllerPath}" + (string.IsNullOrEmpty(elementsMessage) ? "" : "; " + elementsMessage);
            return changed;
        }

        /// <summary>
        /// Перегенерирует <c>.Elements.cs</c>, если у вью есть контроллер. Пишет только при изменении.
        /// </summary>
        public static bool RegenerateElements(ViewKind kind, string id, out string message)
        {
            message = null;

            var controllerPath = AppCorePaths.ControllerPath(kind, id);
            if (!File.Exists(controllerPath)) return false;

            var uxmlPath = AppCorePaths.ViewUxmlPath(kind, id);
            var className = AppNaming.ControllerName(id, kind);

            List<NamedElement> elements;
            try
            {
                elements = File.Exists(uxmlPath)
                    ? ReadNamedElements(File.ReadAllText(uxmlPath), out _, out _)
                    : new List<NamedElement>();

                if (elements.Count == 0 && !File.Exists(uxmlPath))
                    message = "uxml нет — поля элементов пусты";
            }
            catch (Exception e)
            {
                message = $"uxml не разобран ({e.Message}) — поля не обновлены";
                return false;
            }

            var controller = File.ReadAllText(controllerPath);
            if (!IsPartial(controller, className))
            {
                // Вторая половина не собралась бы (CS0260), а менять чужой код при импорте вёрстки нельзя.
                message = $"{className} не partial — поля элементов не записаны: добавьте partial (app.controller сделает это сам)";
                return false;
            }

            var ns = ReadNamespace(controller) ?? AppCorePaths.ControllersNamespace(kind);
            var code = BuildElementsFile(ns, className, Path.GetFileName(uxmlPath), elements);
            var path = AppCorePaths.ControllerElementsPath(kind, id);

            var changed = AppCoreAssets.WriteTextIfChanged(path, code);
            if (changed) AssetDatabase.ImportAsset(path);
            return changed;
        }

        public static string BuildControllerFile(string ns, string className, string baseType)
        {
            var sb = new StringBuilder();
            sb.AppendLine("using Cysharp.Threading.Tasks;");
            sb.AppendLine("using Exerussus.AppCore.Views;");
            sb.AppendLine("using UnityEngine.UIElements;");
            sb.AppendLine();
            sb.AppendLine($"namespace {ns}");
            sb.AppendLine("{");
            sb.AppendLine($"    public sealed partial class {className} : {baseType}");
            sb.AppendLine("    {");
            sb.AppendLine("        public override void Initialize()");
            sb.AppendLine("        {");
            sb.AppendLine("        }");
            sb.AppendLine();
            sb.AppendLine("        public override UniTask OnActivate() => UniTask.CompletedTask;");
            sb.AppendLine("    }");
            sb.AppendLine("}");
            return sb.ToString();
        }

        public static string BuildElementsFile(string ns, string className, string uxmlName, List<NamedElement> elements)
        {
            var sb = new StringBuilder();
            sb.AppendLine("// <auto-generated>");
            sb.AppendLine($"//   AppCore: поля именованных элементов из {uxmlName}.");
            sb.AppendLine("//   Перегенерируется при каждом импорте uxml. Руками не править.");
            sb.AppendLine("// </auto-generated>");
            sb.AppendLine("#pragma warning disable CS0414");
            sb.AppendLine("using UnityEngine.UIElements;");
            sb.AppendLine();

            // File-scoped namespace основного файла здесь не нужен: блочный объявляет тот же namespace.
            var cleanNs = ns?.TrimEnd(';').Trim();
            var indent = "    ";

            if (!string.IsNullOrEmpty(cleanNs))
            {
                sb.AppendLine($"namespace {cleanNs}");
                sb.AppendLine("{");
            }
            else
            {
                indent = "";
            }

            // Без модификатора доступа: его задаёт основная половина, у проекта она может быть internal.
            sb.AppendLine($"{indent}partial class {className}");
            sb.AppendLine($"{indent}{{");

            foreach (var el in elements)
                sb.AppendLine($"{indent}    private {el.TypeName} {el.Field};");

            if (elements.Count > 0) sb.AppendLine();

            // Имена — в порядке полей: раннер раскладывает элементы одним обходом дерева в общий массив,
            // контроллер берёт их по номеру. Q по имени на каждое поле больше не нужен.
            sb.Append($"{indent}    private static readonly string[] __elementNames = {{");
            for (var i = 0; i < elements.Count; i++)
                sb.Append(i == 0 ? " " : ", ").Append('"').Append(Escape(elements[i].Name)).Append('"');
            sb.AppendLine(elements.Count > 0 ? " };" : " };");
            sb.AppendLine();
            sb.AppendLine($"{indent}    protected override string[] ElementNames => __elementNames;");
            sb.AppendLine();
            sb.AppendLine($"{indent}    protected override void BindElements(in global::Exerussus.AppCore.Views.ViewElements elements)");
            sb.AppendLine($"{indent}    {{");

            for (var i = 0; i < elements.Count; i++)
                sb.AppendLine($"{indent}        {elements[i].Field} = elements.Get<{elements[i].TypeName}>({i});");

            sb.AppendLine($"{indent}    }}");
            sb.AppendLine($"{indent}}}");

            if (!string.IsNullOrEmpty(cleanNs)) sb.AppendLine("}");

            return sb.ToString();
        }

        // ============================================================ фабрика контроллеров

        /// <summary>Файл фабрики контроллеров: путь, сборка и текст.</summary>
        public sealed class FactoryFile
        {
            public string Path;
            public string Assembly;
            public bool Main;
            public string Text;
            public int Views;
            public int Screens;
        }

        /// <summary>Контроллер вью для плана фабрик: id, полное имя типа, файл и его сборка.</summary>
        internal struct ViewEntry
        {
            public ViewKind Kind;
            public string Id;
            public string Type;
            public string Path;
            public string Assembly;
        }

        /// <summary>Контроллер скрина для плана фабрик: полное имя типа, файл (если найден) и сборка.</summary>
        internal struct ScreenEntry
        {
            public string Type;
            public string Path;
            public string Assembly;
        }

        private const string FactoryMarker = "// <auto-generated> Generated by AppCore. Do not edit by hand. </auto-generated>";
        private const string FactoryFilePrefix = "AppControllers.";

        /// <summary>
        /// Пишет фабрики контроллеров: главную <c>Assets/App/Generated/AppControllers.cs</c> и по файлу на каждую
        /// другую сборку с контроллерами (<c>AppControllers.&lt;Сборка&gt;.cs</c> рядом с её первым контроллером).
        /// Файлы сборок, где контроллеров не осталось, удаляются.
        /// </summary>
        /// <remarks>
        /// Сгенерированный файл компилируется в сборку своей папки, а контроллер может лежать в сборке, которая
        /// сама ссылается на сборку <c>Generated</c> (asmref под define: админка, автообновление). Поэтому
        /// <c>new</c> для такого контроллера пишется в файл внутри его сборки. Нет сборки в билде — нет и её
        /// фабрики: вью работает без контроллера.
        /// </remarks>
        public static bool WriteControllerFactory(Exerussus.AppCore.Navigation.NavigationSettings s, out string report)
        {
            var files = BuildControllerFactories(s);
            var changed = false;
            var views = 0;
            var screens = 0;
            var extra = new List<string>();

            foreach (var f in files)
            {
                views += f.Views;
                screens += f.Screens;
                if (!f.Main) extra.Add(f.Path);
                if (!AppCoreAssets.WriteTextIfChanged(f.Path, f.Text)) continue;
                AssetDatabase.ImportAsset(f.Path);
                changed = true;
            }

            foreach (var stale in StaleFactoryFiles(files))
            {
                if (!AssetDatabase.DeleteAsset(stale)) File.Delete(stale);
                changed = true;
            }

            report = $"AppControllers: контроллеров вью {views}, скринов {screens}" +
                     (extra.Count > 0 ? $", фабрик сборок {extra.Count}" : "") +
                     (changed ? $" → {AppCorePaths.ControllersFactoryPath}" + (extra.Count > 0 ? ", " + string.Join(", ", extra) : "")
                              : " (без изменений)");
            return changed;
        }

        /// <summary>Текст главной фабрики (сборка папки <c>Generated</c>).</summary>
        public static string BuildControllerFactory(Exerussus.AppCore.Navigation.NavigationSettings s, out int views, out int screens)
        {
            foreach (var f in BuildControllerFactories(s))
            {
                if (!f.Main) continue;
                views = f.Views;
                screens = f.Screens;
                return f.Text;
            }

            views = 0;
            screens = 0;
            return string.Empty;
        }

        /// <summary>Все файлы фабрик для реестра: главная всегда первая.</summary>
        public static List<FactoryFile> BuildControllerFactories(Exerussus.AppCore.Navigation.NavigationSettings s)
        {
            var map = s != null && s.Platforms.Count > 0 ? AsmdefMap.Read() : null;
            var mainAssembly = AssemblyOfPath(AppCorePaths.ControllersFactoryPath, map);
            var views = new List<ViewEntry>();
            var screens = new List<ScreenEntry>();

            foreach (var kind in new[] { ViewKind.Page, ViewKind.Popup, ViewKind.Fragment })
            {
                var ids = s != null ? s.GetIds(kind) : Array.Empty<string>();
                foreach (var id in ids)
                {
                    var path = AppCorePaths.ControllerPath(kind, id);
                    if (!File.Exists(path)) continue;

                    var ns = ReadNamespace(File.ReadAllText(path))?.TrimEnd(';');
                    views.Add(new ViewEntry
                    {
                        Kind = kind,
                        Id = id,
                        Type = (string.IsNullOrEmpty(ns) ? "" : ns + ".") + AppNaming.ControllerName(id, kind),
                        Path = path,
                        Assembly = AssemblyOfPath(path, map),
                    });
                }
            }

            var screenTypes = new SortedSet<string>(StringComparer.Ordinal);
            if (s != null)
                foreach (global::Exerussus.AppCore.Screens.ScreenKind kind in Enum.GetValues(typeof(global::Exerussus.AppCore.Screens.ScreenKind)))
                {
                    var type = s.GetScreen(kind).ControllerType?.Trim();
                    if (!string.IsNullOrEmpty(type)) screenTypes.Add(type);
                }

            foreach (var type in screenTypes)
            {
                LocateScreen(type, map, out var path, out var assembly);
                screens.Add(new ScreenEntry { Type = type, Path = path, Assembly = assembly });
            }

            return PlanFactories(mainAssembly, views, screens);
        }

        /// <summary>
        /// Раскладка контроллеров по файлам. Сборка главной фабрики, неизвестная сборка или скрин без найденного
        /// файла — в главную; остальные — в файл своей сборки рядом с её первым (по пути) контроллером.
        /// </summary>
        internal static List<FactoryFile> PlanFactories(string mainAssembly, List<ViewEntry> views, List<ScreenEntry> screens)
        {
            var groups = new List<(string assembly, string dir, List<ViewEntry> views, List<string> screens)>();

            int Group(string assembly, string path)
            {
                var main = string.IsNullOrEmpty(assembly) || string.Equals(assembly, mainAssembly, StringComparison.Ordinal) || string.IsNullOrEmpty(path);
                var key = main ? null : assembly;
                for (var i = 0; i < groups.Count; i++)
                {
                    if (!string.Equals(groups[i].assembly, key, StringComparison.Ordinal)) continue;
                    var dir = Dir(path);
                    if (key != null && string.CompareOrdinal(dir, groups[i].dir) < 0)
                        groups[i] = (groups[i].assembly, dir, groups[i].views, groups[i].screens);
                    return i;
                }

                groups.Add((key, key != null ? Dir(path) : null, new List<ViewEntry>(), new List<string>()));
                return groups.Count - 1;
            }

            Group(null, null);
            foreach (var v in views) groups[Group(v.Assembly, v.Path)].views.Add(v);
            foreach (var sc in screens) groups[Group(sc.Assembly, sc.Path)].screens.Add(sc.Type);

            var result = new List<FactoryFile>();
            foreach (var g in groups)
            {
                var main = g.assembly == null;
                var className = main ? "AppControllersFactory" : "AppControllersFactory_" + Identifier(g.assembly);
                result.Add(new FactoryFile
                {
                    Main = main,
                    Assembly = main ? mainAssembly : g.assembly,
                    Path = main ? AppCorePaths.ControllersFactoryPath : g.dir + "/" + FactoryFilePrefix + g.assembly + ".cs",
                    Text = FactoryText(className, main, g.views, g.screens),
                    Views = g.views.Count,
                    Screens = g.screens.Count,
                });
            }

            return result;
        }

        private static string FactoryText(string className, bool main, List<ViewEntry> views, List<string> screens)
        {
            var sb = new StringBuilder();
            sb.AppendLine(FactoryMarker);
            sb.AppendLine("using Exerussus.AppCore.Screens;");
            sb.AppendLine("using Exerussus.AppCore.Views;");
            sb.AppendLine();
            sb.AppendLine($"namespace {AppCorePaths.GeneratedNamespace}");
            sb.AppendLine("{");
            sb.AppendLine($"    internal sealed class {className} : IAppControllerFactory");
            sb.AppendLine("    {");
            sb.AppendLine("        [global::UnityEngine.RuntimeInitializeOnLoadMethod(global::UnityEngine.RuntimeInitializeLoadType.SubsystemRegistration)]");
            sb.AppendLine(main
                ? $"        private static void Register() => AppControllers.Register(new {className}());"
                : $"        private static void Register() => AppControllers.Add(new {className}());");
            sb.AppendLine();
            sb.AppendLine("        public AppViewController CreateView(ViewKind kind, string id)");
            sb.AppendLine("        {");
            sb.AppendLine("            switch (kind)");
            sb.AppendLine("            {");

            foreach (var kind in new[] { ViewKind.Page, ViewKind.Popup, ViewKind.Fragment })
            {
                var any = false;
                foreach (var v in views)
                {
                    if (v.Kind != kind) continue;
                    if (!any)
                    {
                        sb.AppendLine($"                case ViewKind.{kind}:");
                        sb.AppendLine("                    switch (id)");
                        sb.AppendLine("                    {");
                        any = true;
                    }

                    sb.AppendLine($"                        case \"{Escape(v.Id)}\": return new global::{v.Type}();");
                }

                if (!any) continue;
                sb.AppendLine("                    }");
                sb.AppendLine("                    break;");
            }

            sb.AppendLine("            }");
            sb.AppendLine();
            sb.AppendLine("            return null;");
            sb.AppendLine("        }");
            sb.AppendLine();
            sb.AppendLine("        public AppScreenController CreateScreen(ScreenKind kind, string controllerType)");
            sb.AppendLine("        {");

            if (screens.Count > 0)
            {
                sb.AppendLine("            switch (controllerType)");
                sb.AppendLine("            {");
                foreach (var type in screens)
                    sb.AppendLine($"                case \"{Escape(type)}\": return new global::{type.Replace('+', '.')}();");   // вложенный тип: имя рантайма — через «+»
                sb.AppendLine("            }");
                sb.AppendLine();
            }

            sb.AppendLine("            return null;");
            sb.AppendLine("        }");
            sb.AppendLine("    }");
            sb.AppendLine("}");
            return sb.ToString();
        }

        /// <summary>Файлы фабрик сборок на диске, которых нет в плане (контроллеры переехали или удалены).</summary>
        public static List<string> StaleFactoryFiles(List<FactoryFile> planned)
        {
            var result = new List<string>();
            foreach (var path in FindFactoryFiles())
            {
                var known = false;
                foreach (var f in planned)
                    if (string.Equals(f.Path, path, StringComparison.OrdinalIgnoreCase)) { known = true; break; }
                if (!known) result.Add(path);
            }
            return result;
        }

        /// <summary>
        /// Сгенерированные фабрики сборок в <c>Assets</c> (без главной): по имени и метке в первой строке. Ищет по базе
        /// ассетов, а не обходом диска — проверку зовут и на каждый Undo.
        /// </summary>
        public static List<string> FindFactoryFiles()
        {
            var result = new List<string>();
            foreach (var guid in AssetDatabase.FindAssets("AppControllers t:MonoScript", new[] { "Assets" }))
            {
                var path = AssetDatabase.GUIDToAssetPath(guid);
                if (string.Equals(path, AppCorePaths.ControllersFactoryPath, StringComparison.OrdinalIgnoreCase)) continue;
                if (IsFactoryFile(path) && !result.Contains(path)) result.Add(path);
            }

            result.Sort(StringComparer.Ordinal);
            return result;
        }

        /// <summary>Файл — сгенерированная фабрика контроллеров (главная или сборки).</summary>
        public static bool IsFactoryFile(string path)
        {
            if (string.IsNullOrEmpty(path)) return false;
            path = path.Replace('\\', '/');
            if (string.Equals(path, AppCorePaths.ControllersFactoryPath, StringComparison.OrdinalIgnoreCase)) return true;

            var name = Path.GetFileName(path);
            if (!name.StartsWith(FactoryFilePrefix, StringComparison.Ordinal) || !name.EndsWith(".cs", StringComparison.Ordinal)) return false;

            try
            {
                using var reader = new StreamReader(path);
                return string.Equals(reader.ReadLine()?.Trim('﻿', ' '), FactoryMarker, StringComparison.Ordinal);
            }
            catch (IOException) { return false; }
        }

        /// <summary>
        /// Сборка, в которую компилируется путь (с учётом asmref); <c>null</c> — не определить. С картой asmdef — по
        /// файлам: сразу после смены платформы вью Unity ещё отвечает прежней сборкой.
        /// </summary>
        private static string AssemblyOfPath(string path, AsmdefMap map = null)
        {
            if (string.IsNullOrEmpty(path)) return null;
            var byFiles = map?.AssemblyOf(path);
            if (!string.IsNullOrEmpty(byFiles)) return byFiles;
            if (map != null && AsmdefMap.AsmrefIn(Dir(path)) == null) return "Assembly-CSharp";
            string name;
            try { name = UnityEditor.Compilation.CompilationPipeline.GetAssemblyNameFromScriptPath(path); }
            catch (Exception) { return null; }

            if (string.IsNullOrEmpty(name)) return null;
            return name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) ? name.Substring(0, name.Length - 4) : name;
        }

        /// <summary>
        /// Файл и сборка контроллера скрина по полному имени типа. Тип ещё не скомпилирован или файл не найден —
        /// путь <c>null</c> (контроллер уйдёт в главную фабрику, как в 7.0).
        /// </summary>
        private static void LocateScreen(string typeName, AsmdefMap map, out string path, out string assembly)
        {
            path = null;
            assembly = null;

            // По канону — по файлу: тип новой сборки ещё не собран, и new в главной фабрике не дал бы ему собраться никогда.
            foreach (global::Exerussus.AppCore.Screens.ScreenKind kind in Enum.GetValues(typeof(global::Exerussus.AppCore.Screens.ScreenKind)))
            {
                var canonical = AppCorePaths.ScreenControllerPath(kind);
                if (typeName != AppCorePaths.ScreenControllerFullName(kind) || !File.Exists(canonical)) continue;
                path = canonical;
                assembly = AssemblyOfPath(canonical, map);
                return;
            }

            Type type = null;
            foreach (var t in TypeCache.GetTypesDerivedFrom<global::Exerussus.AppCore.Screens.AppScreenController>())
                if (string.Equals(t.FullName, typeName, StringComparison.Ordinal)) { type = t; break; }
            if (type == null) return;

            foreach (var guid in AssetDatabase.FindAssets(type.Name + " t:MonoScript"))
            {
                var candidate = AssetDatabase.GUIDToAssetPath(guid);
                if (!candidate.StartsWith("Assets/", StringComparison.Ordinal)) continue;
                var script = AssetDatabase.LoadAssetAtPath<MonoScript>(candidate);
                if (script == null || script.GetClass() != type) continue;
                path = candidate;
                assembly = AssemblyOfPath(candidate, map);
                return;
            }
        }

        private static string Dir(string path) => string.IsNullOrEmpty(path) ? null : Path.GetDirectoryName(path)?.Replace('\\', '/');

        private static string Identifier(string assembly)
        {
            var sb = new StringBuilder(assembly.Length);
            foreach (var c in assembly) sb.Append(char.IsLetterOrDigit(c) || c == '_' ? c : '_');
            return sb.ToString();
        }

        // ============================================================ существующий код

        private static readonly Regex NamespaceRx = new(@"^\s*namespace\s+([A-Za-z_][\w\.]*)\s*(;)?", RegexOptions.Multiline);

        /// <summary>Namespace файла. File-scoped возвращается с точкой с запятой на конце.</summary>
        public static string ReadNamespace(string code)
        {
            var m = NamespaceRx.Match(code ?? string.Empty);
            if (!m.Success) return null;
            return m.Groups[1].Value + (m.Groups[2].Success ? ";" : "");
        }

        /// <summary>Дописывает <c>partial</c> в объявление класса. <c>true</c> — файл изменён.</summary>
        /// <summary>
        /// Дописывает <c>partial</c> к объявлению класса, если его там нет. Пишет файл только при изменении.
        /// </summary>
        /// <remarks>
        /// Модификаторы смотрим по всему объявлению — от предыдущего <c>;</c>, <c>{</c>, <c>}</c> или <c>]</c>
        /// до слова <c>class</c>, — поэтому их порядок не важен (<c>public sealed partial class</c>,
        /// <c>partial sealed class</c> и т.п.). Комментарии на поиск не влияют.
        /// </remarks>
        public static bool EnsurePartial(string path, string className)
        {
            var code = File.ReadAllText(path);
            var masked = MaskComments(code);

            var m = Regex.Match(masked, @"\bclass\s+" + Regex.Escape(className) + @"\b");
            if (!m.Success) return false;
            if (DeclarationHasModifier(masked, m.Index, "partial")) return false;

            var updated = code.Substring(0, m.Index) + "partial " + code.Substring(m.Index);
            File.WriteAllText(path, updated, new UTF8Encoding(HasBom(path)));
            return true;
        }

        /// <summary>Класс объявлен <c>partial</c>. Объявления нет — тоже да: судить не о чем.</summary>
        private static bool IsPartial(string code, string className)
        {
            var masked = MaskComments(code);
            var m = Regex.Match(masked, @"\bclass\s+" + Regex.Escape(className) + @"\b");
            return !m.Success || DeclarationHasModifier(masked, m.Index, "partial");
        }

        private static readonly char[] DeclarationBreaks = { ';', '{', '}', ']' };

        /// <summary>
        /// Есть ли модификатор в объявлении, которое заканчивается словом <c>class</c> на <paramref name="classIndex"/>.
        /// <paramref name="masked"/> — код с вычищенными комментариями (<see cref="MaskComments"/>).
        /// </summary>
        private static bool DeclarationHasModifier(string masked, int classIndex, string modifier)
        {
            var start = classIndex > 0 ? masked.LastIndexOfAny(DeclarationBreaks, classIndex - 1) : -1;
            var head = masked.Substring(start + 1, classIndex - start - 1);
            return Regex.IsMatch(head, @"\b" + Regex.Escape(modifier) + @"\b");
        }

        /// <summary>
        /// Копия кода, где комментарии и строковые литералы заменены пробелами (переводы строк сохраняются),
        /// — индексы совпадают с исходником.
        /// </summary>
        private static string MaskComments(string code)
        {
            var chars = code.ToCharArray();
            var i = 0;
            while (i < chars.Length)
            {
                var c = chars[i];
                var next = i + 1 < chars.Length ? chars[i + 1] : '\0';

                if (c == '/' && next == '/')
                {
                    while (i < chars.Length && chars[i] != '\n') chars[i++] = ' ';
                }
                else if (c == '/' && next == '*')
                {
                    chars[i++] = ' ';
                    chars[i++] = ' ';
                    while (i < chars.Length && !(chars[i] == '*' && i + 1 < chars.Length && chars[i + 1] == '/'))
                    {
                        if (chars[i] != '\n') chars[i] = ' ';
                        i++;
                    }

                    if (i < chars.Length) { chars[i++] = ' '; chars[i++] = ' '; }
                }
                else if (c == '"')
                {
                    var verbatim = i > 0 && chars[i - 1] == '@';
                    chars[i++] = ' ';
                    while (i < chars.Length)
                    {
                        if (verbatim && chars[i] == '"' && i + 1 < chars.Length && chars[i + 1] == '"') { chars[i++] = ' '; chars[i++] = ' '; continue; }
                        if (!verbatim && chars[i] == '\\' && i + 1 < chars.Length) { chars[i++] = ' '; chars[i++] = ' '; continue; }
                        if (chars[i] == '"') { chars[i++] = ' '; break; }
                        if (chars[i] != '\n') chars[i] = ' ';
                        i++;
                    }
                }
                else if (c == '\'')
                {
                    // символьный литерал: '\'' и ';' не должны ломать поиск границы объявления
                    chars[i++] = ' ';
                    while (i < chars.Length && chars[i] != '\'' && chars[i] != '\n')
                    {
                        if (chars[i] == '\\' && i + 1 < chars.Length) chars[i++] = ' ';
                        chars[i++] = ' ';
                    }

                    if (i < chars.Length && chars[i] == '\'') chars[i++] = ' ';
                }
                else
                {
                    i++;
                }
            }

            return new string(chars);
        }

        private static bool HasBom(string path)
        {
            var bytes = File.ReadAllBytes(path);
            return bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF;
        }

        // ============================================================ имена

        private static string ToCamel(string raw)
        {
            var words = SplitWords(raw);
            if (words.Count == 0) return "element";

            var sb = new StringBuilder();
            for (var i = 0; i < words.Count; i++)
                sb.Append(i == 0 ? Decapitalize(words[i]) : Capitalize(words[i]));

            var s = sb.ToString();
            if (s.Length == 0) return "element";
            if (char.IsDigit(s[0])) s = "_" + s;
            return s;
        }

        // Дробим по любым не-буквенно-цифровым и по границам camelCase:
        //   projectList → [project, List]; project-list → [project, list]; HUDPanel → [HUD, Panel].
        private static List<string> SplitWords(string raw)
        {
            var words = new List<string>();
            if (string.IsNullOrEmpty(raw)) return words;

            var cur = new StringBuilder();
            char prev = '\0', prev2 = '\0';

            foreach (var ch in raw)
            {
                if (!char.IsLetterOrDigit(ch))
                {
                    Flush(cur, words);
                    prev = prev2 = '\0';
                    continue;
                }

                if (cur.Length > 0 && char.IsUpper(ch) && (char.IsLower(prev) || char.IsDigit(prev)))
                {
                    Flush(cur, words);
                }
                else if (cur.Length > 0 && char.IsLower(ch) && char.IsUpper(prev) && char.IsUpper(prev2))
                {
                    var last = cur[cur.Length - 1];
                    cur.Remove(cur.Length - 1, 1);
                    Flush(cur, words);
                    cur.Append(last);
                }

                cur.Append(ch);
                prev2 = prev;
                prev = ch;
            }

            Flush(cur, words);
            return words;

            static void Flush(StringBuilder b, List<string> acc)
            {
                if (b.Length == 0) return;
                acc.Add(b.ToString());
                b.Clear();
            }
        }

        private static string Capitalize(string w) =>
            string.IsNullOrEmpty(w) ? w : char.ToUpperInvariant(w[0]) + w.Substring(1).ToLowerInvariant();

        private static string Decapitalize(string w)
        {
            if (string.IsNullOrEmpty(w)) return w;
            var allUpper = w.All(c => !char.IsLetter(c) || char.IsUpper(c));
            return allUpper ? w.ToLowerInvariant() : char.ToLowerInvariant(w[0]) + w.Substring(1);
        }

        private static string Unique(HashSet<string> used, string ident)
        {
            var baseId = ident;
            var i = 2;
            while (!used.Add(ident)) ident = baseId + "_" + i++;
            return ident;
        }

        private static string Escape(string s) => (s ?? string.Empty).Replace("\\", "\\\\").Replace("\"", "\\\"");
    }

    /// <summary>
    /// Перегенерация полей элементов при импорте uxml вью. Трогает только вью, у которых уже
    /// есть контроллер, и пишет файл только при реальном изменении — лишней компиляции нет.
    /// </summary>
    [NoAutoStaticsCleanup]
    internal sealed class ViewUxmlPostprocessor : AssetPostprocessor
    {
        private static void OnPostprocessAllAssets(string[] imported, string[] deleted, string[] moved, string[] movedFrom)
        {
            Process(imported);
            // Перенос и переименование uxml (вслед за id) — тоже повод сверить реестр с файлом.
            Process(moved);
            if (TouchesControllers(deleted) || TouchesControllers(movedFrom)) SyncFactory();
        }

        private static bool _afterPlay;

        /// <summary>
        /// Контроллер удалили или перенесли мимо инструментов — фабрика должна перестать ссылаться на класс до компиляции,
        /// иначе проект не соберётся. Один раз на пачку файлов.
        /// </summary>
        private static void SyncFactory()
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode)
            {
                if (_afterPlay) return;
                _afterPlay = true;
                EditorApplication.playModeStateChanged += OnPlayModeChanged;
                return;
            }

            var s = AppCoreAssets.FindNavigationSettings();
            if (s == null) return;
            try { ViewCodeGenerator.WriteControllerFactory(s, out _); }
            catch (Exception e) { Debug.LogException(e); }
        }

        private static void OnPlayModeChanged(PlayModeStateChange state)
        {
            if (state != PlayModeStateChange.EnteredEditMode) return;
            EditorApplication.playModeStateChanged -= OnPlayModeChanged;
            _afterPlay = false;
            SyncFactory();
        }

        private static bool TouchesControllers(string[] paths)
        {
            foreach (var raw in paths)
            {
                var path = raw.Replace('\\', '/');
                if (!path.EndsWith("Controller.cs", StringComparison.OrdinalIgnoreCase)) continue;
                foreach (ViewKind kind in Enum.GetValues(typeof(ViewKind)))
                    if (path.StartsWith(AppCorePaths.KindDir(kind) + "/", StringComparison.OrdinalIgnoreCase)) return true;
            }

            return false;
        }

        private static void Process(string[] paths)
        {
            foreach (var path in paths)
            {
                if (!path.EndsWith(".uxml", StringComparison.OrdinalIgnoreCase)) continue;
                if (!TryResolveView(path, out var kind, out var id)) continue;

                try
                {
                    if (!ViewCodeGenerator.RegenerateElements(kind, id, out var message) && message != null) Debug.LogWarning($"[AppCore] {path}: {message}");
                    AppRegistry.SyncOne(kind, id);
                }
                catch (Exception e) { Debug.LogException(e); }
            }
        }

        /// <summary>
        /// Вью по пути uxml: <c>Assets/App/&lt;Kind&gt;/&lt;Type&gt;/&lt;id&gt;.uxml</c>. Id — имя файла,
        /// и путь обязан совпадать с каноническим: чужие uxml в этих папках не трогаем.
        /// </summary>
        public static bool TryResolveView(string path, out ViewKind kind, out string id)
        {
            path = path.Replace('\\', '/');
            id = Path.GetFileNameWithoutExtension(path);

            foreach (ViewKind k in Enum.GetValues(typeof(ViewKind)))
            {
                if (!path.StartsWith(AppCorePaths.KindDir(k) + "/", StringComparison.Ordinal)) continue;

                kind = k;
                return string.Equals(AppCorePaths.ViewUxmlPath(k, id), path, StringComparison.Ordinal);
            }

            kind = ViewKind.Page;
            return false;
        }
    }
}
