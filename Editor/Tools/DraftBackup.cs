using System;
using System.IO;
using UnityEngine;

namespace Exerussus.AppCore.Editor
{
    /// <summary>
    /// Несохранённые правки страницы App перед перезагрузкой скриптов: соседняя вкладка, агент или правка кода вызывают её
    /// без вопросов, а черновики живут только в памяти. Копия ложится в <c>Library</c> (не в проект), путь — в консоль.
    /// </summary>
    public static class DraftBackup
    {
        public const string Folder = "Library/AppCoreDrafts";

        /// <summary>Сохранить копию черновика. Исключений не бросает: ни закрытие окна, ни перезагрузку скриптов она не держит.</summary>
        public static void Save(string fileName, string text)
        {
            if (string.IsNullOrEmpty(text)) return;
            try
            {
                Directory.CreateDirectory(Folder);
                var path = $"{Folder}/{DateTime.Now:yyyyMMdd-HHmmss}-{fileName}";
                File.WriteAllText(path, text);
                Debug.LogWarning($"[AppCore] Страница App закрылась (окно, выход или перезагрузка скриптов) с несохранёнными правками. Их копия — {path}");
            }
            catch (Exception e)
            {
                Debug.LogWarning($"[AppCore] Копия несохранённых правок не записалась: {e.Message}");
            }
        }
    }
}
