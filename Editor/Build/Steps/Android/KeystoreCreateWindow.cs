using System;
using System.IO;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace Exerussus.AppCore.Editor.Build
{
    /// <summary>
    /// Окно создания keystore (keytool -genkeypair, PKCS12, RSA 2048): папка, имя файла, алиас, пароль, срок, владелец.
    /// У PKCS12 пароль ключа равен паролю хранилища — поэтому один пароль. Готовый ключ отдаётся в onCreated.
    /// Существующий файл не перезаписывается.
    /// </summary>
    internal sealed class KeystoreCreateWindow : EditorWindow
    {
        Action<AndroidSigning> _onCreated;

        TextField _folder;
        TextField _file;
        TextField _alias;
        TextField _password;
        TextField _repeat;
        IntegerField _years;
        TextField _owner;
        Label _status;

        public static void Open(string folder, Action<AndroidSigning> onCreated)
        {
            var window = CreateInstance<KeystoreCreateWindow>();
            window.titleContent = new GUIContent("Новый keystore");
            window._onCreated = onCreated;
            window.minSize = window.maxSize = new Vector2(460, 300);
            window.Build(folder);
            window.ShowUtility();
        }

        void OnEnable()
        {
            // После перезагрузки домена колбэк и поля потеряны — пустое окно закрываем.
            if (_onCreated == null) EditorApplication.delayCall += () => { if (this != null && _onCreated == null) Close(); };
        }

        void Build(string folder)
        {
            var root = rootVisualElement;
            root.style.paddingLeft = root.style.paddingRight = 12;
            root.style.paddingTop = root.style.paddingBottom = 10;

            _folder = new TextField("Папка") { value = folder ?? "" };
            _folder.style.flexGrow = 1;
            var folderRow = new VisualElement();
            folderRow.style.flexDirection = FlexDirection.Row;
            folderRow.Add(_folder);
            folderRow.Add(new Button(() =>
            {
                var picked = EditorUtility.OpenFolderPanel("Папка для keystore", _folder.value, "");
                if (!string.IsNullOrEmpty(picked)) _folder.value = picked;
            }) { text = "Выбрать" });
            root.Add(folderRow);

            var name = DefaultName();
            _file = new TextField("Имя файла") { value = name + ".keystore" };
            _alias = new TextField("Алиас") { value = name };
            _password = new TextField("Пароль") { isPasswordField = true };
            _repeat = new TextField("Повтор пароля") { isPasswordField = true };
            _years = new IntegerField("Срок, лет") { value = 50 };
            _owner = new TextField("Владелец") { value = string.IsNullOrEmpty(PlayerSettings.companyName) ? "" : PlayerSettings.companyName };
            root.Add(_file);
            root.Add(_alias);
            root.Add(_password);
            root.Add(_repeat);
            root.Add(_years);
            root.Add(_owner);

            _status = new Label();
            _status.style.whiteSpace = WhiteSpace.Normal;
            _status.style.marginTop = 6;
            _status.style.color = new Color(0.95f, 0.45f, 0.4f);
            root.Add(_status);

            var buttons = new VisualElement();
            buttons.style.flexDirection = FlexDirection.Row;
            buttons.style.justifyContent = Justify.FlexEnd;
            buttons.style.marginTop = 8;
            buttons.Add(new Button(Close) { text = "Отмена" });
            buttons.Add(new Button(Create) { text = "Создать" });
            root.Add(buttons);
        }

        void Create()
        {
            var folder = (_folder.value ?? "").Trim();
            var file = (_file.value ?? "").Trim();
            var alias = (_alias.value ?? "").Trim();
            var password = _password.value ?? "";
            var owner = (_owner.value ?? "").Trim();

            if (folder.Length == 0 || !Directory.Exists(folder))
            {
                Fail("Нет такой папки");
                return;
            }

            if (file.Length == 0 || file.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            {
                Fail("Неверное имя файла");
                return;
            }

            if (alias.Length == 0)
            {
                Fail("Пустой алиас");
                return;
            }

            if (password.Length < 6)
            {
                Fail("Пароль короче 6 символов");
                return;
            }

            if (password != _repeat.value)
            {
                Fail("Пароли не совпадают");
                return;
            }

            if (_years.value < 1 || _years.value > 100)
            {
                Fail("Срок от 1 до 100 лет");
                return;
            }

            var path = Path.Combine(folder, file).Replace('\\', '/');
            if (File.Exists(path))
            {
                Fail("Файл уже есть: " + path);
                return;
            }

            var keytool = AndroidSigningCheck.Keytool();
            if (keytool == null)
            {
                Fail("Не найден keytool: проверьте JDK в Preferences → External Tools");
                return;
            }

            // Запятые и знаки равенства в имени ломают dname.
            var cn = (owner.Length > 0 ? owner : alias).Replace(",", " ").Replace("=", " ");
            var code = AndroidSigningCheck.Exec(keytool, password, password, out var output,
                "-genkeypair", "-keystore", path, "-storetype", "PKCS12", AndroidSigningCheck.StorePass, AndroidSigningCheck.StorePassEnv, AndroidSigningCheck.KeyPass, AndroidSigningCheck.KeyPassEnv,
                "-alias", alias, "-keyalg", "RSA", "-keysize", "2048", "-validity", (_years.value * 365).ToString(),
                "-dname", "CN=" + cn + ", O=" + cn);
            if (code != 0 || !File.Exists(path))
            {
                Fail("keytool: " + FirstLine(output));
                return;
            }

            var signing = new AndroidSigning { keystore = path, alias = alias, keystorePass = password, aliasPass = password };
            _onCreated?.Invoke(signing);
            Close();
        }

        void Fail(string text) => _status.text = text;

        // Имя по продукту: «My Game» → «my_game».
        static string DefaultName()
        {
            var sb = new System.Text.StringBuilder();
            foreach (var c in (PlayerSettings.productName ?? "").ToLowerInvariant())
            {
                if (char.IsLetterOrDigit(c) && c < 128) sb.Append(c);
                else if (sb.Length > 0 && sb[sb.Length - 1] != '_') sb.Append('_');
            }

            var name = sb.ToString().Trim('_');
            return name.Length > 0 ? name : "release";
        }

        static string FirstLine(string text)
        {
            text = (text ?? "").Trim();
            var end = text.IndexOf('\n');
            return end >= 0 ? text.Substring(0, end).Trim() : text;
        }
    }
}
