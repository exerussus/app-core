using System;
using System.Collections.Generic;
using System.Linq;
using Exerussus.AppCore.Editor;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace Exerussus.AppCore.UI.Editor
{
    /// <summary>
    /// <c>app.validate</c> для UI-набора: UiSettings в «Shared Objects» раннера и обязательные имена в шаблонах.
    /// </summary>
    internal sealed class UiSettingsCheck : IAppValidatorCheck
    {
        public void Collect(List<AppValidator.Issue> issues)
        {
            var guids = AssetDatabase.FindAssets("t:" + nameof(UiSettings));
            if (guids.Length == 0) return;   // набор не подключён — проверять нечего

            if (guids.Length > 1)
                issues.Add(new AppValidator.Issue { Message = $"UiSettings: ассетов {guids.Length} — нужен один." });

            var settings = AssetDatabase.LoadAssetAtPath<UiSettings>(AssetDatabase.GUIDToAssetPath(guids[0]));
            if (settings == null) return;

            CheckRunners(settings, issues);

            CheckTemplate("Тост", settings.Toast.Template, settings, issues, ("text", typeof(Label)));
            CheckTemplate("Тултип", settings.Tooltip.Template, settings, issues, ("text", typeof(Label)));
            CheckTemplate("Всплывающий текст", settings.FloatingText.Template, settings, issues, ("text", typeof(Label)));
            CheckTemplate("Подтверждение", settings.Confirm.Template, settings, issues,
                ("title", typeof(Label)), ("body", typeof(Label)), ("ok", typeof(Button)));
        }

        private static void CheckRunners(UiSettings settings, List<AppValidator.Issue> issues)
        {
            var runners = UnityEngine.Object.FindObjectsByType<AppRunner>(FindObjectsInactive.Include)
                .Where(r => r != null && r.gameObject.scene.IsValid() && !EditorUtility.IsPersistent(r));

            foreach (var runner in runners)
            {
                var shared = new SerializedObject(runner).FindProperty("sharedObjects");
                var found = false;
                for (var i = 0; shared != null && i < shared.arraySize; i++)
                    if (shared.GetArrayElementAtIndex(i).objectReferenceValue == settings) { found = true; break; }

                if (!found)
                    issues.Add(new AppValidator.Issue
                    {
                        Message = $"UiSettings нет в «Shared Objects» раннера {runner.gameObject.scene.name}/{runner.name} — UI-сервисы поднимутся без шаблонов (ui.scaffold all добавит).",
                        Context = runner,
                    });
            }
        }

        private static void CheckTemplate(string label, VisualTreeAsset template, UiSettings settings, List<AppValidator.Issue> issues,
                                          params (string name, Type type)[] required)
        {
            if (template == null) return;   // сервис без шаблона не поднимается — это выбор проекта

            VisualElement root;
            try { root = template.Instantiate(); }
            catch (Exception e)
            {
                issues.Add(new AppValidator.Issue { Message = $"{label}: шаблон не разворачивается — {e.Message.Split('\n')[0]}", Context = template });
                return;
            }

            foreach (var (name, type) in required)
            {
                var element = root.Q(name);
                if (element == null)
                    issues.Add(new AppValidator.Issue { Message = $"{label}: в шаблоне нет элемента «{name}» ({type.Name}).", Context = template });
                else if (!type.IsInstanceOfType(element))
                    issues.Add(new AppValidator.Issue { Message = $"{label}: «{name}» — {element.GetType().Name}, нужен {type.Name}.", Context = template });
            }
        }
    }
}
