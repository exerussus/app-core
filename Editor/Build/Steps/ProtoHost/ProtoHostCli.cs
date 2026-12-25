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

        /// <summary>
        /// Путь к ph: личный (<paramref name="personal"/> — файл или папка), PATH, затем обычные места — PATH редактора короче,
        /// чем у терминала: на Windows он мог остаться старым, на macOS из Hub и Finder в нём нет ни Homebrew, ни ~/.local/bin.
        /// Нет — null.
        /// </summary>
        public static string Find(string personal = null)
        {
            var windows = Path.DirectorySeparatorChar == '\\';
            var exe = windows ? "ph.exe" : "ph";
            personal = personal?.Trim().Trim('"');
            if (!string.IsNullOrEmpty(personal))
            {
                if (Directory.Exists(personal)) personal = Path.Combine(personal, exe);
                return File.Exists(personal) ? personal : null;
            }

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

            if (!windows)
            {
                var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                foreach (var dir in new[] { "/usr/local/bin", "/opt/homebrew/bin", Path.Combine(home, ".local", "bin"), Path.Combine(home, ".cargo", "bin"), Path.Combine(home, "bin") })
                {
                    var path = Path.Combine(dir, exe);
                    if (File.Exists(path)) return path;
                }

                return null;
            }

            var apps = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "WindowsApps", exe);
            return File.Exists(apps) ? apps : null;
        }

        public static Call Start(string ph, params string[] args)
        {
            return new Call(new ProcessStartInfo(ph, CommandLine.Join(args))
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
            readonly Drain _output;
            readonly Drain _errors;

            public Call(ProcessStartInfo info)
            {
                _process = Process.Start(info) ?? throw new InvalidOperationException("ph не запустился");
                _output = new Drain(_process.StandardOutput);
                _errors = new Drain(_process.StandardError);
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
                // Вывод может держать дочерний ssh: ждём недолго, каждый поток отдельно, и отдаём прочитанное — ответ
                // самого ph к этому времени уже в нём.
                var output = _output.Text(3000);
                return output.Trim().Length > 0 ? output : _errors.Text(2000);
            }

            public void Dispose() => _process.Dispose();
        }

        /// <summary>Читает поток по мере поступления: прочитанное доступно и тогда, когда конец потока так и не пришёл.</summary>
        sealed class Drain
        {
            readonly StringBuilder _text = new StringBuilder();
            readonly Task _task;

            public Drain(StreamReader reader) => _task = Task.Run(() => Read(reader));

            void Read(StreamReader reader)
            {
                var buffer = new char[4096];
                try
                {
                    int n;
                    while ((n = reader.Read(buffer, 0, buffer.Length)) > 0)
                        lock (_text) _text.Append(buffer, 0, n);
                }
                catch (Exception ex) when (ex is IOException || ex is ObjectDisposedException)
                {
                    // процесс освобождён раньше, чем поток закрыл его потомок
                }
            }

            public string Text(int milliseconds)
            {
                _task.Wait(milliseconds);
                lock (_text) return _text.ToString();
            }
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

        public static string Quote(string arg) => CommandLine.Quote(arg);
    }
}
