using System;
using System.IO;
using UnityEditor;
using UnityEngine.UIElements;

namespace Exerussus.AppCore.Editor.Build
{
    /// <summary>
    /// Пре-шаг Android: следующий versionCode (обновление поверх установленной сборки ставится только с номером
    /// больше) и ключ подписи из личных настроек этой машины. Номер пишется во все носители (ProjectSettings и
    /// профили с переопределением Player Settings) — его коммитят вместе со сборкой. На других платформах ничего не делает.
    /// </summary>
    [BuildStep("android-signing", "Android: номер сборки и подпись", BuildStage.Pre,
        Description = "Поднимает versionCode на 1 во всех носителях и подставляет keystore и пароли из UserSettings (путь к ключу и пароли в git не попадают: после сборки настройки подписи возвращаются). Ставьте первым в пайплайне Android-профиля.")]
    internal sealed class AndroidSigningStep : BuildStep<AndroidSigningStep.Settings>
    {
        [Serializable]
        internal sealed class Settings
        {
            public bool bumpVersionCode = true;
        }

        protected override void Execute(BuildStepContext ctx, Settings s)
        {
            if (ctx.Target != BuildTarget.Android)
            {
                ctx.Log("Android: не Android-сборка — пропуск");
                return;
            }

            var signing = AndroidSigning.Load(ctx.UserConfigPath(AndroidSigning.FileName));
            if (signing.Broken) throw new InvalidOperationException("Файл ключа подписи не читается: " + ctx.UserConfigPath(AndroidSigning.FileName));
            if (!signing.Complete) throw new InvalidOperationException("Нет ключа подписи: заполните шаг «Android: номер сборки и подпись» (keystore, алиас, пароли)");
            if (!File.Exists(signing.keystore)) throw new FileNotFoundException("Нет keystore: " + signing.keystore);

            if (s.bumpVersionCode)
            {
                // Общая логика носителей версии: ProjectSettings + профили с переопределением + активные настройки.
                var result = VersionBumper.IncrementAndroidCode();
                foreach (var w in result.Warnings) ctx.Log("Android: " + w);
            }

            // Подпись — после номера, чтобы не уйти на диск вместе с ним, и только на эту сборку: ProjectSettings
            // коммитят ради versionCode, а путь к keystore — этой машины.
            var useCustom = PlayerSettings.Android.useCustomKeystore;
            var keystore = PlayerSettings.Android.keystoreName;
            var alias = PlayerSettings.Android.keyaliasName;
            var keystorePass = PlayerSettings.Android.keystorePass;
            var aliasPass = PlayerSettings.Android.keyaliasPass;
            ctx.OnFinished(() =>
            {
                PlayerSettings.Android.keystoreName = keystore;
                PlayerSettings.Android.keyaliasName = alias;
                PlayerSettings.Android.keystorePass = keystorePass;
                PlayerSettings.Android.keyaliasPass = aliasPass;
                PlayerSettings.Android.useCustomKeystore = useCustom;
                VersionBumper.SaveActiveSettings();
            });

            PlayerSettings.Android.useCustomKeystore = true;
            PlayerSettings.Android.keystoreName = signing.keystore;
            PlayerSettings.Android.keyaliasName = signing.alias;
            PlayerSettings.Android.keystorePass = signing.keystorePass;
            PlayerSettings.Android.keyaliasPass = signing.aliasPass;

            ctx.Log($"Android: versionCode {PlayerSettings.Android.bundleVersionCode}, подпись {Path.GetFileName(signing.keystore)} / {signing.alias}");
        }

        protected override VisualElement BuildSettingsUI(Settings settings, Action changed, IBuildStepHost host)
        {
            var path = host.UserConfigPath(AndroidSigning.FileName);
            var signing = AndroidSigning.Load(path);
            if (string.IsNullOrEmpty(signing.keystore)) signing.keystore = PlayerSettings.Android.keystoreName ?? "";
            if (string.IsNullOrEmpty(signing.alias)) signing.alias = PlayerSettings.Android.keyaliasName ?? "";

            var root = new VisualElement();
            root.Add(host.Toggle("Поднимать versionCode", settings.bumpVersionCode, v =>
            {
                settings.bumpVersionCode = v;
                changed();
            }));
            root.Add(host.Section("Подпись (личное, UserSettings)"));
            var keystoreField = host.Field(signing.keystore, v => Save(signing, path, host, () => signing.keystore = v.Trim()));
            keystoreField.style.flexGrow = 1;
            var keystoreRow = new VisualElement();
            keystoreRow.style.flexDirection = FlexDirection.Row;
            keystoreRow.style.flexGrow = 1;
            keystoreRow.Add(keystoreField);
            keystoreRow.Add(host.Button("Выбрать", () =>
            {
                var dir = string.IsNullOrEmpty(signing.keystore) ? "" : Path.GetDirectoryName(signing.keystore);
                var picked = EditorUtility.OpenFilePanel("Файл keystore", dir, "keystore,jks");
                if (string.IsNullOrEmpty(picked)) return;
                keystoreField.SetValueWithoutNotify(picked);
                Save(signing, path, host, () => signing.keystore = picked);
            }));
            root.Add(host.Labeled("Путь к keystore", keystoreRow));
            var aliasField = host.Field(signing.alias, v => Save(signing, path, host, () => signing.alias = v.Trim()));
            var storePassField = host.Field(signing.keystorePass, v => Save(signing, path, host, () => signing.keystorePass = v), password: true);
            var aliasPassField = host.Field(signing.aliasPass, v => Save(signing, path, host, () => signing.aliasPass = v), password: true);
            root.Add(host.Labeled("Алиас", aliasField));
            root.Add(host.Labeled("Пароль keystore", storePassField));
            root.Add(host.Labeled("Пароль алиаса", aliasPassField));

            var buttons = new VisualElement();
            buttons.style.flexDirection = FlexDirection.Row;
            root.Add(buttons);
            buttons.Add(host.Button("Создать", () =>
            {
                var folder = string.IsNullOrEmpty(signing.keystore) ? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) : Path.GetDirectoryName(signing.keystore);
                KeystoreCreateWindow.Open(folder, created =>
                {
                    keystoreField.SetValueWithoutNotify(created.keystore);
                    aliasField.SetValueWithoutNotify(created.alias);
                    storePassField.SetValueWithoutNotify(created.keystorePass);
                    aliasPassField.SetValueWithoutNotify(created.aliasPass);
                    Save(signing, path, host, () =>
                    {
                        signing.keystore = created.keystore;
                        signing.alias = created.alias;
                        signing.keystorePass = created.keystorePass;
                        signing.aliasPass = created.aliasPass;
                    });
                    host.SetStatus("Keystore создан и подставлен: " + created.keystore, BuildStepStatus.Ok);
                });
            }));
            buttons.Add(host.Button("Проверить", () =>
            {
                // Перечитать: поля могли сохраниться после построения этого UI.
                var ok = AndroidSigningCheck.Run(AndroidSigning.Load(path), out var message);
                if (ok) message += $", следующий versionCode {PlayerSettings.Android.bundleVersionCode + 1}";
                host.SetStatus(message, ok ? BuildStepStatus.Ok : BuildStepStatus.Error);
            }));
            return root;
        }

        static void Save(AndroidSigning signing, string path, IBuildStepHost host, Action apply)
        {
            apply();
            try
            {
                signing.Save(path);
            }
            catch (Exception ex)
            {
                host.SetStatus("Подпись не сохранена: " + ex.Message, BuildStepStatus.Error);
                return;
            }

            host.SetStatus(signing.Complete ? "Подпись сохранена" : "Подпись сохранена, заполнены не все поля", signing.Complete ? BuildStepStatus.Ok : BuildStepStatus.Warning);
        }
    }
}
