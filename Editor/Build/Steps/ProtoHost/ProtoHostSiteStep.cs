using System;
using System.Diagnostics;
using System.IO;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace Exerussus.AppCore.Editor.Build
{
    /// <summary>
    /// Пост-шаг WebGL: папка сборки → сайт proto-host через утилиту ph (ph -s сервер site publish сайт папка).
    /// Уходят только изменившиеся файлы, выпуск на сервере меняется разом, прежний возвращает ph site rollback.
    /// Вход на сервер знает только ph: ключей в настройках нет. На других платформах ничего не делает.
    /// </summary>
    [BuildStep("proto-host-site", "Публикация на proto-host", BuildStage.Post,
        Description = "Публикует WebGL-сборку сайтом proto-host через ph. Ставьте после version.json.")]
    internal sealed class ProtoHostSiteStep : BuildStep<ProtoHostSiteStep.Settings>
    {
        [Serializable]
        internal sealed class Settings
        {
            // профиль ph (ph profiles); задаётся явно: текущий профиль меняет ph use, и сборка ушла бы на чужой сервер
            public string server = "";
            public string site = "";
            public bool openBrowser = true;
            public int timeoutMinutes = 30;
        }

        protected override void Execute(BuildStepContext ctx, Settings s)
        {
            if (ctx.Target != BuildTarget.WebGL)
            {
                ctx.Log("proto-host: не WebGL-сборка — пропуск");
                return;
            }

            var server = (s.server ?? "").Trim();
            var site = (s.site ?? "").Trim();
            if (!ProtoHostCli.IsServer(server)) throw new InvalidOperationException("proto-host: не задан сервер ph (список — ph profiles)");
            if (!ProtoHostCli.IsSite(site)) throw new InvalidOperationException("proto-host: id сайта — латиница в нижнем регистре, цифры и дефис, до 32 символов");
            var dir = ctx.OutputDirectory;
            if (string.IsNullOrEmpty(dir) || !File.Exists(Path.Combine(dir, "index.html")))
                throw new FileNotFoundException("proto-host: в папке сборки нет index.html: " + dir);
            var ph = ProtoHostCli.Find() ?? throw new FileNotFoundException("proto-host: не найден ph (положите его в папку из PATH)");

            ctx.Log($"proto-host: публикация {site} на {server}");
            var answer = Publish(ph, server, site, dir, Math.Max(1, s.timeoutMinutes));
            ctx.Log($"proto-host: выпуск {answer.site.release}, файлов {answer.files}, отправлено {answer.sentFiles} ({Megabytes(answer.sentBytes)} из {Megabytes(answer.bytes)} МБ)");

            var url = answer.site.domainUrls.Length > 0 ? answer.site.domainUrls[0] : null;
            if (url == null)
            {
                // без домена сайт не открывается вовсе: молчать об этом нельзя
                var warning = $"proto-host: у сайта нет домена — ph -s {server} site domain {site} <домен>";
                ctx.Log(warning);
                UnityEngine.Debug.LogWarning("[Build] " + warning);
                return;
            }

            ctx.Log("proto-host: " + url);
            if (s.openBrowser && !Application.isBatchMode) Application.OpenURL(url);
        }

        static ProtoHostCli.PublishAnswer Publish(string ph, string server, string site, string dir, int minutes)
        {
            var clock = Stopwatch.StartNew();
            using var call = ProtoHostCli.Start(ph, "-s", server, "--json", "--yes", "site", "publish", site, dir);
            try
            {
                while (!call.WaitForExit(200))
                {
                    // прерванная отправка выпуск не меняет: сайт переключается последним запросом ph
                    if (clock.Elapsed.TotalMinutes > minutes)
                    {
                        call.Kill();
                        throw new TimeoutException($"proto-host: публикация не уложилась в {minutes} мин");
                    }

                    if (Application.isBatchMode) continue;
                    if (!EditorUtility.DisplayCancelableProgressBar("proto-host", $"Публикация {site}: {clock.Elapsed:m\\:ss}", 0.5f)) continue;
                    call.Kill();
                    throw new OperationCanceledException("proto-host: публикация прервана вручную");
                }
            }
            finally
            {
                if (!Application.isBatchMode) EditorUtility.ClearProgressBar();
            }

            var output = call.Finish(out var code);
            if (code != 0) throw new InvalidOperationException("proto-host: " + ProtoHostCli.ErrorText(output, code));
            return ProtoHostCli.ParsePublish(output) ?? throw new InvalidOperationException("proto-host: непонятный ответ ph: " + output);
        }

        static string Megabytes(long bytes) => (bytes / 1048576f).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture);

        protected override VisualElement BuildSettingsUI(Settings s, Action changed, IBuildStepHost host)
        {
            var root = new VisualElement();
            root.Add(host.Labeled("Сервер", host.Field(s.server, v => { s.server = v.Trim(); changed(); })));
            root.Add(host.Labeled("Сайт", host.Field(s.site, v => { s.site = v.Trim(); changed(); })));
            root.Add(host.Labeled("Таймаут, мин", host.Field(s.timeoutMinutes.ToString(), v =>
            {
                if (!int.TryParse(v, out var n) || n <= 0) return;
                s.timeoutMinutes = n;
                changed();
            })));
            root.Add(host.Toggle("Открыть сайт в браузере", s.openBrowser, v => { s.openBrowser = v; changed(); }));
            return root;
        }
    }
}
