using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UIElements;
using Exerussus.AppCore.Screens;
using Exerussus.AppCore.Views;

namespace Exerussus.AppCore.Navigation
{
    /// <summary>
    /// Реестр вью приложения: id страниц, попапов и фрагментов, их свойства и скрины.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Единственный экземпляр — <c>Assets/App/Settings/NavigationSettings.asset</c>. Это данные дизайна: во время
    /// игры реестр не меняется, раннер один раз разворачивает его в плоские массивы.
    /// </para>
    /// <para>
    /// Свойства лежат колонками, параллельно спискам id: i-я запись каждой колонки относится к i-му id. Колонка
    /// короче списка id (ассет из 6.x) читается значениями по умолчанию. Порядок страниц значим: первая — стартовая.
    /// </para>
    /// <para>
    /// Пишут реестр только страница App в Nexus и <c>AppViewTools</c>: перестройка идёт целыми строками, колонки
    /// переезжают вместе со своим id.
    /// </para>
    /// </remarks>
    public class NavigationSettings : ScriptableObject
    {
        [Serializable]
        public struct NavigationEntry
        {
            public string ClassName;
            public bool Bound;
            public string Page;
            public EntryKind Kind;
        }

        public enum EntryKind { Page, Popup }

        /// <summary>
        /// Платформа интерфейса (десктоп, телефон): у каждой свои вью в своей сборке кода. В билде живут вью той
        /// платформы, чья сборка в него входит; остальные туда не попадают.
        /// </summary>
        [Serializable]
        public struct PlatformRow
        {
            [Tooltip("Имя платформы: латиница, цифры, «_» и «-».")]
            public string Id;

            [Tooltip("Сборка кода (asmdef) с контроллерами платформы. Должна быть под define: иначе она попадёт в любой билд.")]
            public string Assembly;
        }

        /// <summary>Строка страницы в реестре.</summary>
        public struct PageRow
        {
            public string Id;
            public VisualTreeAsset Tree;
            public PageBackAction Back;
            public string BackTarget;
            public PageCursorMode Cursor;

            /// <summary>Классы действий (навигация, сигналы), которые встречаются в вёрстке. Через пробел; пишет генератор.</summary>
            public string Actions;

            /// <summary>
            /// Сколько в вёрстке элементов с классом действия, которые не кнопки (затемнение, карточка). Пишет генератор;
            /// <c>null</c> — неизвестно (строка собрана кодом, реестр не синхронизирован): раннер проверяет все элементы.
            /// </summary>
            public int? ActionElements;

            /// <summary>Платформа вью. Пусто — общее для всех.</summary>
            public string Platform;
        }

        /// <summary>Строка попапа в реестре.</summary>
        public struct PopupRow
        {
            public string Id;
            public VisualTreeAsset Tree;
            public string Actions;
            /// <summary>
            /// Сколько в вёрстке элементов с классом действия, которые не кнопки (затемнение, карточка). Пишет генератор;
            /// <c>null</c> — неизвестно (строка собрана кодом, реестр не синхронизирован): раннер проверяет все элементы.
            /// </summary>
            public int? ActionElements;

            /// <summary>Платформа вью. Пусто — общее для всех.</summary>
            public string Platform;
        }

        /// <summary>Строка фрагмента в реестре.</summary>
        public struct FragmentRow
        {
            public string Id;
            public VisualTreeAsset Tree;

            /// <summary>Вид вью-владельца: страница или попап.</summary>
            public ViewKind OwnerKind;

            /// <summary>Id вью-владельца.</summary>
            public string Owner;

            /// <summary>Хост по умолчанию. Пусто — единственный хост владельца.</summary>
            public string Host;

            public bool UnmountOnHide;
            public string Actions;
            /// <summary>
            /// Сколько в вёрстке элементов с классом действия, которые не кнопки (затемнение, карточка). Пишет генератор;
            /// <c>null</c> — неизвестно (строка собрана кодом, реестр не синхронизирован): раннер проверяет все элементы.
            /// </summary>
            public int? ActionElements;

            /// <summary>Платформа вью — та же, что у владельца. Пусто — общее для всех.</summary>
            public string Platform;
        }

        /// <summary>Скрин в реестре.</summary>
        [Serializable]
        public struct ScreenRow
        {
            [Tooltip("Вёрстка скрина: один uxml со слоями. Пусто — стандартная вёрстка пакета (ставит редактор), без неё — код-фолбэк.")]
            public VisualTreeAsset Tree;

            [Tooltip("Полное имя типа контроллера скрина. Пусто — поведение по договору имён.")]
            public string ControllerType;

            [Tooltip("Скрин выключен: загрузки нет, ошибка — только в лог, крит — аварийный оверлей ядра.")]
            public bool Off;

            [Tooltip("Время затухания экрана загрузки без контроллера, секунды. 0 — мгновенно.")]
            public float FadeSeconds;

            [Tooltip("Экран загрузки долгой загрузки проекта (SetForceScreen) показывается, только если она дольше этого, секунды.")]
            public float ShowDelay;

            [Tooltip("Показанный экран загрузки держится не меньше этого, секунды: без мелькания на быстрых переходах.")]
            public float MinVisible;

            [Tooltip("Версия значений по умолчанию; редактор дописывает новые поля старым реестрам.")]
            public int Defaults;

            /// <summary>Значения по умолчанию для нового реестра.</summary>
            public const int CurrentDefaults = 1;

            public static ScreenRow Default(ScreenKind kind) => kind == ScreenKind.Loading
                ? new ScreenRow { FadeSeconds = 0.5f, ShowDelay = 0.15f, MinVisible = 0.4f, Defaults = CurrentDefaults }
                : new ScreenRow { Defaults = CurrentDefaults };

            public bool IsEmpty => Tree == null && string.IsNullOrEmpty(ControllerType);
        }

        [SerializeField] private List<string> pages = new();
        [SerializeField] private List<string> popups = new();
        [SerializeField] private List<string> fragments = new();

        [SerializeField] private List<NavigationEntry> entries = new();

        // Аффиксы навигационных классов. Читает и пишет страница App в Nexus; пусто — дефолт.
        [SerializeField] private string prefix = "to-";
        [SerializeField] private string postfix = "__navigation";
        [SerializeField] private string popupPrefix = "open-";
        [SerializeField] private string popupPostfix = "__navigation";

        // ------------------------------------------------------------ колонки страниц (параллельны pages)

        [SerializeField] private List<VisualTreeAsset> pageTrees = new();
        [SerializeField] private List<PageBackAction> pageBack = new();
        [SerializeField] private List<string> pageBackTarget = new();
        [SerializeField] private List<PageCursorMode> pageCursor = new();
        [SerializeField] private List<string> pageActions = new();
        [SerializeField] private List<int> pageActionElements = new();
        [SerializeField] private List<string> pagePlatform = new();

        // ------------------------------------------------------------ колонки попапов (параллельны popups)

        [SerializeField] private List<VisualTreeAsset> popupTrees = new();
        [SerializeField] private List<string> popupActions = new();
        [SerializeField] private List<int> popupActionElements = new();
        [SerializeField] private List<string> popupPlatform = new();

        // ------------------------------------------------------------ колонки фрагментов (параллельны fragments)

        [SerializeField] private List<VisualTreeAsset> fragmentTrees = new();
        [SerializeField] private List<ViewKind> fragmentOwnerKind = new();
        [SerializeField] private List<string> fragmentOwner = new();
        [SerializeField] private List<string> fragmentHost = new();
        [SerializeField] private List<bool> fragmentUnmountOnHide = new();
        [SerializeField] private List<string> fragmentActions = new();
        [SerializeField] private List<int> fragmentActionElements = new();
        [SerializeField] private List<string> fragmentPlatform = new();

        // ------------------------------------------------------------ платформы

        [SerializeField] private List<PlatformRow> platforms = new();
        [SerializeField] private bool requirePlatform;

        // ------------------------------------------------------------ скрины

        [SerializeField] private ScreenRow loadingScreen = ScreenRow.Default(ScreenKind.Loading);
        [SerializeField] private ScreenRow errorScreen = ScreenRow.Default(ScreenKind.Error);
        [SerializeField] private ScreenRow criticalScreen = ScreenRow.Default(ScreenKind.Critical);

        public IReadOnlyList<NavigationEntry> Entries => entries;

        /// <summary>Платформы интерфейса. Пусто — проект без платформ: все вью общие.</summary>
        public IReadOnlyList<PlatformRow> Platforms => platforms;

        /// <summary>Общих вью быть не должно: платформа обязательна у каждого, в билде — ровно одна.</summary>
        public bool RequirePlatform => requirePlatform && platforms.Count > 0;

        /// <summary>Номер платформы по имени; −1 — нет такой.</summary>
        public int IndexOfPlatform(string id)
        {
            for (var i = 0; i < platforms.Count; i++)
                if (string.Equals(platforms[i].Id, id, StringComparison.Ordinal)) return i;
            return -1;
        }

        /// <summary>Платформа вью; пусто — общее.</summary>
        public string PlatformOf(ViewKind kind, int index)
        {
            var column = kind switch
            {
                ViewKind.Page => pagePlatform,
                ViewKind.Popup => popupPlatform,
                _ => fragmentPlatform,
            };
            return At(column, index) ?? string.Empty;
        }

        public IReadOnlyList<string> Pages => pages;
        public IReadOnlyList<string> Popups => popups;
        public IReadOnlyList<string> Fragments => fragments;

        public IReadOnlyList<string> GetIds(ViewKind kind) => kind switch
        {
            ViewKind.Page => pages,
            ViewKind.Popup => popups,
            ViewKind.Fragment => fragments,
            _ => Array.Empty<string>(),
        };

        public string PagePrefix => prefix;
        public string PagePostfix => postfix;
        public string PopupPrefix => popupPrefix;
        public string PopupPostfix => popupPostfix;

        public PageRow GetPage(int index) => new()
        {
            Id = pages[index],
            Tree = At(pageTrees, index),
            Back = At(pageBack, index),
            BackTarget = At(pageBackTarget, index),
            Cursor = At(pageCursor, index),
            Actions = At(pageActions, index),
            ActionElements = Count(pageActionElements, index),
            Platform = PlatformOf(ViewKind.Page, index),
        };

        public PopupRow GetPopup(int index) => new()
        {
            Id = popups[index],
            Tree = At(popupTrees, index),
            Actions = At(popupActions, index),
            ActionElements = Count(popupActionElements, index),
            Platform = PlatformOf(ViewKind.Popup, index),
        };

        public FragmentRow GetFragment(int index) => new()
        {
            Id = fragments[index],
            Tree = At(fragmentTrees, index),
            OwnerKind = At(fragmentOwnerKind, index),
            Owner = At(fragmentOwner, index),
            Host = At(fragmentHost, index),
            UnmountOnHide = At(fragmentUnmountOnHide, index),
            Actions = At(fragmentActions, index),
            ActionElements = Count(fragmentActionElements, index),
            Platform = PlatformOf(ViewKind.Fragment, index),
        };

        public ScreenRow GetScreen(ScreenKind kind) => kind switch
        {
            ScreenKind.Loading => loadingScreen,
            ScreenKind.Error => errorScreen,
            ScreenKind.Critical => criticalScreen,
            _ => default,
        };

        public int IndexOf(ViewKind kind, string id)
        {
            var list = GetIds(kind);
            for (var i = 0; i < list.Count; i++)
                if (string.Equals(list[i], id, StringComparison.Ordinal)) return i;
            return -1;
        }

        private static T At<T>(List<T> column, int index) => index < column.Count ? column[index] : default;

        // Колонки нет (реестр до неё) — неизвестно, а не ноль.
        private static int? Count(List<int> column, int index) => index < column.Count && column[index] >= 0 ? column[index] : null;

#if UNITY_EDITOR
        // ------------------------------------------------------------ редакторные точки мутации

        public void EditorSetEntries(IEnumerable<NavigationEntry> newEntries)
        {
            entries.Clear();
            entries.AddRange(newEntries);
        }

        /// <summary>
        /// Новый список id вида. Колонки переезжают вместе со своим id; новый id получает значения по умолчанию,
        /// снятый id уносит свою строку.
        /// </summary>
        public void EditorSetIds(ViewKind kind, IEnumerable<string> ids) => EditorSetIds(kind, ids, null);

        /// <summary>
        /// Новый список id вида. <paramref name="renamedFrom"/> — «новый id → старый»: строка переименованного вью
        /// переезжает целиком (вёрстка, «Назад», курсор, владелец, действия), а ссылки на старый id в других
        /// строках («Назад» на страницу, владелец фрагмента) переписываются на новый.
        /// </summary>
        public void EditorSetIds(ViewKind kind, IEnumerable<string> ids, IReadOnlyDictionary<string, string> renamedFrom)
        {
            var wanted = new List<string>(ids);

            int Find(List<string> list, string id)
            {
                // Сначала переименование: у нового id мог быть удалённый тёзка, и вью получило бы его свойства.
                var at = renamedFrom != null && renamedFrom.TryGetValue(id, out var old) ? list.IndexOf(old) : -1;
                return at >= 0 ? at : list.IndexOf(id);
            }

            switch (kind)
            {
                case ViewKind.Page:
                {
                    var rows = new List<PageRow>();
                    foreach (var id in wanted)
                    {
                        var at = Find(pages, id);
                        var row = at >= 0 ? GetPage(at) : new PageRow { Id = id };
                        row.Id = id;
                        rows.Add(row);
                    }

                    if (renamedFrom != null)
                        for (var i = 0; i < rows.Count; i++)
                        {
                            var row = rows[i];
                            if (row.Back == PageBackAction.ToPage && TryRenamed(renamedFrom, row.BackTarget, out var target)) { row.BackTarget = target; rows[i] = row; }
                        }

                    EditorSetPages(rows);
                    break;
                }
                case ViewKind.Popup:
                {
                    var rows = new List<PopupRow>();
                    foreach (var id in wanted)
                    {
                        var at = Find(popups, id);
                        var row = at >= 0 ? GetPopup(at) : new PopupRow { Id = id };
                        row.Id = id;
                        rows.Add(row);
                    }
                    EditorSetPopups(rows);
                    break;
                }
                default:
                {
                    var rows = new List<FragmentRow>();
                    foreach (var id in wanted)
                    {
                        var at = Find(fragments, id);
                        var row = at >= 0 ? GetFragment(at) : new FragmentRow { Id = id };
                        row.Id = id;
                        rows.Add(row);
                    }
                    EditorSetFragments(rows);
                    break;
                }
            }

            // Владельцы фрагментов — страницы и попапы: переименование владельца переписывает ссылку.
            if (renamedFrom != null && kind != ViewKind.Fragment && fragments.Count > 0)
            {
                var rows = new List<FragmentRow>(fragments.Count);
                var changed = false;
                for (var i = 0; i < fragments.Count; i++)
                {
                    var row = GetFragment(i);
                    if (row.OwnerKind == kind && TryRenamed(renamedFrom, row.Owner, out var owner)) { row.Owner = owner; changed = true; }
                    rows.Add(row);
                }

                if (changed) EditorSetFragments(rows);
            }
        }

        private static bool TryRenamed(IReadOnlyDictionary<string, string> renamedFrom, string oldId, out string newId)
        {
            newId = null;
            if (string.IsNullOrEmpty(oldId)) return false;
            foreach (var pair in renamedFrom)
                if (pair.Value == oldId) { newId = pair.Key; return true; }
            return false;
        }

        public void EditorSetPages(IEnumerable<PageRow> rows)
        {
            pages.Clear(); pageTrees.Clear(); pageBack.Clear(); pageBackTarget.Clear(); pageCursor.Clear(); pageActions.Clear(); pageActionElements.Clear();
            pagePlatform.Clear();
            foreach (var row in rows)
            {
                pages.Add(row.Id);
                pageTrees.Add(row.Tree);
                pageBack.Add(row.Back);
                pageBackTarget.Add(row.BackTarget ?? string.Empty);
                pageCursor.Add(row.Cursor);
                pageActions.Add(row.Actions ?? string.Empty);
                pageActionElements.Add(row.ActionElements ?? -1);
                pagePlatform.Add(row.Platform ?? string.Empty);
            }
        }

        public void EditorSetPopups(IEnumerable<PopupRow> rows)
        {
            popups.Clear(); popupTrees.Clear(); popupActions.Clear(); popupActionElements.Clear(); popupPlatform.Clear();
            foreach (var row in rows)
            {
                popups.Add(row.Id);
                popupTrees.Add(row.Tree);
                popupActions.Add(row.Actions ?? string.Empty);
                popupActionElements.Add(row.ActionElements ?? -1);
                popupPlatform.Add(row.Platform ?? string.Empty);
            }
        }

        public void EditorSetFragments(IEnumerable<FragmentRow> rows)
        {
            fragments.Clear(); fragmentTrees.Clear(); fragmentOwnerKind.Clear(); fragmentOwner.Clear();
            fragmentHost.Clear(); fragmentUnmountOnHide.Clear(); fragmentActions.Clear(); fragmentActionElements.Clear();
            fragmentPlatform.Clear();
            foreach (var row in rows)
            {
                fragments.Add(row.Id);
                fragmentTrees.Add(row.Tree);
                fragmentOwnerKind.Add(row.OwnerKind);
                fragmentOwner.Add(row.Owner ?? string.Empty);
                fragmentHost.Add(row.Host ?? string.Empty);
                fragmentUnmountOnHide.Add(row.UnmountOnHide);
                fragmentActions.Add(row.Actions ?? string.Empty);
                fragmentActionElements.Add(row.ActionElements ?? -1);
                fragmentPlatform.Add(row.Platform ?? string.Empty);
            }
        }

        public void EditorSetPlatforms(IEnumerable<PlatformRow> rows, bool required)
        {
            var list = new List<PlatformRow>(rows);
            platforms.Clear();
            platforms.AddRange(list);
            requirePlatform = required;
        }

        public void EditorSetScreen(ScreenKind kind, ScreenRow row)
        {
            switch (kind)
            {
                case ScreenKind.Loading: loadingScreen = row; break;
                case ScreenKind.Error: errorScreen = row; break;
                case ScreenKind.Critical: criticalScreen = row; break;
            }
        }

        public void EditorSetAffixes(ViewKind kind, string newPrefix, string newPostfix)
        {
            if (kind == ViewKind.Popup)
            {
                popupPrefix = newPrefix ?? string.Empty;
                popupPostfix = newPostfix ?? string.Empty;
            }
            else
            {
                prefix = newPrefix ?? string.Empty;
                postfix = newPostfix ?? string.Empty;
            }
        }
#endif
    }
}
