using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using UnityEngine;

namespace Exerussus.AppCore.Editor.Build
{
    /// <summary>Утилита ph (proto-host): поиск, запуск, разбор ответа --json. Без состояния.</summary>
    internal static class ProtoHostCli
    {
        [Serializable]
        internal sealed class PublishAnswer
        {
            public SiteStatus site = new SiteStatus();
            public int files;
            public long bytes;
            public int sentFiles;
            public long sentBytes;
        }

        [Serializable]
        internal sealed class SiteStatus
        {
            public string id = "";
            public int release;
            public string[] domainUrls = Array.Empty<string>();
        }

        [Serializable]
        sealed class ErrorBody
        {
            public string error = "";
        }

        public static bool IsServer(string name) => name != null && Regex.IsMatch(name, "^[A-Za-z0-9][A-Za-z0-9_.-]{0,63}$");

        public static bool IsSite(string id) => id != null && Regex.IsMatch(id, "^[a-z0-9][a-z0-9-]{0,31}$");

        /// <summary>Путь к ph: PATH, на Windows ещё %LOCALAPPDATA%\Microsoft\WindowsApps (редактор мог стартовать со старым PATH); нет — null.</summary>
        public static string Find()
        {
            var windows = Path.DirectorySeparatorChar == '\\';
            var exe = windows ? "ph.exe" : "ph";
            foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator))
            {
                try
                {
                    var path = Path.Combine(dir.Trim().Trim('"'), exe);
                    if (dir.Trim().Length > 0 && File.Exists(path)) return path;
                }
                catch (ArgumentException)
                {
                    // мусор в PATH
                }
            }

            if (!windows) return null;
            var apps = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "WindowsApps", exe);
            return File.Exists(apps) ? apps : null;
        }

        public static Call Start(string ph, params string[] args)
        {
            var line = new StringBuilder();
            foreach (var arg in args) line.Append(line.Length == 0 ? "" : " ").Append(Quote(arg));
            return new Call(new ProcessStartInfo(ph, line.ToString())
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
            });
        }

        /// <summary>Идущий ph. Вывод читается в фоне: полный буфер не должен остановить процесс.</summary>
        internal sealed class Call : IDisposable
        {
            readonly Process _process;
            readonly Task<string> _output;
            readonly Task<string> _errors;

            public Call(ProcessStartInfo info)
            {
                _process = Process.Start(info) ?? throw new InvalidOperationException("ph не запустился");
                _output = _process.StandardOutput.ReadToEndAsync();
                _errors = _process.StandardError.ReadToEndAsync();
            }

            public bool WaitForExit(int milliseconds) => _process.WaitForExit(milliseconds);

            public void Kill()
            {
                try { _process.Kill(); }
                catch (InvalidOperationException) { /* успел завершиться */ }
            }

            /// <summary>Ответ завершившегося ph; пусто в выводе — текст ошибок.</summary>
            public string Finish(out int code)
            {
                code = _process.ExitCode;
                // вывод может держать дочерний ssh: без срока его не ждём
                if (!Task.WaitAll(new Task[] { _output, _errors }, 5000)) return "";
                return _output.Result.Trim().Length > 0 ? _output.Result : _errors.Result;
            }

            public void Dispose() => _process.Dispose();
        }

        public static PublishAnswer ParsePublish(string json)
        {
            var answer = Parse<PublishAnswer>(json);
            if (answer?.site == null || answer.site.release <= 0) return null;
            answer.site.domainUrls ??= Array.Empty<string>();
            return answer;
        }

        public static string ErrorText(string output, int code)
        {
            var error = Parse<ErrorBody>(output)?.error;
            if (!string.IsNullOrEmpty(error)) return error;
            var text = (output ?? "").Trim();
            return text.Length == 0 ? "ph: код " + code : text.Length > 500 ? text.Substring(0, 500) + "…" : text;
        }

        static T Parse<T>(string json) where T : class
        {
            var start = (json ?? "").IndexOf('{');
            if (start < 0) return null;
            try { return JsonUtility.FromJson<T>(json.Substring(start)); }
            catch (ArgumentException) { return null; }
        }

        /// <summary>Аргумент командной строки по правилам Windows: обратные косые перед кавычкой удваиваются.</summary>
        public static string Quote(string arg)
        {
            if (arg.Length > 0 && arg.IndexOfAny(new[] { ' ', '\t', '"' }) < 0) return arg;
            var sb = new StringBuilder("\"");
            var slashes = 0;
            foreach (var ch in arg)
            {
                if (ch == '\\')
                {
                    slashes++;
                    continue;
                }

                sb.Append('\\', ch == '"' ? slashes * 2 + 1 : slashes).Append(ch);
                slashes = 0;
            }

            return sb.Append('\\', slashes * 2).Append('"').ToString();
        }
    }
}
