namespace Exerussus.AppCore
{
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
