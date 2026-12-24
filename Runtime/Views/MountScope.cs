using System;
using System.Collections.Generic;
using System.Threading;
using UnityEngine;

namespace Exerussus.AppCore.Views
{
    /// <summary>
    /// Ресурсы контроллера, живущие столько же, сколько его вёрстка: подписки через
    /// <c>Track</c> и токен отмены. Общая часть контроллеров страницы, попапа и фрагмента.
    /// </summary>
    /// <remarks>
    /// Список и источник токена создаются лениво — контроллер, который ими не пользуется,
    /// не платит ничего.
    /// </remarks>
    internal sealed class MountScope
    {
        private List<IDisposable> _tracked;
        private CancellationTokenSource _cts;

        /// <summary>Есть ли смонтированная вёрстка, за которой закреплены ресурсы.</summary>
        public bool IsMounted { get; private set; }

        // Вёрстка снесена и ещё не смонтирована заново. До первого монтирования — false: токен и Track уже работают.
        private bool _released;

        /// <summary>
        /// Токен, отменяемый при сносе вёрстки. После сноса — уже отменённый: продолжение, пережившее вёрстку, на нём
        /// останавливается, а не живёт дальше на новом токене.
        /// </summary>
        public CancellationToken Token => _released ? new CancellationToken(true) : (_cts ??= new CancellationTokenSource()).Token;

        public void Begin()
        {
            IsMounted = true;
            _released = false;
        }

        public void Track(IDisposable subscription)
        {
            if (subscription == null) return;

            // Вёрстки уже нет: держать подписку некому, освобождаем сразу.
            if (_released)
            {
                subscription.Dispose();
                return;
            }

            (_tracked ??= new List<IDisposable>()).Add(subscription);
        }

        /// <summary>Отменяет токен и освобождает подписки в обратном порядке.</summary>
        public void Release(UnityEngine.Object context)
        {
            IsMounted = false;
            _released = true;

            if (_cts != null)
            {
                var cts = _cts;
                _cts = null;
                try { cts.Cancel(); }
                catch (Exception e) { Debug.LogException(e, context); }
                cts.Dispose();
            }

            if (_tracked == null) return;

            for (var i = _tracked.Count - 1; i >= 0; i--)
            {
                try { _tracked[i]?.Dispose(); }
                catch (Exception e) { Debug.LogException(e, context); }
            }

            _tracked.Clear();
        }
    }
}
