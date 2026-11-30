namespace Exerussus.AppCore.Deck
{
    /// <summary>
    /// Проба — переключаемый отладочный режим: подробные логи, рисование, мок за интерфейсом, бот на своём
    /// герое, метрики мира. Включается и выключается только командой консоли <c>probe</c>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Выключенная проба ничего не стоит: конструктор дешёвый и ничего не берёт, всё — в <see cref="Enable"/>,
    /// а <see cref="Disable"/> возвращает как было (подписки, подмены, буферы).
    /// </para>
    /// <para>
    /// Проба работает только через швы игры: читает состояние, подписывается на события, подменяет
    /// реализацию за интерфейсом. Данные, которых игра не публикует, — через <see cref="ProbePoint{T}"/>.
    /// Записи — через <see cref="ProbeLog"/> (формат PRB).
    /// </para>
    /// </remarks>
    public interface IProbe
    {
        /// <summary>Ключ в консоли через точку: <c>combat.hits</c>, <c>ai.bot</c>.</summary>
        string Id { get; }

        /// <summary>Одна строка: зачем проба. Видна только в списке <c>probe</c>.</summary>
        string Purpose { get; }

        /// <summary>
        /// Аргументы, как у команд: <c>"who:target aggr:float=0.5"</c>. Вызов: сначала позиционные, потом
        /// именованные — <c>probe ai.bot me aggr=0.7</c>. null или пусто — без аргументов.
        /// </summary>
        string Signature { get; }

        /// <summary>
        /// Включить. <paramref name="args"/> живёт только на время вызова — нужные значения скопируйте.
        /// <see cref="CommandContext.Error"/> — проба не включится.
        /// </summary>
        void Enable(CommandContext args);

        /// <summary>Выключить и вернуть всё, что проба поменяла.</summary>
        void Disable();
    }

    /// <summary>Проба, которой нужен кадр. В список тика попадает только пока включена (LateUpdate).</summary>
    public interface IProbeTick
    {
        void Tick();
    }

    /// <summary>Основа пробы без аргументов: остаётся описать Id, Purpose, Enable и Disable.</summary>
    public abstract class ProbeBase : IProbe
    {
        public abstract string Id { get; }

        public abstract string Purpose { get; }

        public virtual string Signature => null;

        public abstract void Enable(CommandContext args);

        public abstract void Disable();
    }
}
