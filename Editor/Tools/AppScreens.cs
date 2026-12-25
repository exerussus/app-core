using System;
using System.Collections.Generic;
using System.IO;
using Exerussus.AppCore.Navigation;
using Exerussus.AppCore.Screens;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;
using Unity.Scripting.LifecycleManagement;

namespace Exerussus.AppCore.Editor
{
    /// <summary>
    /// Скрины в редакторе: реестр в согласии с диском, стандартная вёрстка пакета, скаффолд, договор по именам.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Источник правды в рантайме — строка реестра; папки в рантайме не сканируются. Редактор держит строку в
    /// согласии с диском: своя вёрстка по каноническому пути (<c>Assets/App/Screens/Loading/loading.uxml</c>)
    /// заменяет стандартную, удалённая — возвращает стандартную. Вёрстка не по канону, поставленная через
    /// <c>app.screen.set</c>, не трогается.
    /// </para>
    /// <para>
    /// Контроллер по канону (<c>AppLoadingScreenController</c> в той же папке) попадает в строку сам, если в ней
    /// пусто; удалён файл — строка очищается.
    /// </para>
    /// </remarks>
    public static class AppScreens
    {
        public static readonly ScreenKind[] Kinds = { ScreenKind.Loading, ScreenKind.Error, ScreenKind.Critical };

        // ============================================================ синхронизация

        /// <summary>
        /// Сверяет строки скринов с диском. <paramref name="controllersChanged"/> — поменялись типы контроллеров,
        /// фабрику пора перегенерировать.
        /// </summary>
        public static List<string> Sync(NavigationSettings s, out bool controllersChanged)
        {
            var lines = new List<string>();
            controllersChanged = false;
            if (s == null) return lines;

            foreach (var kind in Kinds)
            {
                var row = s.GetScreen(kind);
                var before = row;

                // Старые реестры: новые поля получают значения по умолчанию один раз.
                if (row.Defaults < NavigationSettings.ScreenRow.CurrentDefaults)
                {
                    var defaults = NavigationSettings.ScreenRow.Default(kind);
                    if (row.Defaults < 1)
                    {
                        row.ShowDelay = defaults.ShowDelay;
                        row.MinVisible = defaults.MinVisible;
                    }

                    row.Defaults = NavigationSettings.ScreenRow.CurrentDefaults;
                    lines.Add($"✓ скрин {Name(kind)}: значения по умолчанию дописаны");
                }

                if (!row.Off)
                {
                    var own = AssetDatabase.LoadAssetAtPath<VisualTreeAsset>(AppCorePaths.ScreenUxmlPath(kind));
                    var standard = AssetDatabase.LoadAssetAtPath<VisualTreeAsset>(AppCorePaths.DefaultScreenUxmlPath(kind));

                    // Своя по канону — вместо пустой или стандартной; вёрстку не по канону не трогаем.
                    if (own != null && (row.Tree == null || row.Tree == standard) && row.Tree != own)
                    {
                        row.Tree = own;
                        lines.Add($"✓ скрин {Name(kind)}: своя вёрстка {AppCorePaths.ScreenUxmlPath(kind)}");
                    }
                    else if (row.Tree == null && standard != null)
                    {
                        row.Tree = standard;
                        lines.Add($"✓ скрин {Name(kind)}: стандартная вёрстка пакета");
                    }
                }

                var canonical = AppCorePaths.ScreenControllerFullName(kind);
                // Скрипт, а не файл: контроллер попадает в фабрику, только когда Unity его уже импортировал, — иначе
                // фабрика скомпилировалась бы раньше него и сослалась на несуществующий тип.
                var hasFile = AssetDatabase.LoadAssetAtPath<MonoScript>(AppCorePaths.ScreenControllerPath(kind)) != null;

                // Файл по канону ещё не значит тип по канону: другой namespace или базовый класс сломали бы фабрику.
                var unknownBase = string.Empty;
                var problem = hasFile ? CanonicalProblem(kind, out unknownBase) : null;
                if (hasFile && unknownBase.Length > 0)
                {
                    // Не нашли базовый класс — не повод снимать работающий контроллер; новый без него не подключаем.
                    if (row.ControllerType != canonical)
                        lines.Add($"! скрин {Name(kind)}: {AppCorePaths.ScreenControllerPath(kind)} — базовый класс {unknownBase} не найден; контроллер не подключён, после компиляции — app.generate");
                }
                else if (problem != null)
                {
                    if (row.ControllerType == canonical)
                    {
                        row.ControllerType = string.Empty;
                        controllersChanged = true;
                    }

                    lines.Add($"! скрин {Name(kind)}: {AppCorePaths.ScreenControllerPath(kind)} — {problem}; контроллер не подключён");
                }
                else if (hasFile && string.IsNullOrEmpty(row.ControllerType))
                {
                    row.ControllerType = canonical;
                    controllersChanged = true;
                    lines.Add($"✓ скрин {Name(kind)}: контроллер {canonical}");
                }
                else if (!hasFile && row.ControllerType == canonical && !ScriptExists(AppCorePaths.ScreenControllerName(kind)))
                {
                    row.ControllerType = string.Empty;
                    controllersChanged = true;
                    lines.Add($"✓ скрин {Name(kind)}: контроллера {canonical} больше нет");
                }

                if (!Same(before, row)) AppRegistry.SetScreen(kind, row);
            }

            return lines;
        }

        /// <summary>Синхронизация с перегенерацией фабрики, если поменялись контроллеры.</summary>
        public static List<string> SyncAndGenerate(NavigationSettings s, out bool needsCompile)
        {
            var lines = Sync(s, out var controllersChanged);
            needsCompile = controllersChanged && ViewCodeGenerator.WriteControllerFactory(s, out _);
            return lines;
        }

        private static bool Same(NavigationSettings.ScreenRow a, NavigationSettings.ScreenRow b) =>
            a.Tree == b.Tree && a.ControllerType == b.ControllerType && a.Off == b.Off && a.Defaults == b.Defaults &&
            a.FadeSeconds.Equals(b.FadeSeconds) && a.ShowDelay.Equals(b.ShowDelay) && a.MinVisible.Equals(b.MinVisible);

        /// <summary>Строка ссылается на стандартную вёрстку пакета.</summary>
        public static bool IsStandard(ScreenKind kind, VisualTreeAsset tree) =>
            tree != null && AssetDatabase.GetAssetPath(tree) == AppCorePaths.DefaultScreenUxmlPath(kind);

        public static string Name(ScreenKind kind) => AppCorePaths.ScreenFileName(kind);

        public static bool TryParse(string raw, out ScreenKind kind)
        {
            foreach (var k in Kinds)
            {
                if (!string.Equals(Name(k), (raw ?? string.Empty).Trim(), StringComparison.OrdinalIgnoreCase)) continue;
                kind = k;
                return true;
            }

            kind = default;
            return false;
        }

        // ============================================================ скаффолд

        /// <summary>
        /// Копирует стандартную вёрстку пакета в канонический путь проекта и ставит её в реестр. Дальше проект ею
        /// владеет. <paramref name="controller"/> — ещё и заготовка контроллера по канону.
        /// </summary>
        public static AppViewTools.Report Scaffold(ScreenKind kind, bool force, bool controller)
        {
            var report = new AppViewTools.Report();
            var dir = AppCorePaths.ScreenDir(kind);
            Directory.CreateDirectory(dir);

            Copy(AppCorePaths.DefaultScreenUxmlPath(kind), AppCorePaths.ScreenUxmlPath(kind), force, report);
            Copy(AppCorePaths.DefaultScreenUssPath(kind), AppCorePaths.ScreenUssPath(kind), force, report);

            if (controller)
            {
                var path = AppCorePaths.ScreenControllerPath(kind);
                if (File.Exists(path) && !force) report.Warn($"{path} уже есть — не трогаю (--force перезапишет)");
                else
                {
                    File.WriteAllText(path, ControllerTemplate(kind));
                    report.Add("✓ " + path);
                    report.NeedsCompile = true;
                }
            }

            // Точечный импорт, как у генератора вью: без Refresh всей базы. Скрипт контроллера импортируется до
            // сверки — фабрика сошлётся на тип только вместе с ним, в одной компиляции после команды.
            AssetDatabase.ImportAsset(AppCorePaths.ScreensDir, ImportAssetOptions.ForceSynchronousImport);
            AssetDatabase.ImportAsset(dir, ImportAssetOptions.ForceSynchronousImport);
            AssetDatabase.ImportAsset(AppCorePaths.ScreenUssPath(kind), ImportAssetOptions.ForceSynchronousImport);
            AssetDatabase.ImportAsset(AppCorePaths.ScreenUxmlPath(kind), ImportAssetOptions.ForceSynchronousImport);
            if (controller && File.Exists(AppCorePaths.ScreenControllerPath(kind)))
                AssetDatabase.ImportAsset(AppCorePaths.ScreenControllerPath(kind), ImportAssetOptions.ForceSynchronousImport);

            var s = AppRegistry.Require();

            // Своя вёрстка заменяет стандартную, даже если строка уже на ней.
            var row = s.GetScreen(kind);
            var own = AssetDatabase.LoadAssetAtPath<VisualTreeAsset>(AppCorePaths.ScreenUxmlPath(kind));
            if (own != null && row.Tree != own && (row.Tree == null || IsStandard(kind, row.Tree)))
            {
                row.Tree = own;
                row.Off = false;
                AppRegistry.SetScreen(kind, row);
            }
            else if (own != null && row.Tree != own)
            {
                report.Warn($"в реестре вёрстка не по канону ({AssetDatabase.GetAssetPath(row.Tree)}) — оставляю её; своя по канону заработает после app.screen.set {Name(kind)} --uxml \"\"");
            }

            var lines = SyncAndGenerate(s, out var compile);
            foreach (var line in lines) report.Add(line);
            if (compile) report.NeedsCompile = true;
            return report;
        }

        private static void Copy(string from, string to, bool force, AppViewTools.Report report)
        {
            if (!File.Exists(from)) throw new AppToolException($"В пакете нет {from}.");
            if (File.Exists(to) && !force)
            {
                report.Warn($"{to} уже есть — не трогаю (--force перезапишет)");
                return;
            }

            File.Copy(from, to, true);
            report.Add("✓ " + to);
        }

        private static string ControllerTemplate(ScreenKind kind)
        {
            var name = AppCorePaths.ScreenControllerName(kind);
            var body = kind switch
            {
                ScreenKind.Loading => @"        // Элементы progress и status ядро заполняет само; здесь — своё поведение показа и ухода.
        public override UniTask OnShow(bool instant)
        {
            Root.style.opacity = 1f;
            return UniTask.CompletedTask;
        }

        public override UniTask OnHide()
        {
            Root.style.opacity = 0f;
            return UniTask.CompletedTask;
        }",
                ScreenKind.Error => @"        // Элементы message и close ядро заполняет само; здесь — своё поведение показа и ухода.
        public override UniTask OnShow(string message, Action dismiss) => UniTask.CompletedTask;

        public override UniTask OnHide() => UniTask.CompletedTask;",
                _ => @"        // Элементы title, message, details, reboot и quit ядро заполняет само; здесь — своё поведение показа.
        public override UniTask OnShow(string message, bool canReboot, Action reboot, Action quit) => UniTask.CompletedTask;",
            };

            var baseType = kind switch
            {
                ScreenKind.Loading => nameof(LoadingScreenController),
                ScreenKind.Error => nameof(ErrorScreenController),
                _ => nameof(CriticalScreenController),
            };

            return $@"using System;
using Cysharp.Threading.Tasks;
using Exerussus.AppCore.Screens;

namespace {AppCorePaths.ScreensNamespace}
{{
    public sealed class {name} : {baseType}
    {{
{body}
    }}
}}
";
        }

        // ============================================================ договор по именам

        /// <summary>Обязательные элементы вёрстки скрина без контроллера.</summary>
        public static (string name, Type type)[] RequiredNames(ScreenKind kind) => kind switch
        {
            ScreenKind.Error => new[] { (ScreenNames.Message, typeof(Label)), (ScreenNames.Close, typeof(Button)) },
            ScreenKind.Critical => new[] { (ScreenNames.Message, typeof(Label)), (ScreenNames.Quit, typeof(Button)) },
            _ => Array.Empty<(string, Type)>(),
        };

        /// <summary>
        /// Что не так с файлом контроллера по канону: класс, namespace и базовый тип читаются из текста — скрипт
        /// подключается в одной компиляции с фабрикой, до неё типа ещё нет. <c>null</c> — подходит.
        /// </summary>
        public static string CanonicalProblem(ScreenKind kind) => CanonicalProblem(kind, out _);

        /// <param name="unknownBase">Базовый класс, о котором ничего не известно: ни файла, ни собранного типа. Пусто — всё ясно.</param>
        internal static string CanonicalProblem(ScreenKind kind, out string unknownBase)
        {
            unknownBase = string.Empty;
            string text;
            try { text = File.ReadAllText(AppCorePaths.ScreenControllerPath(kind)); }
            catch (Exception) { return null; }

            var name = AppCorePaths.ScreenControllerName(kind);
            var ns = System.Text.RegularExpressions.Regex.Escape(AppCorePaths.ScreensNamespace);
            if (!System.Text.RegularExpressions.Regex.IsMatch(text, @"\bnamespace\s+" + ns + @"\s*[{;]"))
                return $"класс не в namespace {AppCorePaths.ScreensNamespace}";

            var expected = kind switch
            {
                ScreenKind.Loading => typeof(LoadingScreenController),
                ScreenKind.Error => typeof(ErrorScreenController),
                _ => typeof(CriticalScreenController),
            };

            var declaration = System.Text.RegularExpressions.Regex.Match(text, @"\bclass\s+" + name + @"\b[^{]*");
            if (!declaration.Success) return $"нет класса {name}";
            var inherits = Inherits(declaration.Value, expected, 0, ref unknownBase);
            if (inherits == false) return $"{name} должен наследовать {expected.Name}";
            if (System.Text.RegularExpressions.Regex.IsMatch(declaration.Value, @"\babstract\b") ||
                System.Text.RegularExpressions.Regex.IsMatch(text, @"\babstract\s+(sealed\s+|partial\s+)*class\s+" + name + @"\b"))
                return $"{name} абстрактный";
            return null;
        }

        /// <summary>
        /// Объявление класса ведёт к нужной базе — прямо или через свои промежуточные классы. Сначала тексты скриптов (собранный
        /// тип после правки ещё прежний), затем собранные типы. <c>null</c> — базовый класс не нашёлся.
        /// </summary>
        private static bool? Inherits(string declaration, Type expected, int depth, ref string unknownBase)
        {
            var match = System.Text.RegularExpressions.Regex.Match(declaration, @":\s*(?:global::)?(?:[\w]+\.)*(\w+)");
            if (!match.Success) return false;
            var name = match.Groups[1].Value;
            if (name == expected.Name) return true;
            if (depth >= 8) return false;

            foreach (var guid in AssetDatabase.FindAssets(name + " t:MonoScript"))
            {
                var path = AssetDatabase.GUIDToAssetPath(guid);
                if (Path.GetFileNameWithoutExtension(path) != name || !File.Exists(path)) continue;
                var next = System.Text.RegularExpressions.Regex.Match(File.ReadAllText(path), @"\bclass\s+" + name + @"\b[^{]*");
                if (next.Success) return Inherits(next.Value, expected, depth + 1, ref unknownBase);
            }

            foreach (var type in TypeCache.GetTypesDerivedFrom<AppScreenController>())
                if (type.Name == name || type.Name.StartsWith(name + "`", StringComparison.Ordinal)) return expected.IsAssignableFrom(type);

            unknownBase = name;
            return null;
        }

        // Файл контроллера по канону удалён: тип ещё жив в загруженном домене, поэтому смотрим скрипты на диске —
        // класс могли перенести в другую папку под тем же именем файла.
        private static bool ScriptExists(string className)
        {
            foreach (var guid in AssetDatabase.FindAssets(className + " t:MonoScript"))
                if (Path.GetFileNameWithoutExtension(AssetDatabase.GUIDToAssetPath(guid)) == className) return true;
            return false;
        }
    }

    /// <summary>Постпроцессор: своя вёрстка и контроллер скрина по канону, стандартная вёрстка пакета.</summary>
    [NoAutoStaticsCleanup]
    internal sealed class ScreenAssetPostprocessor : AssetPostprocessor
    {
        private static bool _queued;

        private static void OnPostprocessAllAssets(string[] imported, string[] deleted, string[] moved, string[] movedFrom)
        {
            // Удаление и перенос — сразу: Unity компилирует удаление скрипта в этом же обновлении, и фабрика должна
            // перестать ссылаться на тип до компиляции, иначе ошибка и домен не перезагрузится.
            if (Touches(deleted) || Touches(movedFrom))
            {
                Run();
                return;
            }

            if (!Touches(imported) && !Touches(moved)) return;
            if (_queued) return;

            // Новое — после импорта: скрипт контроллера к этому моменту уже в базе ассетов.
            _queued = true;
            EditorApplication.delayCall += Run;
        }

        private static bool _afterPlay;

        private static void Run()
        {
            _queued = false;
            if (EditorApplication.isPlayingOrWillChangePlaymode)
            {
                // В Play реестр не трогаем, но сверку не теряем: она пройдёт при выходе из Play.
                if (_afterPlay) return;
                _afterPlay = true;
                EditorApplication.playModeStateChanged += OnPlayModeChanged;
                return;
            }

            Sync();
        }

        private static void OnPlayModeChanged(PlayModeStateChange state)
        {
            if (state != PlayModeStateChange.EnteredEditMode) return;
            EditorApplication.playModeStateChanged -= OnPlayModeChanged;
            _afterPlay = false;
            Sync();
        }

        private static void Sync()
        {
            var s = AppCoreAssets.FindNavigationSettings();
            if (s == null) return;

            try
            {
                foreach (var line in AppScreens.SyncAndGenerate(s, out _))
                    if (line.StartsWith("!", StringComparison.Ordinal)) Debug.LogWarning("[AppCore] " + line.Substring(1).Trim());
            }
            catch (Exception e) { Debug.LogException(e); }
        }

        private static bool Touches(string[] paths)
        {
            foreach (var raw in paths)
            {
                var path = raw.Replace('\\', '/');
                if (path.StartsWith(AppCorePaths.ScreensDir + "/", StringComparison.Ordinal)) return true;
                if (path.StartsWith(AppCorePaths.DefaultScreensDir + "/", StringComparison.Ordinal)) return true;
            }

            return false;
        }
    }
}
