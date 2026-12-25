using System;
using System.Collections.Generic;
using System.Text;
using UnityEngine.UIElements;

namespace Exerussus.AppCore.Deck
{
    /// <summary>
    /// Форма аргументов кнопки. Поля строятся по той же сигнатуре команды, что и автоподстановка:
    /// числа и строки — поле ввода, bool — переключатель, варианты — выпадающий список, источник
    /// подсказок — поле с меню значений, цель — текущий выбор. Итог — обычная строка команды.
    /// </summary>
    /// <remarks>
    /// Строится при открытии (действие пользователя, не горячий путь). Последние введённые значения
    /// запоминаются на команду — повторный вызов с теми же аргументами в один клик.
    /// </remarks>
    internal sealed class ActionForm : VisualElement
    {
        private sealed class Binding
        {
            public ArgSpec Arg;
            public TextField Text;
            public Toggle Toggle;
            public DropdownField Choice;
            public Label TargetLabel;
        }

        private readonly ActionsTab _owner;
        private readonly Label _title;
        private readonly Label _signature;
        private readonly ScrollView _fields;
        private readonly List<Binding> _bindings = new List<Binding>();
        private readonly Dictionary<string, string[]> _lastValues = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase);
        private readonly List<string> _collect = new List<string>();

        private CommandSpec _spec;
        private string _id;
        private object _shownTarget;
        private bool _targetDirty;

        public ActionForm(ActionsTab owner)
        {
            _owner = owner;

            AddToClassList("appdeck-form");
            style.position = Position.Absolute;
            style.display = DisplayStyle.None;

            var header = new VisualElement();
            header.AddToClassList("appdeck-form__header");
            Add(header);

            _title = new Label { enableRichText = false };
            _title.AddToClassList("appdeck-form__title");
            header.Add(_title);

            var close = new Button(Hide) { text = "✕" };
            close.AddToClassList("appdeck__icon-button");
            header.Add(close);

            _signature = new Label { enableRichText = false };
            _signature.AddToClassList("appdeck-form__signature");
            Add(_signature);

            _fields = new ScrollView(ScrollViewMode.Vertical);
            _fields.AddToClassList("appdeck-form__fields");
            Add(_fields);

            var footer = new VisualElement();
            footer.AddToClassList("appdeck-form__footer");
            Add(footer);

            var run = new Button(Run) { text = "Выполнить" };
            run.AddToClassList("appdeck-form__run");
            footer.Add(run);

            RegisterCallback<KeyDownEvent>(OnKeyDown, TrickleDown.TrickleDown);
            RegisterCallback<KeyUpEvent>(OnKeyUp, TrickleDown.TrickleDown);
            // Фокус ушёл из формы: отпускание придёт уже не сюда. Внутри формы движок двигает его и сам, посреди удержания.
            RegisterCallback<FocusOutEvent>(e =>
            {
                if (!(e.relatedTarget is VisualElement to) || !Contains(to)) _enterHeld = false;
            });
            RegisterCallback<NavigationSubmitEvent>(OnSubmit, TrickleDown.TrickleDown);
        }

        public bool IsShown => style.display == DisplayStyle.Flex;

        public bool IsTyping
        {
            get
            {
                if (!IsShown) return false;
                Focusable focused = focusController?.focusedElement;
                return focused is VisualElement element && Contains(element);
            }
        }

        public void Show(CommandSpec spec, string id, string title)
        {
            _spec = spec;
            _id = id;
            _enterHeld = false;
            _title.text = title;
            _signature.text = string.IsNullOrEmpty(spec.Summary) ? spec.Signature : spec.Signature + "\n" + spec.Summary;

            _fields.Clear();
            _bindings.Clear();
            _lastValues.TryGetValue(spec.Name, out string[] last);

            for (var i = 0; i < spec.Args.Length; i++)
            {
                string remembered = last != null && i < last.Length ? last[i] : null;
                _fields.Add(BuildField(spec.Args[i], remembered));
            }

            style.display = DisplayStyle.Flex;
            _shownTarget = null;
            _targetDirty = true;
            Tick();

            // фокус на первое текстовое поле — можно сразу печатать
            for (var i = 0; i < _bindings.Count; i++)
            {
                if (_bindings[i].Text == null) continue;
                _bindings[i].Text.Focus();
                break;
            }
        }

        public void Hide() => style.display = DisplayStyle.None;

        /// <summary>Подпись цели меняется вместе с выбором в мире.</summary>
        public void Tick()
        {
            if (!IsShown) return;

            DeckTarget target = AppDeck.Target;
            if (!_targetDirty && ReferenceEquals(target.Value, _shownTarget)) return;
            _targetDirty = false;
            _shownTarget = target.Value;

            for (var i = 0; i < _bindings.Count; i++)
            {
                if (_bindings[i].TargetLabel == null) continue;
                _bindings[i].TargetLabel.text = target.IsValid ? "◎ " + target.Label : "цель не выбрана";
            }
        }

        private VisualElement BuildField(ArgSpec arg, string remembered)
        {
            var binding = new Binding { Arg = arg };
            _bindings.Add(binding);

            var row = new VisualElement();
            row.AddToClassList("appdeck-form__row");

            var label = new Label(arg.Optional ? arg.Name : arg.Name + " *") { tooltip = arg.Description };
            label.AddToClassList("appdeck-form__label");
            row.Add(label);

            string initial = remembered ?? arg.DefaultText ?? string.Empty;

            switch (arg.Kind)
            {
                // Необязательный без умолчания: «не задан» — третье значение (команда может, например, переключать).
                case ArgKind.Bool when arg.Optional && arg.DefaultText == null:
                    int state = CommandRegistry.TryParseBool(initial.AsSpan(), out bool set) ? (set ? 1 : 2) : 0;
                    binding.Choice = new DropdownField(new List<string> { string.Empty, "true", "false" }, state);
                    binding.Choice.AddToClassList("appdeck-form__choice");
                    row.Add(binding.Choice);
                    break;

                case ArgKind.Bool:
                    bool on = CommandRegistry.TryParseBool(initial.AsSpan(), out bool parsed) && parsed;
                    binding.Toggle = new Toggle { value = on };
                    binding.Toggle.AddToClassList("appdeck-form__toggle");
                    row.Add(binding.Toggle);
                    break;

                case ArgKind.Choice:
                    var choices = new List<string>(arg.Choices);
                    if (arg.Optional) choices.Insert(0, string.Empty);
                    int index = Math.Max(0, choices.FindIndex(c => string.Equals(c, initial, StringComparison.OrdinalIgnoreCase)));
                    binding.Choice = new DropdownField(choices, index);
                    binding.Choice.AddToClassList("appdeck-form__choice");
                    row.Add(binding.Choice);
                    break;

                case ArgKind.Target:
                {
                    // слово цели вписывают руками (all, me, имя, #номер) или берут из подсказок; пусто — выбранная цель
                    binding.Text = new TextField { value = initial };
                    binding.Text.AddToClassList("appdeck-form__text");
                    binding.Text.style.flexGrow = 1;
                    row.Add(binding.Text);

                    TextField field = binding.Text;
                    var useTarget = new Button(() => field.value = "$") { text = "◎", tooltip = "Выбранная цель ($)" };
                    useTarget.AddToClassList("appdeck__icon-button");
                    row.Add(useTarget);

                    if (arg.Source != null)
                    {
                        Button pick = null;
                        pick = new Button(() => OpenSourceMenu(arg.Source, field, pick)) { text = "▾", tooltip = "Значения" };
                        pick.AddToClassList("appdeck__icon-button");
                        row.Add(pick);
                    }

                    binding.TargetLabel = new Label { enableRichText = false };
                    binding.TargetLabel.AddToClassList("appdeck-form__target");
                    row.Add(binding.TargetLabel);
                    break;
                }

                default:
                    binding.Text = new TextField { value = initial };
                    binding.Text.AddToClassList("appdeck-form__text");
                    binding.Text.style.flexGrow = 1;
                    row.Add(binding.Text);

                    if (arg.Source != null)
                    {
                        TextField field = binding.Text;
                        Button pick = null;
                        pick = new Button(() => OpenSourceMenu(arg.Source, field, pick)) { text = "▾", tooltip = "Значения" };
                        pick.AddToClassList("appdeck__icon-button");
                        row.Add(pick);
                    }

                    break;
            }

            if (!string.IsNullOrEmpty(arg.Description))
            {
                var about = new Label(arg.Description) { enableRichText = false };
                about.AddToClassList("appdeck-form__about");
                var wrap = new VisualElement();
                wrap.Add(row);
                wrap.Add(about);
                return wrap;
            }

            return row;
        }

        private void OpenSourceMenu(string source, TextField field, VisualElement anchor)
        {
            string prefix = field.value ?? string.Empty;
            AppDeck.Suggestions.Collect(source, prefix.AsSpan(), _collect, 40);
            if (_collect.Count == 0 && prefix.Length > 0) AppDeck.Suggestions.Collect(source, ReadOnlySpan<char>.Empty, _collect, 40);

            var menu = new GenericDropdownMenu();
            if (_collect.Count == 0) menu.AddDisabledItem("Нет значений", false);

            for (var i = 0; i < _collect.Count; i++)
            {
                string value = _collect[i];
                menu.AddItem(value, string.Equals(value, field.value, StringComparison.OrdinalIgnoreCase), () => field.value = value);
            }

            _collect.Clear();
            menu.DropDown(anchor.worldBound, anchor, DropdownMenuSizeMode.Auto);
        }

        private void OnKeyDown(KeyDownEvent evt)
        {
            if (!InTextField(evt.target as VisualElement)) return;

            // Парное «символьное» событие той же клавиши: поле приняло бы его за конец ввода.
            if (evt.character == '\n' || evt.character == '\r')
            {
                evt.StopImmediatePropagation();
                if (!IsEnter(evt.keyCode)) return;
            }

            if (!IsEnter(evt.keyCode)) return;

            evt.StopImmediatePropagation();
            if (_enterHeld) return;   // автоповтор удерживаемой клавиши
            _enterHeld = true;
            Run();
        }

        private bool _enterHeld;

        private void OnKeyUp(KeyUpEvent evt)
        {
            if (IsEnter(evt.keyCode)) _enterHeld = false;
        }

        // Enter из поля уже выполнил команду; у кнопок («Выполнить», «✕», «◎») — их собственное нажатие.
        private void OnSubmit(NavigationSubmitEvent evt)
        {
            if (InTextField(evt.target as VisualElement)) evt.StopImmediatePropagation();
        }

        private static bool IsEnter(UnityEngine.KeyCode key) => key == UnityEngine.KeyCode.Return || key == UnityEngine.KeyCode.KeypadEnter;

        private static bool InTextField(VisualElement element)
        {
            for (var e = element; e != null; e = e.hierarchy.parent)
                if (e is TextField) return true;
            return false;
        }

        private void Run()
        {
            if (_spec == null) return;

            // позиционные аргументы: хвост пустых отбрасываем, пустые в середине — умолчание или пропуск
            var values = new string[_bindings.Count];
            var typed = new string[_bindings.Count];   // запоминается введённое, а не подставленная цель
            int last = -1;

            for (var i = 0; i < _bindings.Count; i++)
            {
                values[i] = ValueOf(_bindings[i]);
                typed[i] = _bindings[i].TargetLabel != null ? _bindings[i].Text?.value?.Trim() : values[i];
                if (!string.IsNullOrEmpty(values[i])) last = i;
            }

            var sb = new StringBuilder(_spec.Name);
            var gap = false;
            for (var i = 0; i <= last; i++)
            {
                ArgSpec arg = _bindings[i].Arg;
                string value = values[i];
                if (string.IsNullOrEmpty(value)) value = arg.DefaultText;

                // Пустое необязательное поле не отправляется, а всё, что за ним, — по имени: «""» не число и не вариант.
                if (string.IsNullOrEmpty(value))
                {
                    gap = true;
                    continue;
                }

                sb.Append(' ');
                if (gap) sb.Append(arg.Name).Append('=').Append(CommandLine.Quote(value));
                else if (LooksNamed(value)) sb.Append(CommandLine.ForceQuote(value));
                else sb.Append(arg.Kind == ArgKind.Rest ? RestValue(value) : CommandLine.Quote(value));
            }

            _lastValues[_spec.Name] = typed;
            _owner.RunFromForm(_id, sb.ToString());
        }

        /// <summary>Текст начинается с «имя=», где имя — аргумент команды: без кавычек парсер принял бы его за именованный.</summary>
        private bool LooksNamed(string value)
        {
            int eq = value.IndexOf('=');
            if (eq <= 0) return false;
            ReadOnlySpan<char> name = value.AsSpan(0, eq);
            for (var i = 0; i < _bindings.Count; i++)
                if (name.Equals(_bindings[i].Arg.Name.AsSpan(), StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        /// <summary>
        /// Хвост (Rest) идёт в строку как есть, пока парсер прочитает его одной командой. «;» вне кавычек
        /// начал бы вторую команду — тогда значение целиком в кавычках: парсер раскрывает хвост из одного
        /// токена в кавычках обратно в текст.
        /// </summary>
        private static string RestValue(string value)
        {
            if (string.IsNullOrEmpty(value)) return value;
            CommandLine.NextStatement(value, 0, out _, out int end, out _);
            bool split = end < value.Length;
            bool quotedWhole = value.Length >= 2 && value[0] == '"' && value[value.Length - 1] == '"';
            return split || quotedWhole ? CommandLine.Quote(value) : value;
        }

        private static string ValueOf(Binding b)
        {
            if (b.Toggle != null) return b.Toggle.value ? "true" : "false";
            if (b.Choice != null) return b.Choice.value;
            string text = b.Text?.value?.Trim();
            if (b.TargetLabel != null && string.IsNullOrEmpty(text)) return AppDeck.Target.IsValid ? "$" : string.Empty;
            return text;
        }
    }
}
