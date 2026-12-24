using System;
using System.Diagnostics;
using System.IO;
using System.Text;

namespace Exerussus.AppCore.Editor.Build
{
    /// <summary>
    /// keytool из JDK Unity: проверка ключа (keystore открывается паролем, алиас есть, пароль алиаса подходит —
    /// запрос сертификата требует закрытый ключ) и запуск keytool для создания. Ничего не меняет сам. Без состояния.
    /// </summary>
    internal static class AndroidSigningCheck
    {
        public static bool Run(AndroidSigning signing, out string message)
        {
            if (string.IsNullOrEmpty(signing.keystore) || !File.Exists(signing.keystore))
            {
                message = "Нет файла keystore: " + signing.keystore;
                return false;
            }

            if (string.IsNullOrEmpty(signing.alias) || string.IsNullOrEmpty(signing.keystorePass) || string.IsNullOrEmpty(signing.aliasPass))
            {
                message = "Заполнены не все поля: алиас и оба пароля";
                return false;
            }

            var keytool = Keytool();
            if (keytool == null)
            {
                message = "Не найден keytool: проверьте JDK в Preferences → External Tools";
                return false;
            }

            if (Exec(keytool, out var output, "-list", "-keystore", signing.keystore, "-storepass", signing.keystorePass, "-alias", signing.alias) != 0)
            {
                message = output.IndexOf("password", StringComparison.OrdinalIgnoreCase) >= 0
                    ? "Неверный пароль keystore"
                    : "Нет алиаса «" + signing.alias + "» в keystore";
                return false;
            }

            if (Exec(keytool, out _, "-certreq", "-keystore", signing.keystore, "-storepass", signing.keystorePass, "-alias", signing.alias, "-keypass", signing.aliasPass) != 0)
            {
                message = "Неверный пароль алиаса";
                return false;
            }

            message = $"Подпись в порядке: {Path.GetFileName(signing.keystore)} / {signing.alias}";
            return true;
        }

        /// <summary>keytool из JDK, которым Unity собирает Android; иначе из JAVA_HOME; нет — null.</summary>
        public static string Keytool()
        {
            var exe = Environment.OSVersion.Platform == PlatformID.Win32NT ? "keytool.exe" : "keytool";
            foreach (var root in new[] { UnityJdk(), Environment.GetEnvironmentVariable("JAVA_HOME") })
            {
                if (string.IsNullOrEmpty(root)) continue;
                var path = Path.Combine(root, "bin", exe);
                if (File.Exists(path)) return path;
            }

            return null;
        }

        // Модуль Android может быть не установлен — только через отражение.
        static string UnityJdk()
        {
            try
            {
                var type = Type.GetType("UnityEditor.Android.AndroidExternalToolsSettings, UnityEditor.Android.Extensions");
                return type?.GetProperty("jdkRootPath")?.GetValue(null) as string;
            }
            catch (Exception)
            {
                return null;
            }
        }

        // Правила командной строки Windows: косые перед кавычкой (и перед закрывающей) удваиваются.
        private static string Escape(string arg) =>
            System.Text.RegularExpressions.Regex.Replace(arg ?? "", @"(\\*)(""|$)", m => m.Groups[1].Value + m.Groups[1].Value + (m.Groups[2].Length > 0 ? "\\\"" : ""));

        /// <summary>Запуск keytool; вывод (stdout + stderr) — в output; ответ на английском, чтобы разбирать ошибки.</summary>
        public static int Exec(string file, out string output, params string[] args)
        {
            var line = new StringBuilder();
            foreach (var a in args) line.Append(line.Length == 0 ? "" : " ").Append('"').Append(Escape(a)).Append('"');
            var psi = new ProcessStartInfo(file, line.ToString())
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
            };
            psi.Environment["JAVA_TOOL_OPTIONS"] = "-Duser.language=en";
            using (var p = Process.Start(psi))
            {
                var err = p.StandardError.ReadToEndAsync();
                var outText = p.StandardOutput.ReadToEndAsync();
                if (!p.WaitForExit(30000))
                {
                    try
                    {
                        p.Kill();
                    }
                    catch (InvalidOperationException)
                    {
                    }

                    output = "keytool не ответил";
                    return -1;
                }

                output = (outText.Wait(5000) ? outText.Result : "") + (err.Wait(5000) ? err.Result : "");
                return p.ExitCode;
            }
        }
    }
}
