using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UIElements;
using Exerussus.AppCore.Navigation;

namespace Exerussus.AppCore.Views
{
    /// <summary>Что делает кнопка с классом действия.</summary>
    internal enum ViewActionKind : byte
    {
        None = 0,
        ToPage = 1,
        OpenPopup = 2,
        Back = 3,
        Signal = 4,
    }

    /// <summary>Действие класса: вид и цель (индекс id страницы или попапа).</summary>
    internal readonly struct ViewAction
    {
        public readonly ViewActionKind Kind;
        public readonly ushort Target;

        public ViewAction(ViewActionKind kind, int target)
        {
            Kind = kind;
            Target = (ushort)target;
        }
    }

    /// <summary>
    /// Класс действия, готовый к проверке элемента: номер строки вместо самой строки — проверка сравнивает числа, без
    /// поиска в словарях на каждую пару «элемент × класс проекта».
    /// </summary>
    internal readonly struct ActionClass
    {
        public readonly UniqueStyleString Name;
        public readonly ViewAction Action;

        public ActionClass(string name, ViewAction action)
        {
            Name = new UniqueStyleString(name);
            Action = action;
        }
    }

    /// <summary>
    /// Реестр вью, развёрнутый в плоские массивы. Строится раннером один раз на старте.
    /// </summary>
    /// <remarks>
    /// Все вью лежат в одном пространстве слотов: страницы [0, P), попапы [P, P+Q), фрагменты [P+Q, N).
    /// Состояние раннера — массивы по слоту. Свойства страниц и фрагментов — массивы по позиции внутри вида.
    /// </remarks>
    internal sealed class ViewTable
    {
        public const string BackClass = "to-back-page__navigation";
        public const string SignalClass = "signal-button";

        public int PageCount;
        public int PopupCount;
        public int FragmentCount;
        public int Count;

        // ------------------------------------------------------------ по слоту

        public string[] Ids;
        public ViewKind[] Kinds;
        public VisualTreeAsset[] Trees;

        /// <summary>Вью другой платформы: номер занят (id — позиции), но для раннера его нет.</summary>
        public bool[] Excluded;

        /// <summary>Классы действий, встречающиеся в вёрстке вью. <c>null</c> — генератор не записал, проверяются все.</summary>
        public ActionClass[][] ActionClasses;

        /// <summary>Элементов с действием, которые не кнопки, в вёрстке вью. −1 — неизвестно, проверяются все элементы.</summary>
        public int[] ActionElements;

        // ------------------------------------------------------------ страницы (по позиции)

        public PageBackAction[] Back;
        public PageId[] BackTarget;
        public PageCursorMode[] Cursor;

        // ------------------------------------------------------------ фрагменты (по позиции)

        /// <summary>Слот вью-владельца; -1 — владелец не найден.</summary>
        public int[] FragmentOwnerSlot;
        public string[] FragmentHost;
        public bool[] FragmentUnmountOnHide;

        // ------------------------------------------------------------ классы действий

        public Dictionary<string, ViewAction> ActionByClass;
        public ActionClass[] AllActionClasses;

        // Колонки «Действия» строк реестра — только на время сборки таблицы.
        private string[] _actionNames;

        private Dictionary<string, int>[] _byName;

        public int PageSlot(int position) => position;
        public int PopupSlot(int position) => PageCount + position;
        public int FragmentSlot(int position) => PageCount + PopupCount + position;

        public int SlotOf(PageId id) => id.Index == 0 || id.Index > PageCount ? -1 : Own(id.Index - 1);
        public int SlotOf(PopupId id) => id.Index == 0 || id.Index > PopupCount ? -1 : Own(PageCount + id.Index - 1);
        public int SlotOf(FragmentId id) => id.Index == 0 || id.Index > FragmentCount ? -1 : Own(PageCount + PopupCount + id.Index - 1);

        private int Own(int slot) => Excluded[slot] ? -1 : slot;

        /// <summary>Первая видимая страница (своя или общая) — стартовая; −1 — страниц нет.</summary>
        public int FirstPage()
        {
            for (var i = 0; i < PageCount; i++)
                if (!Excluded[i]) return i;
            return -1;
        }

        public PageId PageAt(int slot) => new(slot + 1);
        public PopupId PopupAt(int slot) => new(slot - PageCount + 1);
        public FragmentId FragmentAt(int slot) => new(slot - PageCount - PopupCount + 1);

        public bool IsPage(int slot) => slot >= 0 && slot < PageCount;
        public bool IsPopup(int slot) => slot >= PageCount && slot < PageCount + PopupCount;
        public bool IsFragment(int slot) => slot >= PageCount + PopupCount && slot < Count;

        public int FragmentPosition(int slot) => slot - PageCount - PopupCount;
        public int PagePosition(int slot) => slot;

        public bool TryFind(ViewKind kind, string id, out int position)
        {
            position = -1;
            if (string.IsNullOrEmpty(id)) return false;
            if (!_byName[(int)kind].TryGetValue(id, out var found) || Excluded[SlotAt(kind, found)]) return false;
            position = found;
            return true;
        }

        private bool TryFindAny(ViewKind kind, string id, out int position)
        {
            position = -1;
            return !string.IsNullOrEmpty(id) && _byName[(int)kind].TryGetValue(id, out position);
        }

        private int SlotAt(ViewKind kind, int position) => kind switch
        {
            ViewKind.Page => PageSlot(position),
            ViewKind.Popup => PopupSlot(position),
            _ => FragmentSlot(position),
        };

        /// <summary>Разворачивает реестр. Ошибка — в <paramref name="error"/>; дубли и пустые id делают таблицу непригодной.</summary>
        public static ViewTable Build(NavigationSettings settings, out string error) => Build(settings, null, out error);

        /// <summary>
        /// Разворачивает реестр для платформы: вью других платформ остаются в нумерации, но не находятся ни по имени, ни
        /// по id. Пустая <paramref name="platform"/> — без отбора (платформ нет или раннеру её не задали).
        /// </summary>
        public static ViewTable Build(NavigationSettings settings, string platform, out string error)
        {
            error = null;
            if (!string.IsNullOrEmpty(platform) && settings.IndexOfPlatform(platform) < 0)
            {
                error = $"платформы \"{platform}\" (поле раннера) нет в реестре";
                return null;
            }

            if (string.IsNullOrEmpty(platform) && settings.RequirePlatform)
            {
                error = "у раннера не задана платформа, а реестр её требует";
                return null;
            }

            var t = new ViewTable
            {
                PageCount = settings.Pages.Count,
                PopupCount = settings.Popups.Count,
                FragmentCount = settings.Fragments.Count,
            };
            t.Count = t.PageCount + t.PopupCount + t.FragmentCount;

            if (t.PageCount + t.PopupCount + t.FragmentCount > ushort.MaxValue - 1)
            {
                error = "слишком много вью в реестре";
                return null;
            }

            t.Ids = new string[t.Count];
            t.Kinds = new ViewKind[t.Count];
            t.Trees = new VisualTreeAsset[t.Count];
            t.Excluded = new bool[t.Count];
            t.ActionClasses = new ActionClass[t.Count][];
            t._actionNames = new string[t.Count];
            t.ActionElements = new int[t.Count];
            t.Back = new PageBackAction[t.PageCount];
            t.BackTarget = new PageId[t.PageCount];
            t.Cursor = new PageCursorMode[t.PageCount];
            t.FragmentOwnerSlot = new int[t.FragmentCount];
            t.FragmentHost = new string[t.FragmentCount];
            t.FragmentUnmountOnHide = new bool[t.FragmentCount];
            t._byName = new[]
            {
                new Dictionary<string, int>(t.PageCount, StringComparer.Ordinal),
                new Dictionary<string, int>(t.PopupCount, StringComparer.Ordinal),
                new Dictionary<string, int>(t.FragmentCount, StringComparer.Ordinal),
            };

            for (var i = 0; i < t.PageCount; i++)
            {
                var row = settings.GetPage(i);
                if (!t.Register(ViewKind.Page, i, t.PageSlot(i), row.Id, row.Tree, row.Actions, row.ActionElements, out error)) return null;
                t.Exclude(t.PageSlot(i), row.Platform, platform);
                t.Back[i] = row.Back;
                t.Cursor[i] = row.Cursor;
            }

            for (var i = 0; i < t.PopupCount; i++)
            {
                var row = settings.GetPopup(i);
                if (!t.Register(ViewKind.Popup, i, t.PopupSlot(i), row.Id, row.Tree, row.Actions, row.ActionElements, out error)) return null;
                t.Exclude(t.PopupSlot(i), row.Platform, platform);
            }

            for (var i = 0; i < t.FragmentCount; i++)
            {
                var row = settings.GetFragment(i);
                if (!t.Register(ViewKind.Fragment, i, t.FragmentSlot(i), row.Id, row.Tree, row.Actions, row.ActionElements, out error)) return null;
                t.Exclude(t.FragmentSlot(i), row.Platform, platform);
                t.FragmentHost[i] = string.IsNullOrEmpty(row.Host) ? null : row.Host;
                t.FragmentUnmountOnHide[i] = row.UnmountOnHide;
            }

            // Ссылки между вью — после того, как известны все id.
            for (var i = 0; i < t.PageCount; i++)
            {
                if (t.Excluded[t.PageSlot(i)] || t.Back[i] != PageBackAction.ToPage) continue;

                var target = settings.GetPage(i).BackTarget;
                if (t.TryFind(ViewKind.Page, target, out var position)) t.BackTarget[i] = new PageId(position + 1);
                else Debug.LogWarning($"[AppCore] У страницы \"{t.Ids[i]}\" цель «Назад» \"{target}\" не найдена в реестре — «назад» с неё не сработает.");
            }

            for (var i = 0; i < t.FragmentCount; i++)
            {
                var row = settings.GetFragment(i);
                t.FragmentOwnerSlot[i] = -1;
                if (t.Excluded[t.FragmentSlot(i)]) continue;

                if (row.OwnerKind == ViewKind.Page && t.TryFind(ViewKind.Page, row.Owner, out var page)) t.FragmentOwnerSlot[i] = t.PageSlot(page);
                else if (row.OwnerKind == ViewKind.Popup && t.TryFind(ViewKind.Popup, row.Owner, out var popup)) t.FragmentOwnerSlot[i] = t.PopupSlot(popup);
                else Debug.LogError($"[AppCore] У фрагмента \"{row.Id}\" не найден владелец {row.OwnerKind} \"{row.Owner}\" — показать его будет негде.");
            }

            // Рассинхрон ассета (слияние веток): вью иначе пропало бы молча.
            for (var slot = 0; slot < t.Count && !string.IsNullOrEmpty(platform); slot++)
            {
                var kind = t.Kinds[slot];
                var own = settings.PlatformOf(kind, slot - t.SlotAt(kind, 0));
                if (own.Length > 0 && settings.IndexOfPlatform(own) < 0) Debug.LogError($"[AppCore] {kind} \"{t.Ids[slot]}\": платформы \"{own}\" нет в реестре — вью никому не видно.");
                else if (own.Length == 0 && settings.RequirePlatform) Debug.LogError($"[AppCore] {kind} \"{t.Ids[slot]}\": не указана платформа, а реестр её требует.");
            }

            t.BuildActions(settings);
            return t;
        }

        private bool Register(ViewKind kind, int position, int slot, string id, VisualTreeAsset tree, string actions, int? actionElements,
                              out string error)
        {
            error = null;

            if (string.IsNullOrEmpty(id))
            {
                error = $"пустой id в реестре ({kind}, позиция {position})";
                return false;
            }

            if (_byName[(int)kind].ContainsKey(id))
            {
                error = $"дублирующийся id {kind} \"{id}\" в реестре";
                return false;
            }

            _byName[(int)kind].Add(id, position);
            Ids[slot] = id;
            Kinds[slot] = kind;
            Trees[slot] = tree;
            ActionElements[slot] = actionElements ?? -1;
            _actionNames[slot] = actions;
            return true;
        }

        private void Exclude(int slot, string viewPlatform, string platform)
        {
            if (string.IsNullOrEmpty(platform) || string.IsNullOrEmpty(viewPlatform)) return;
            if (string.Equals(viewPlatform, platform, StringComparison.Ordinal)) return;
            Excluded[slot] = true;
            Trees[slot] = null;
        }

        private void BuildActions(NavigationSettings settings)
        {
            ActionByClass = new Dictionary<string, ViewAction>(StringComparer.Ordinal)
            {
                [BackClass] = new(ViewActionKind.Back, 0),
                [SignalClass] = new(ViewActionKind.Signal, 0),
            };

            var entries = settings.Entries;
            for (var i = 0; i < entries.Count; i++)
            {
                var entry = entries[i];
                if (!entry.Bound || string.IsNullOrEmpty(entry.ClassName)) continue;

                // Класс вью другой платформы остаётся в таблице: нажатие даст ошибку «нет такой страницы», а не тишину.
                // Один-к-одному гарантирует редактор. Дубликат класса перезаписывает, а не роняет приложение.
                if (entry.Kind == NavigationSettings.EntryKind.Page && TryFindAny(ViewKind.Page, entry.Page, out var page))
                    ActionByClass[entry.ClassName] = new ViewAction(ViewActionKind.ToPage, page + 1);
                else if (entry.Kind == NavigationSettings.EntryKind.Popup && TryFindAny(ViewKind.Popup, entry.Page, out var popup))
                    ActionByClass[entry.ClassName] = new ViewAction(ViewActionKind.OpenPopup, popup + 1);
            }

            AllActionClasses = new ActionClass[ActionByClass.Count];
            var index = 0;
            foreach (var pair in ActionByClass) AllActionClasses[index++] = new ActionClass(pair.Key, pair.Value);

            var own = new List<ActionClass>();
            for (var slot = 0; slot < Count; slot++)
            {
                if (string.IsNullOrWhiteSpace(_actionNames[slot])) continue;   // null — проверяются все

                own.Clear();
                foreach (var name in _actionNames[slot].Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries))
                    if (ActionByClass.TryGetValue(name, out var action)) own.Add(new ActionClass(name, action));
                ActionClasses[slot] = own.ToArray();
            }

            _actionNames = null;
        }
    }
}
