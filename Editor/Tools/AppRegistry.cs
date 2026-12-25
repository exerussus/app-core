using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using UnityEditor;
using UnityEngine.UIElements;
using Exerussus.AppCore.Navigation;
using Exerussus.AppCore.Screens;
using Exerussus.AppCore.Views;

namespace Exerussus.AppCore.Editor
{
    /// <summary>
    /// Правка реестра вью (<see cref="NavigationSettings"/>) строками: свойства страниц, фрагментов, скрины, порядок,
    /// синхронизация вёрстки и классов действий с файлами. Без диалогов — для инструментов и CLI.
    /// </summary>
    public static class AppRegistry
    {
        // ============================================================ чтение

        public static List<NavigationSettings.PageRow> Pages(NavigationSettings s)
        {
            var list = new List<NavigationSettings.PageRow>();
            for (var i = 0; i < s.Pages.Count; i++) list.Add(s.GetPage(i));
            return list;
        }

        public static List<NavigationSettings.PopupRow> Popups(NavigationSettings s)
        {
            var list = new List<NavigationSettings.PopupRow>();
            for (var i = 0; i < s.Popups.Count; i++) list.Add(s.GetPopup(i));
            return list;
        }

        public static List<NavigationSettings.FragmentRow> Fragments(NavigationSettings s)
        {
            var list = new List<NavigationSettings.FragmentRow>();
            for (var i = 0; i < s.Fragments.Count; i++) list.Add(s.GetFragment(i));
            return list;
        }

        // ============================================================ запись

        /// <summary>Меняет строку страницы и сохраняет ассет.</summary>
        public static void EditPage(string id, Func<NavigationSettings.PageRow, NavigationSettings.PageRow> edit)
        {
            var s = Require();
            var rows = Pages(s);
            var at = rows.FindIndex(r => r.Id == id);
            if (at < 0) throw new AppToolException($"Страница «{id}» не зарегистрирована.");

            Undo.RecordObject(s, "Edit App Page");
            rows[at] = edit(rows[at]);
            s.EditorSetPages(rows);
            Save(s);
        }

        /// <summary>Меняет строку фрагмента и сохраняет ассет.</summary>
        public static void EditFragment(string id, Func<NavigationSettings.FragmentRow, NavigationSettings.FragmentRow> edit)
        {
            var s = Require();
            var rows = Fragments(s);
            var at = rows.FindIndex(r => r.Id == id);
            if (at < 0) throw new AppToolException($"Фрагмент «{id}» не зарегистрирован.");

            Undo.RecordObject(s, "Edit App Fragment");
            rows[at] = edit(rows[at]);
            s.EditorSetFragments(rows);
            Save(s);
        }

        /// <summary>Ставит строку скрина и сохраняет ассет.</summary>
        public static void SetScreen(ScreenKind kind, NavigationSettings.ScreenRow row)
        {
            var s = Require();
            Undo.RecordObject(s, "Edit App Screen");
            s.EditorSetScreen(kind, row);
            Save(s);
        }

        /// <summary>
        /// Новый порядок страниц: перечисленные — первыми в заданном порядке, остальные — следом в прежнем.
        /// Первая страница — стартовая.
        /// </summary>
        public static void OrderPages(IReadOnlyList<string> first)
        {
            var s = Require();
            var rows = Pages(s);

            foreach (var id in first)
                if (rows.All(r => r.Id != id)) throw new AppToolException($"Страница «{id}» не зарегистрирована.");

            var ordered = new List<NavigationSettings.PageRow>();
            foreach (var id in first)
                if (ordered.All(r => r.Id != id)) ordered.Add(rows.First(r => r.Id == id));
            foreach (var row in rows)
                if (ordered.All(r => r.Id != row.Id)) ordered.Add(row);

            Undo.RecordObject(s, "Order App Pages");
            s.EditorSetPages(ordered);
            Save(s);
        }

        /// <summary>Платформа вью в реестре. Без проверок и генерации — их делает <see cref="AppPlatforms.SetView"/>.</summary>
        internal static void SetPlatform(ViewKind kind, string id, string platform)
        {
            var s = Require();
            var at = s.IndexOf(kind, id);
            if (at < 0) throw new AppToolException($"{kind} «{id}» не зарегистрирован.");

            Undo.RecordObject(s, "Edit App View Platform");
            switch (kind)
            {
                case ViewKind.Page: { var rows = Pages(s); var row = rows[at]; row.Platform = platform; rows[at] = row; s.EditorSetPages(rows); break; }
                case ViewKind.Popup: { var rows = Popups(s); var row = rows[at]; row.Platform = platform; rows[at] = row; s.EditorSetPopups(rows); break; }
                default: { var rows = Fragments(s); var row = rows[at]; row.Platform = platform; rows[at] = row; s.EditorSetFragments(rows); break; }
            }

            Save(s);
        }

        // ============================================================ синхронизация с файлами

        /// <summary>
        /// Канонический uxml и классы действий для всех вью реестра. Ставит вёрстку, если колонка пуста или указывает
        /// не туда; классы действий пересчитывает по файлу. Возвращает число изменённых строк.
        /// </summary>
        public static int SyncAll(NavigationSettings s = null)
        {
            s ??= AppCoreAssets.FindNavigationSettings();
            if (s == null || Build.PlatformBuild.IsStripped) return 0;   // урезан под билд — вернём после него

            var classes = ActionClassSet(s);
            var changed = 0;

            var pages = Pages(s);
            for (var i = 0; i < pages.Count; i++)
            {
                var row = pages[i];
                if (!SyncView(ViewKind.Page, row.Id, classes, ref row.Tree, ref row.Actions, ref row.ActionElements)) continue;
                pages[i] = row;
                changed++;
            }

            var popups = Popups(s);
            for (var i = 0; i < popups.Count; i++)
            {
                var row = popups[i];
                if (!SyncView(ViewKind.Popup, row.Id, classes, ref row.Tree, ref row.Actions, ref row.ActionElements)) continue;
                popups[i] = row;
                changed++;
            }

            var fragments = Fragments(s);
            for (var i = 0; i < fragments.Count; i++)
            {
                var row = fragments[i];
                if (!SyncView(ViewKind.Fragment, row.Id, classes, ref row.Tree, ref row.Actions, ref row.ActionElements)) continue;
                fragments[i] = row;
                changed++;
            }

            if (changed == 0) return 0;

            // Колонки производные (пересчитываются из файлов), поэтому без Undo: Ctrl+Z не должен расходить их с вёрсткой.
            s.EditorSetPages(pages);
            s.EditorSetPopups(popups);
            s.EditorSetFragments(fragments);
            Save(s);
            return changed;
        }

        /// <summary>Синхронизация одного вью (импорт его uxml).</summary>
        public static bool SyncOne(ViewKind kind, string id)
        {
            var s = AppCoreAssets.FindNavigationSettings();
            if (s == null || s.IndexOf(kind, id) < 0 || Build.PlatformBuild.IsStripped) return false;

            var classes = ActionClassSet(s);
            var at = s.IndexOf(kind, id);
            var changed = false;

            switch (kind)
            {
                case ViewKind.Page:
                {
                    var rows = Pages(s);
                    var row = rows[at];
                    if (SyncView(kind, id, classes, ref row.Tree, ref row.Actions, ref row.ActionElements)) { rows[at] = row; s.EditorSetPages(rows); changed = true; }
                    break;
                }
                case ViewKind.Popup:
                {
                    var rows = Popups(s);
                    var row = rows[at];
                    if (SyncView(kind, id, classes, ref row.Tree, ref row.Actions, ref row.ActionElements)) { rows[at] = row; s.EditorSetPopups(rows); changed = true; }
                    break;
                }
                default:
                {
                    var rows = Fragments(s);
                    var row = rows[at];
                    if (SyncView(kind, id, classes, ref row.Tree, ref row.Actions, ref row.ActionElements)) { rows[at] = row; s.EditorSetFragments(rows); changed = true; }
                    break;
                }
            }

            if (changed) Save(s);
            return changed;
        }

        /// <summary>Строка вью разошлась с файлами: вёрстка не по канону или снята, классы действий устарели.</summary>
        internal static bool IsOutOfSync(NavigationSettings s, ViewKind kind, int index, HashSet<string> classes)
        {
            VisualTreeAsset tree;
            string actions;
            int? elements;
            switch (kind)
            {
                case ViewKind.Page: { var row = s.GetPage(index); tree = row.Tree; actions = row.Actions; elements = row.ActionElements; break; }
                case ViewKind.Popup: { var row = s.GetPopup(index); tree = row.Tree; actions = row.Actions; elements = row.ActionElements; break; }
                default: { var row = s.GetFragment(index); tree = row.Tree; actions = row.Actions; elements = row.ActionElements; break; }
            }

            return tree == null || SyncView(kind, s.GetIds(kind)[index], classes, ref tree, ref actions, ref elements);
        }

        private static bool SyncView(ViewKind kind, string id, HashSet<string> actionClasses, ref VisualTreeAsset tree, ref string actions,
                                     ref int? actionElements)
        {
            var path = AppCorePaths.ViewUxmlPath(kind, id);
            var changed = false;

            var canonical = File.Exists(path) ? AssetDatabase.LoadAssetAtPath<VisualTreeAsset>(path) : null;
            if (canonical != null && tree != canonical)
            {
                tree = canonical;
                changed = true;
            }

            // Нет файла — счёт неизвестен: раннер проверит все элементы.
            int? elements = null;
            var found = string.Empty;
            if (File.Exists(path))
            {
                found = ReadActionClasses(File.ReadAllText(path), actionClasses, out var count);
                elements = count >= 0 ? count : null;
            }
            if (!string.Equals(found, actions ?? string.Empty, StringComparison.Ordinal))
            {
                actions = found;
                changed = true;
            }

            if (actionElements != elements)
            {
                actionElements = elements;
                changed = true;
            }

            return changed;
        }

        /// <summary>Все классы действий проекта: навигация, «назад», сигнальные кнопки.</summary>
        public static HashSet<string> ActionClassSet(NavigationSettings s)
        {
            var set = new HashSet<string>(StringComparer.Ordinal) { ViewTable.BackClass, ViewTable.SignalClass };
            foreach (var entry in s.Entries)
                if (entry.Bound && !string.IsNullOrEmpty(entry.ClassName)) set.Add(entry.ClassName);
            return set;
        }

        /// <summary>Классы действий, встречающиеся в вёрстке, через пробел, по алфавиту.</summary>
        public static string ReadActionClasses(string uxmlText, HashSet<string> actionClasses) =>
            ReadActionClasses(uxmlText, actionClasses, out _);

        /// <summary>
        /// Классы действий вёрстки и число элементов с ними, которые не кнопки (<paramref name="elements"/>): раннер
        /// проверяет такие элементы, только пока не нашёл их все. Неразборчивый uxml — −1 (проверять все).
        /// </summary>
        public static string ReadActionClasses(string uxmlText, HashSet<string> actionClasses, out int elements)
        {
            elements = 0;
            if (string.IsNullOrWhiteSpace(uxmlText)) return string.Empty;

            XDocument doc;
            try { doc = XDocument.Parse(uxmlText, LoadOptions.None); }
            catch (Exception)
            {
                elements = -1;
                return string.Empty;
            }

            var found = new SortedSet<string>(StringComparer.Ordinal);
            foreach (var el in doc.Descendants())
            {
                var value = (string)el.Attribute("class");
                if (string.IsNullOrWhiteSpace(value)) continue;

                // Как раннер: вложенный шаблон и всё внутри хоста фрагмента он проверяет отдельно и в счёт не берёт.
                var counted = !IsTag(el.Name.LocalName, "Instance") && !InsideFragmentHost(el);

                var any = false;
                foreach (var cls in value.Split(new[] { ' ', '\t', '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    if (!actionClasses.Contains(cls)) continue;
                    found.Add(cls);
                    any = true;
                }

                // Наследник кнопки под своим тегом посчитается лишним: раннер тогда просто проверит больше элементов.
                if (any && counted && !IsButtonTag(el.Name)) elements++;
            }

            return string.Join(" ", found);
        }

        private static bool IsTag(string tag, string name) =>
            tag == name || tag.EndsWith("." + name, StringComparison.Ordinal);

        private static bool InsideFragmentHost(XElement el)
        {
            for (var p = el.Parent; p != null; p = p.Parent)
                if (IsTag(p.Name.LocalName, "FragmentHost")) return true;
            return false;
        }

        // Кнопка Unity или AppCore, а не чужой элемент с тем же именем: его раннер кнопкой не считает и без счёта пропустил бы.
        private static bool IsButtonTag(XName tag)
        {
            var full = tag.NamespaceName.Length > 0 ? tag.NamespaceName + "." + tag.LocalName : tag.LocalName;
            return full is "Button" or "SignalButton" || full == typeof(UnityEngine.UIElements.Button).FullName || full == typeof(Exerussus.AppCore.Signals.SignalButton).FullName;
        }

        // ============================================================ общее

        public static NavigationSettings Require() =>
            AppCoreAssets.FindNavigationSettings() ?? throw new AppToolException("Нет реестра " + AppCorePaths.NavigationSettingsPath + ".");

        private static void Save(NavigationSettings s)
        {
            EditorUtility.SetDirty(s);
            AssetDatabase.SaveAssetIfDirty(s);
        }
    }
}
