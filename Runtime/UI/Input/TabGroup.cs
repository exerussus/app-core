using System;
using System.Collections.Generic;
using UnityEngine.UIElements;

namespace Exerussus.AppCore.UI
{
    /// <summary>
    /// Вкладки: кнопки и панели в паре по порядку. Выбранная кнопка получает <c>ui-tab--selected</c>,
    /// невыбранные панели скрываются.
    /// </summary>
    /// <remarks>
    /// Связывание — по классам в вёрстке (<see cref="Bind"/>) или явными массивами. Панелей может не быть:
    /// тогда это просто переключатель с событием <see cref="Changed"/>. Скрытие панели — <c>display: none</c>,
    /// это пересчёт раскладки, но только на смену вкладки, не в кадре.
    /// </remarks>
    public sealed class TabGroup
    {
        public const string TabClass = "ui-tab";
        public const string PanelClass = "ui-tab-panel";
        public const string SelectedClass = "ui-tab--selected";

        private readonly VisualElement[] _tabs;
        private readonly VisualElement[] _panels;

        public TabGroup(VisualElement[] tabs, VisualElement[] panels = null, int selected = 0)
        {
            _tabs = tabs ?? Array.Empty<VisualElement>();
            _panels = panels ?? Array.Empty<VisualElement>();

            // Клик и подтверждение с клавиатуры или геймпада: submit по кнопке ClickEvent не порождает.
            for (var i = 0; i < _tabs.Length; i++)
            {
                _tabs[i]?.RegisterCallback<ClickEvent, (TabGroup group, int index)>(static (_, a) => a.group.Select(a.index), (this, i));
                _tabs[i]?.RegisterCallback<NavigationSubmitEvent, (TabGroup group, int index)>(static (_, a) => a.group.Select(a.index), (this, i));
            }

            // Сохранённый индекс мог остаться от версии, где вкладок было больше: без выбора видны были бы все панели сразу.
            Selected = -1;
            Select(Math.Clamp(selected, 0, Math.Max(0, _tabs.Length - 1)), false);
        }

        public int Selected { get; private set; }
        public int Count => _tabs.Length;

        /// <summary>Выбрана другая вкладка: индекс новой.</summary>
        public event Action<int> Changed;

        /// <summary>Кнопки — элементы с <paramref name="tabClass"/>, панели — с <paramref name="panelClass"/>, по порядку в дереве.</summary>
        public static TabGroup Bind(VisualElement root, int selected = 0, string tabClass = TabClass, string panelClass = PanelClass)
        {
            var tabs = new List<VisualElement>();
            var panels = new List<VisualElement>();
            root.Query(className: tabClass).ToList(tabs);
            root.Query(className: panelClass).ToList(panels);
            return new TabGroup(tabs.ToArray(), panels.ToArray(), selected);
        }

        public void Select(int index) => Select(index, true);

        private void Select(int index, bool notify)
        {
            if (_tabs.Length == 0 || index < 0 || index >= _tabs.Length || index == Selected) return;
            Selected = index;

            for (var i = 0; i < _tabs.Length; i++) _tabs[i]?.EnableInClassList(SelectedClass, i == index);
            for (var i = 0; i < _panels.Length; i++)
                if (_panels[i] != null) _panels[i].style.display = i == index ? DisplayStyle.Flex : DisplayStyle.None;

            if (notify) Changed?.Invoke(index);
        }
    }
}
