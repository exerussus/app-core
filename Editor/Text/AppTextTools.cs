using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEngine;
using UnityEngine.TextCore.Text;
using UnityEngine.UIElements;

namespace Exerussus.AppCore.Editor
{
    /// <summary>
    /// Применение <see cref="AppTextSettings"/>: сбор набора символов, запекание в атласы,
    /// настройки текста панели и отчёт о покрытии по всей цепочке шрифтов.
    /// </summary>
    public static class AppTextTools
    {
        public sealed class FontResult
        {
            public string FontName;
            public int Requested;
            public int MissingInSource;
            public string Error;
        }

        public sealed class Report
        {
            public int Required;
            public int FilesScanned;
            public int OutsideSets;
            public readonly List<FontResult> Fonts = new();

            /// <summary>Символы, которых нет ни в одном шрифте цепочки.</summary>
            public readonly List<uint> Uncovered = new();

            /// <summary>
            /// Символы наборов настроек (Latin-1, пунктуация, кириллица), которых нет ни в одном шрифте, но и в исходниках они не
            /// встречаются. Целиком эти наборы не покрывает почти ни один шрифт, поэтому сборку они не останавливают.
            /// </summary>
            public readonly List<uint> MissingFromSets = new();

            /// <summary>Символы, которых нет в основном шрифте, но они закрыты запасным.</summary>
            public readonly List<uint> CoveredByFallback = new();

            /// <summary>Где в исходниках встретился непокрытый символ (первое вхождение).</summary>
            public readonly Dictionary<uint, string> Locations = new();

            public string Error;

            public bool Ok => string.IsNullOrEmpty(Error) && Uncovered.Count == 0;
        }

        // ============================================================ набор символов

        /// <summary>Разворачивает базовые наборы, доп. символы и диапазоны. Без сканирования.</summary>
        public static HashSet<uint> BuildDeclaredSet(AppTextSettings s)
        {
            var result = new HashSet<uint>();
            if (s == null) return result;

            if (s.basicLatin) AddRange(result, 0x0020, 0x007E);
            if (s.latinSupplement) AddRange(result, 0x00A0, 0x00FF);
            if (s.cyrillic) AddRange(result, 0x0400, 0x04FF);
            if (s.generalPunctuation) AddRange(result, 0x2010, 0x203A);
            if (s.arrows) AddRange(result, 0x2190, 0x2199);

            if (!string.IsNullOrEmpty(s.extraCharacters)) AddText(result, s.extraCharacters);

            foreach (var range in s.customRanges)
            {
                if (range == null) continue;
                if (!TryParseHex(range.from, out var from) || !TryParseHex(range.to, out var to)) continue;
                AddRange(result, Math.Min(from, to), Math.Max(from, to));
            }

            return result;
        }

        /// <summary>Полный набор: объявленный плюс всё не-ASCII из исходников.</summary>
        public static HashSet<uint> BuildRequiredSet(AppTextSettings s, out int filesScanned, out int outsideSets,
                                                    Dictionary<uint, string> locations = null)
        {
            var declared = BuildDeclaredSet(s);
            var result = new HashSet<uint>(declared);
            filesScanned = 0;
            outsideSets = 0;

            if (s != null && s.scanSources)
            {
                var scanned = new HashSet<uint>();
                var extensions = new List<string>(s.scanExtensions ?? new List<string>());
                var folders = new List<string>(s.scanFolders ?? new List<string>());

                // Таблицы локализации — главный источник текста: сканируются всегда, когда она включена,
                // даже если в старых настройках .loc нет в списке расширений, а таблица лежит вне папок.
                var loc = Exerussus.AppCore.Localization.LocSettings.Current;
                if (loc != null && loc.Enabled)
                {
                    if (!extensions.Exists(e => string.Equals(e, ".loc", StringComparison.OrdinalIgnoreCase))) extensions.Add(".loc");

                    // База и все пакеты каталога (маски или провайдер проекта).
                    foreach (var file in Localization.LocPackageCatalog.Collect(loc))
                    {
                        if (file.Path.IndexOf(':') >= 0 || file.Path.StartsWith("/", StringComparison.Ordinal)) continue;

                        var dir = Path.GetDirectoryName(file.Path)?.Replace('\\', '/');
                        if (!string.IsNullOrEmpty(dir) && !folders.Exists(f => !string.IsNullOrEmpty(f) && (dir + "/").StartsWith(f.Replace('\\', '/').TrimEnd('/') + "/", StringComparison.Ordinal)))
                            folders.Add(dir);
                    }
                }

                ScanSources(scanned, folders, extensions, out filesScanned, locations);

                foreach (var code in scanned)
                {
                    if (IsInvisible(code)) continue;
                    if (result.Add(code)) outsideSets++;
                }
            }

            return result;
        }

        /// <summary>Символ, для которого глифа не бывает: управляющие, нулевой ширины, варианты начертания, половинки пар.</summary>
        private static bool IsInvisible(uint code)
        {
            if (code < 0x20 || (code >= 0x7F && code < 0xA0)) return true;
            if (code is >= 0xD800 and <= 0xDFFF || code > 0x10FFFF) return true;
            if (code is >= 0xFE00 and <= 0xFE0F or >= 0xE0100 and <= 0xE01EF) return true;
            return CharUnicodeInfo.GetUnicodeCategory(char.ConvertFromUtf32((int)code), 0) == UnicodeCategory.Format;
        }

        // Пара \uD83D\uDE00 — один символ: первая альтернатива забирает обе половины.
        private static readonly Regex EscapeRx = new(@"\\u([dD][89abAB][0-9a-fA-F]{2})\\u([dD][c-fC-F][0-9a-fA-F]{2})|\\u([0-9a-fA-F]{4})|\\U([0-9a-fA-F]{8})", RegexOptions.Compiled);

        /// <summary>
        /// Все не-ASCII символы файлов целиком, а не только строковые литералы: разбор литералов
        /// со всеми экранированиями врёт чаще, чем помогает, а лишний глиф стоит меньше килобайта.
        /// </summary>
        public static void ScanSources(HashSet<uint> target, IEnumerable<string> folders, IEnumerable<string> extensions,
                                       out int filesScanned, Dictionary<uint, string> locations = null)
        {
            filesScanned = 0;

            var allowed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var ext in extensions ?? Array.Empty<string>())
            {
                if (string.IsNullOrWhiteSpace(ext)) continue;
                allowed.Add(ext.StartsWith(".") ? ext : "." + ext);
            }

            if (allowed.Count == 0) return;

            var found = new HashSet<uint>();

            foreach (var folder in folders ?? Array.Empty<string>())
            {
                if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder)) continue;

                foreach (var path in Directory.EnumerateFiles(folder, "*.*", SearchOption.AllDirectories))
                {
                    if (!allowed.Contains(Path.GetExtension(path))) continue;

                    filesScanned++;
                    var text = File.ReadAllText(path);
                    found.Clear();
                    AddText(found, text, asciiToo: false);

                    foreach (Match match in EscapeRx.Matches(text))
                    {
                        if (match.Groups[1].Success)
                        {
                            if (TryParseHex(match.Groups[1].Value, out var high) && TryParseHex(match.Groups[2].Value, out var low))
                                found.Add((uint)char.ConvertToUtf32((char)high, (char)low));
                            continue;
                        }

                        var digits = match.Groups[3].Success ? match.Groups[3].Value : match.Groups[4].Value;
                        if (TryParseHex(digits, out var code) && !IsInvisible(code)) found.Add(code);
                    }

                    foreach (var code in found)
                        if (target.Add(code) && locations != null && !locations.ContainsKey(code))
                            locations[code] = path.Replace('\\', '/');
                }
            }
        }

        // ============================================================ применение

        /// <summary>
        /// Полное применение: настройки текста панели, цепочка запасных, запекание, отчёт.
        /// </summary>
        public static Report Apply(AppTextSettings s)
        {
            var report = new Report();
            if (s == null) { report.Error = "Нет TextSettings."; return report; }
            if (s.primaryFont == null) { report.Error = "Не задан основной шрифт."; return report; }

            var required = BuildRequiredSet(s, out report.FilesScanned, out report.OutsideSets, report.Locations);
            report.Required = required.Count;

            var chain = BuildChain(s);
            AssignPanelTextSettings(s, chain);

            foreach (var (font, set) in chain)
                report.Fonts.Add(Bake(font, set ?? required));

            FillCoverage(report, chain, required, Needed(s, report));

            AssetDatabase.SaveAssets();
            return report;
        }

        /// <summary>Отчёт без изменений: что уже лежит в атласах.</summary>
        public static Report Analyze(AppTextSettings s)
        {
            var report = new Report();
            if (s == null) { report.Error = "Нет TextSettings."; return report; }
            if (s.primaryFont == null) { report.Error = "Не задан основной шрифт."; return report; }

            var required = BuildRequiredSet(s, out report.FilesScanned, out report.OutsideSets, report.Locations);
            report.Required = required.Count;

            FillCoverage(report, BuildChain(s), required, Needed(s, report));
            return report;
        }

        /// <summary>Цепочка (шрифт, набор). Набор <c>null</c> — весь набор проекта.</summary>
        private static List<(FontAsset font, HashSet<uint> set)> BuildChain(AppTextSettings s)
        {
            var chain = new List<(FontAsset, HashSet<uint>)> { (s.primaryFont, null) };

            foreach (var fallback in s.fallbacks)
            {
                if (fallback?.font == null || fallback.font == s.primaryFont) continue;

                HashSet<uint> set = null;
                if (fallback.coverage == FontCoverage.OnlyListed)
                {
                    set = new HashSet<uint>();
                    AddText(set, fallback.characters ?? string.Empty);
                    set.Add(' ');
                }

                chain.Add((fallback.font, set));
            }

            return chain;
        }

        /// <summary>Символы, без которых в игре будет «?»: ASCII, найденное в исходниках и названное в настройках поимённо.</summary>
        private static HashSet<uint> Needed(AppTextSettings s, Report report)
        {
            var needed = new HashSet<uint>(report.Locations.Keys);
            if (s.basicLatin) AddRange(needed, 0x0020, 0x007E);
            if (!string.IsNullOrEmpty(s.extraCharacters)) AddText(needed, s.extraCharacters);
            foreach (var range in s.customRanges)
                if (range != null && TryParseHex(range.from, out var from) && TryParseHex(range.to, out var to)) AddRange(needed, Math.Min(from, to), Math.Max(from, to));

            // Исходники не читались — чем пользуется игра, неизвестно: наборы настроек остаются обязательными.
            // Основные буквы включённых наборов — тоже: ими говорят сервер и игроки, а в исходниках их может не быть.
            foreach (var code in BuildDeclaredSet(s))
                if (!s.scanSources || IsCoreLetter(code)) needed.Add(code);
            return needed;
        }

        /// <summary>ASCII и русский алфавит: их в шрифте ждут от включённого набора целиком, редкие знаки Latin-1 — нет.</summary>
        private static bool IsCoreLetter(uint code) => (code > 0x20 && code < 0x7F) || (code >= 0x0410 && code <= 0x044F) || code == 0x0401 || code == 0x0451;

        private static void FillCoverage(Report report, List<(FontAsset font, HashSet<uint> set)> chain, HashSet<uint> required, HashSet<uint> needed)
        {
            foreach (var code in required.OrderBy(c => c))
            {
                if (code == ' ' || code is 0xA0 or 0x2028 or 0x2029 || IsInvisible(code)) continue;   // рисуются без глифа

                var inPrimary = Has(chain[0].font, code);
                if (inPrimary) continue;

                var inFallback = false;
                for (var i = 1; i < chain.Count && !inFallback; i++)
                    inFallback = (chain[i].set == null || chain[i].set.Contains(code)) && Has(chain[i].font, code);

                if (inFallback) report.CoveredByFallback.Add(code);
                else if (needed.Contains(code)) report.Uncovered.Add(code);
                else report.MissingFromSets.Add(code);
            }
        }

        // Есть ли глиф в шрифте (в атласе или в исходном файле динамического шрифта).
        private static bool Has(FontAsset font, uint code)
            => font != null && font.TryGetGlyphIndex(code, out _);

        private static bool IsDynamic(FontAsset font)
            => font.atlasPopulationMode is AtlasPopulationMode.Dynamic or AtlasPopulationMode.DynamicOS;

        /// <summary>Запекает набор в атлас одного шрифта.</summary>
        public static FontResult Bake(FontAsset font, HashSet<uint> characters)
        {
            var result = new FontResult { FontName = font != null ? font.name : "—", Requested = characters.Count };
            if (font == null) { result.Error = "шрифт не задан"; return result; }

            if (!IsDynamic(font))
            {
                result.Error = "атлас не динамический — допечь в него нечего. Переключите режим на Dynamic.";
                return result;
            }

            // Весь набор разом: шрифт раскладывает глифы одной упаковкой, а не дырявит атлас по символу.
            font.TryAddCharacters(characters.ToArray(), out var missing, true);
            result.MissingInSource = missing?.Length ?? 0;

            DisableClearOnBuild(font);
            AttachNewAtlasTextures(font);
            EditorUtility.SetDirty(font);
            return result;
        }

        // Иначе сборка выкинет всё, что только что запекли. Публичного сеттера у флага нет.
        private static void DisableClearOnBuild(FontAsset font)
        {
            var so = new SerializedObject(font);
            var property = so.FindProperty("m_ClearDynamicDataOnBuild");
            if (property == null || !property.boolValue) return;

            property.boolValue = false;
            so.ApplyModifiedPropertiesWithoutUndo();
        }

        // Когда символы не влезли в один лист, шрифт создаёт новый, но в ассет его не кладёт.
        private static void AttachNewAtlasTextures(FontAsset font)
        {
            var path = AssetDatabase.GetAssetPath(font);
            if (string.IsNullOrEmpty(path) || font.atlasTextures == null) return;

            foreach (var texture in font.atlasTextures)
            {
                if (texture == null || !string.IsNullOrEmpty(AssetDatabase.GetAssetPath(texture))) continue;
                texture.name = font.name + " Atlas";
                AssetDatabase.AddObjectToAsset(texture, font);
            }
        }

        /// <summary>
        /// Настройки текста панели: основной шрифт, цепочка запасных, «?» на месте дыры.
        /// Прописываются в PanelSettings приложения.
        /// </summary>
        private static void AssignPanelTextSettings(AppTextSettings s, List<(FontAsset font, HashSet<uint> set)> chain)
        {
            var textSettings = AssetDatabase.LoadAssetAtPath<PanelTextSettings>(AppCorePaths.PanelTextSettingsPath);
            if (textSettings == null)
            {
                if (AppCoreAssets.IsUnreadable(AppCorePaths.PanelTextSettingsPath)) return;
                AppCoreAssets.EnsureFolder(Path.GetDirectoryName(AppCorePaths.PanelTextSettingsPath));
                textSettings = ScriptableObject.CreateInstance<PanelTextSettings>();
                AssetDatabase.CreateAsset(textSettings, AppCorePaths.PanelTextSettingsPath);
            }

            // Поля наследуются от TextSettings и публичных сеттеров не имеют.
            var so = new SerializedObject(textSettings);

            var defaultFont = so.FindProperty("m_DefaultFontAsset");
            if (defaultFont != null) defaultFont.objectReferenceValue = s.primaryFont;

            var list = so.FindProperty("m_FallbackFontAssets");
            if (list != null)
            {
                list.ClearArray();
                for (var i = 1; i < chain.Count; i++)
                {
                    list.InsertArrayElementAtIndex(list.arraySize);
                    list.GetArrayElementAtIndex(list.arraySize - 1).objectReferenceValue = chain[i].font;
                }
            }

            // Знак вопроса вместо пустоты: дыра в шрифте должна быть видна, а не тиха.
            var missing = so.FindProperty("m_MissingCharacterUnicode");
            if (missing != null) missing.intValue = 0x003F;

            so.ApplyModifiedPropertiesWithoutUndo();
            EditorUtility.SetDirty(textSettings);

            var panel = AssetDatabase.LoadAssetAtPath<PanelSettings>(AppCorePaths.PanelSettingsPath);
            if (panel != null && panel.textSettings != textSettings)
            {
                panel.textSettings = textSettings;
                EditorUtility.SetDirty(panel);
            }
        }

        // ============================================================ утилиты

        public static string Describe(Report report)
        {
            var sb = new StringBuilder();
            if (!string.IsNullOrEmpty(report.Error)) return report.Error;

            sb.Append($"Символов: {report.Required}");
            if (report.FilesScanned > 0) sb.Append($" · файлов: {report.FilesScanned} · вне наборов: {report.OutsideSets}");
            sb.AppendLine();

            foreach (var font in report.Fonts)
                sb.AppendLine(font.Error != null ? $"«{font.FontName}»: {font.Error}" : $"«{font.FontName}»: запрошено {font.Requested}, нет в файле шрифта {font.MissingInSource}");

            if (report.Uncovered.Count > 0)
            {
                sb.AppendLine($"Не покрыто ни одним шрифтом: {report.Uncovered.Count}");
                foreach (var code in report.Uncovered)
                    sb.AppendLine($"  U+{code:X4} {Printable(code)}" + (report.Locations.TryGetValue(code, out var at) ? $" · {at}" : ""));
            }

            if (report.MissingFromSets.Count > 0)
                sb.AppendLine($"Из наборов настроек нет в шрифтах, но в исходниках и не встречается: {report.MissingFromSets.Count} (сборку не останавливает; ввод игрока такие символы покажет как «?»)");

            return sb.ToString().TrimEnd();
        }

        /// <summary>Печатаем и код, и сам символ: по одному коду не всегда понятно, чего не хватает.</summary>
        public static string Printable(uint code)
        {
            if (code is >= 0xD800 and <= 0xDFFF || code > 0x10FFFF) return "?";
            return char.ConvertFromUtf32((int)code);
        }

        /// <summary>Добавляет символы строки с учётом суррогатных пар: эмодзи занимают два char.</summary>
        public static void AddText(HashSet<uint> target, string text, bool asciiToo = true)
        {
            for (var i = 0; i < text.Length; i++)
            {
                var high = text[i];

                // Одинокий суррогат — битый файл, а не символ: ConvertToUtf32 на нём бросает.
                if (char.IsHighSurrogate(high))
                {
                    if (i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
                    {
                        target.Add((uint)char.ConvertToUtf32(high, text[i + 1]));
                        i++;
                    }
                    continue;
                }

                if (char.IsLowSurrogate(high)) continue;
                if (!asciiToo && high < 0x80) continue;

                target.Add(high);
            }
        }

        private static void AddRange(HashSet<uint> target, uint from, uint to)
        {
            // верхняя граница Unicode: опечатка в настройке (FFFFFFFF) иначе крутила бы цикл без конца
            to = Math.Min(to, 0x10FFFFu);
            for (var code = from; code <= to; code++) target.Add(code);
        }

        public static bool TryParseHex(string value, out uint code)
        {
            code = 0;
            if (string.IsNullOrWhiteSpace(value)) return false;

            var text = value.Trim();
            if (text.StartsWith("U+", StringComparison.OrdinalIgnoreCase)) text = text.Substring(2);
            else if (text.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) text = text.Substring(2);

            return uint.TryParse(text, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out code);
        }
    }

    /// <summary>
    /// Проверка текста перед билдом: пересканировать исходники, допечь новые символы и
    /// остановить сборку, если символ не покрыт ни одним шрифтом.
    /// </summary>
    internal sealed class AppTextBuildCheck : IPreprocessBuildWithReport
    {
        public int callbackOrder => -900;

        public void OnPreprocessBuild(BuildReport report)
        {
            var settings = AppCoreAssets.FindTextSettings();
            if (settings == null || !settings.checkBeforeBuild || settings.primaryFont == null) return;

            // Обычное исключение Unity только пишет в лог, и сборка шла бы дальше, будто проверка пройдена.
            AppTextTools.Report result;
            try { result = AppTextTools.Apply(settings); }
            catch (Exception e) { throw new BuildFailedException("[AppCore] Текст: проверка символов не выполнена — " + e); }
            Debug.Log("[AppCore] Текст перед билдом:\n" + AppTextTools.Describe(result));

            if (!result.Ok)
                throw new BuildFailedException("[AppCore] Текст: есть символы вне всех шрифтов.\n" + AppTextTools.Describe(result));
        }
    }
}
