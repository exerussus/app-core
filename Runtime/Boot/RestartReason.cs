namespace Exerussus.AppCore
{
    /// <summary>Почему приложение перезапускается «в самое начало».</summary>
    public enum RestartReason
    {
        /// <summary>Игрок или код проекта попросил сам (выход из аккаунта, смена профиля).</summary>
        User = 0,

        /// <summary>Кнопка «Перезапустить» критического скрина.</summary>
        Critical = 1,

        /// <summary>Нужно обновление: приложение возвращается к проверке версии.</summary>
        Update = 2,

        /// <summary>Сервер потребовал (сессия истекла, техработы).</summary>
        Server = 3,

        /// <summary>Своя причина проекта — подробности в сообщении.</summary>
        Custom = 4,
    }

    /// <summary>Сведения о перезапуске: что было причиной и сколько раз приложение уже перезапускалось.</summary>
    public readonly struct RestartInfo
    {
        public readonly RestartReason Reason;

        /// <summary>Сообщение инициатора (строка или ключ «^»), может быть пустым.</summary>
        public readonly string Message;

        /// <summary>Номер перезапуска с запуска приложения: 1 — первый.</summary>
        public readonly int Count;

        public RestartInfo(RestartReason reason, string message, int count)
        {
            Reason = reason;
            Message = message;
            Count = count;
        }

        public override string ToString() => string.IsNullOrEmpty(Message) ? Reason.ToString() : $"{Reason}: {Message}";
    }
}
