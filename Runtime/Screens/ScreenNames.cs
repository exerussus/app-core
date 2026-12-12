namespace Exerussus.AppCore.Screens
{
    /// <summary>
    /// Договор вёрстки скринов: имена элементов, которые ядро находит и заполняет само. Все необязательны.
    /// </summary>
    /// <remarks>
    /// Загрузка — <see cref="Progress"/> (<c>UiRing</c> или <c>ProgressBar</c>) и <see cref="Status"/>.
    /// Ошибка — <see cref="Message"/> и <see cref="Close"/>.
    /// Крит — <see cref="Title"/>, <see cref="Message"/>, <see cref="Details"/>, <see cref="Reboot"/>, <see cref="Quit"/>.
    /// Пустые подписи кнопок и заголовка ядро заполняет встроенными строками.
    /// </remarks>
    public static class ScreenNames
    {
        public const string Progress = "progress";
        public const string Status = "status";
        public const string Message = "message";
        public const string Details = "details";
        public const string Title = "title";
        public const string Close = "close";
        public const string Reboot = "reboot";
        public const string Quit = "quit";
    }
}
