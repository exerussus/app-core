using System;
using Exerussus.AppCore.Layers;
using Exerussus.AppCore.Layout;
using UnityEngine.UIElements;

namespace Exerussus.AppCore
{
    /// <summary>
    /// Реестр слоёв: единственное место, где задаётся порядок того, что лежит поверх чего.
    /// </summary>
    /// <remarks>
    /// Слои живут в <c>contentRoot</c> (полоса кадра) по возрастанию <see cref="AppLayer.Order"/>.
    /// Страницы, попапы, экраны и отладка создаются при подъёме панели; остальные — по требованию
    /// сервисов (<see cref="EnsureLayer"/>), и встают в стек на своё место, а не поверх всех.
    /// </remarks>
    public partial class AppRunner
    {
        private AppLayer[] _appLayers = new AppLayer[12];
        private int _layerCount;

        private AppLayer _pagesAppLayer;
        private AppLayer _popupsAppLayer;
        private AppLayer _screensAppLayer;
        private AppLayer _debugAppLayer;

        /// <summary>Число слоёв в стеке.</summary>
        public int LayerCount => _layerCount;

        /// <summary>Слой по позиции в стеке: 0 — нижний.</summary>
        public AppLayer LayerAt(int index) => _appLayers[index];

        /// <summary>Слой с этим порядком или <c>null</c>.</summary>
        public AppLayer GetLayer(int order)
        {
            for (var i = 0; i < _layerCount; i++)
                if (_appLayers[i].Order == order) return _appLayers[i];
            return null;
        }

        /// <summary>
        /// Слой с этим порядком; нет — создаётся и встаёт в стек на своё место.
        /// Доступно после подъёма панели (к регистрации сервисов панель уже поднята).
        /// </summary>
        public AppLayer EnsureLayer(int order, string name = null)
        {
            var existing = GetLayer(order);
            if (existing != null) return existing;

            if (_contentRoot == null)
                throw new InvalidOperationException("[AppCore] Слои появляются после подъёма панели — запросите слой из сервиса, не из Awake.");

            var layer = new AppLayer(string.IsNullOrEmpty(name) ? "layer" + order : name, order);

            var index = 0;
            while (index < _layerCount && _appLayers[index].Order < order) index++;

            if (_layerCount == _appLayers.Length) Array.Resize(ref _appLayers, _appLayers.Length * 2);
            if (index < _layerCount) Array.Copy(_appLayers, index, _appLayers, index + 1, _layerCount - index);
            _appLayers[index] = layer;
            _layerCount++;

            // В дереве — перед ближайшим верхним слоем; верхнего нет — в конец полосы.
            if (index + 1 < _layerCount) _contentRoot.Insert(_contentRoot.IndexOf(_appLayers[index + 1].Root), layer.Root);
            else _contentRoot.Add(layer.Root);

            if (ScreenMetrics.HasValue) layer.ApplyInsets(ScreenMetrics.Insets);
            return layer;
        }

        private void CreateStandardLayers()
        {
            _pagesAppLayer = EnsureLayer(AppLayerOrder.Pages, "pagesLayer");
            _popupsAppLayer = EnsureLayer(AppLayerOrder.Popups, "popupsLayer");
            _screensAppLayer = EnsureLayer(AppLayerOrder.Screens, "screensLayer");
            _debugAppLayer = EnsureLayer(AppLayerOrder.Debug, "debugLayer");

            _pagesLayer = _pagesAppLayer.Root;
            _popupsLayer = _popupsAppLayer.Root;
            _screensLayer = _screensAppLayer.Root;
        }

        /// <summary>Отступы выреза безопасным зонам всех слоёв. Только по факту изменения экрана.</summary>
        private void ApplyLayerInsets(in SafeAreaInsets insets)
        {
            for (var i = 0; i < _layerCount; i++) _appLayers[i].ApplyInsets(insets);
        }
    }
}
