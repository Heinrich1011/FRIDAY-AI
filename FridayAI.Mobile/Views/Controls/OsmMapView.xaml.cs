using System.Globalization;

namespace FridayAI.Mobile.Views.Controls;

public partial class OsmMapView : ContentView
{
    private static readonly Task<string> CachedHtmlTask = BuildMapHtmlAsync();

    private bool _isReady;
    private bool _initialized;
    private string? _pendingJs;

    public OsmMapView()
    {
        InitializeComponent();
        MapWebView.Navigated += OnMapWebViewNavigated;
        Loaded += OnControlLoaded;
        Unloaded += OnControlUnloaded;
    }

    private void OnControlUnloaded(object? sender, EventArgs e)
    {
        if (Application.Current is not null)
        {
            Application.Current.RequestedThemeChanged -= OnRequestedThemeChanged;
        }
    }

    private void OnRequestedThemeChanged(object? sender, AppThemeChangedEventArgs e)
    {
        ApplyMapTheme(e.RequestedTheme == AppTheme.Light);
    }

    private async void OnControlLoaded(object? sender, EventArgs e)
    {
        if (Application.Current is not null)
        {
            Application.Current.RequestedThemeChanged -= OnRequestedThemeChanged;
            Application.Current.RequestedThemeChanged += OnRequestedThemeChanged;
        }

        if (_initialized)
        {
            ApplyMapTheme(MobileThemeColors.IsLight);
            return;
        }
        _initialized = true;

        try
        {
            var html = await CachedHtmlTask;
            MapWebView.Source = new HtmlWebViewSource
            {
                Html = html,
                BaseUrl = "https://localhost/"
            };
        }
        catch
        {
            LoadingOverlay.IsVisible = false;
        }
    }

    private async void OnMapWebViewNavigated(object? sender, WebNavigatedEventArgs e)
    {
        _isReady = true;
        LoadingOverlay.IsVisible = false;
        ApplyMapTheme(MobileThemeColors.IsLight);

        if (!string.IsNullOrEmpty(_pendingJs))
        {
            var js = _pendingJs;
            _pendingJs = null;
            await ExecuteJsSafeAsync(js);
        }
    }

    public void ApplyMapTheme(bool isLight)
    {
        var flag = isLight ? "true" : "false";
        QueueOrRunJs($"window.fridayMapSetTheme && window.fridayMapSetTheme({flag});");
    }

    public void UpdateLocation(double latitude, double longitude, double? accuracyMeters, bool isTracking, bool centerMap)
    {
        var lat = latitude.ToString("F7", CultureInfo.InvariantCulture);
        var lng = longitude.ToString("F7", CultureInfo.InvariantCulture);
        var acc = accuracyMeters.HasValue
            ? accuracyMeters.Value.ToString("F1", CultureInfo.InvariantCulture)
            : "0";
        var trackingFlag = isTracking ? "true" : "false";
        var centerFlag = centerMap ? "true" : "false";

        var js = $"window.fridayMapUpdate && window.fridayMapUpdate({lat}, {lng}, {acc}, {trackingFlag}, {centerFlag});";
        QueueOrRunJs(js);
    }

    public void CenterOnCurrent()
    {
        QueueOrRunJs("window.fridayMapCenter && window.fridayMapCenter();");
    }

    public void InvalidateSize()
    {
        QueueOrRunJs("window.fridayMapResize && window.fridayMapResize();");
    }

    private void QueueOrRunJs(string js)
    {
        if (!_isReady)
        {
            _pendingJs = js;
            return;
        }

        MainThread.BeginInvokeOnMainThread(async () => await ExecuteJsSafeAsync(js));
    }

    private async Task ExecuteJsSafeAsync(string js)
    {
        try
        {
            await MapWebView.EvaluateJavaScriptAsync(js);
        }
        catch
        {
            // Ignore evaluation race while WebView detaches or navigates
        }
    }

    private static async Task<string> BuildMapHtmlAsync()
    {
        var css = await ReadRawAssetAsync("leaflet/leaflet.css");
        var js = await ReadRawAssetAsync("leaflet/leaflet.js");

        return $$"""
<!DOCTYPE html>
<html lang="en">
<head>
<meta charset="utf-8" />
<meta name="viewport" content="width=device-width, initial-scale=1.0, maximum-scale=1.0, user-scalable=no" />
<style>
{{css}}
html, body, #map {
    margin: 0;
    padding: 0;
    width: 100%;
    height: 100%;
    background: #070d19;
    overflow: hidden;
    font-family: -apple-system, BlinkMacSystemFont, "Segoe UI", sans-serif;
}
.leaflet-container {
    background: #070d19;
}
.leaflet-tile-pane {
    filter: brightness(0.86) contrast(1.06) saturate(0.9);
}
body.light-map,
body.light-map #map,
body.light-map .leaflet-container {
    background: #e2e8f0;
}
body.light-map .leaflet-tile-pane {
    filter: none;
}
body.light-map .leaflet-control-attribution {
    background: rgba(255, 255, 255, 0.9) !important;
    color: #475569 !important;
}
body.light-map .leaflet-control-attribution a {
    color: #0369a1 !important;
}
.leaflet-control-attribution {
    background: rgba(15, 23, 42, 0.85) !important;
    color: #94a3b8 !important;
    font-size: 10px !important;
}
.leaflet-control-attribution a {
    color: #38bdf8 !important;
}
.friday-beacon {
    width: 18px;
    height: 18px;
    border-radius: 50%;
    background: #22d3ee;
    border: 3px solid #ffffff;
    box-shadow: 0 0 0 6px rgba(34, 211, 238, 0.35), 0 0 18px rgba(34, 211, 238, 0.9);
}
.friday-beacon.is-tracking {
    animation: fridayPulse 1.6s ease-out infinite;
}
@keyframes fridayPulse {
    0% { box-shadow: 0 0 0 2px rgba(16, 185, 129, 0.7), 0 0 12px rgba(34, 211, 238, 0.9); }
    70% { box-shadow: 0 0 0 14px rgba(34, 211, 238, 0), 0 0 20px rgba(34, 211, 238, 0.6); }
    100% { box-shadow: 0 0 0 2px rgba(34, 211, 238, 0), 0 0 12px rgba(34, 211, 238, 0.8); }
}
</style>
</head>
<body>
<div id="map"></div>
<script>
{{js}}
(function() {
    var map = L.map('map', {
        zoomControl: true,
        attributionControl: true
    }).setView([14.5995, 120.9842], 3);

    L.tileLayer('https://tile.openstreetmap.org/{z}/{x}/{y}.png', {
        maxZoom: 19,
        attribution: '&copy; OpenStreetMap contributors'
    }).addTo(map);

    var marker = null;
    var circle = null;
    var lastLatLng = null;

    function buildIcon(isTracking) {
        return L.divIcon({
            className: '',
            html: '<div class="friday-beacon' + (isTracking ? ' is-tracking' : '') + '"></div>',
            iconSize: [18, 18],
            iconAnchor: [9, 9]
        });
    }

    window.fridayMapUpdate = function(lat, lng, accuracyMeters, isTracking, shouldCenter) {
        lastLatLng = [lat, lng];
        if (!marker) {
            marker = L.marker(lastLatLng, { icon: buildIcon(isTracking) }).addTo(map);
        } else {
            marker.setLatLng(lastLatLng);
            marker.setIcon(buildIcon(isTracking));
        }

        if (accuracyMeters && accuracyMeters > 0) {
            if (!circle) {
                circle = L.circle(lastLatLng, {
                    radius: accuracyMeters,
                    color: '#22d3ee',
                    weight: 1.5,
                    fillColor: '#22d3ee',
                    fillOpacity: 0.14
                }).addTo(map);
            } else {
                circle.setLatLng(lastLatLng);
                circle.setRadius(accuracyMeters);
            }
        }

        if (shouldCenter) {
            var targetZoom = Math.max(map.getZoom(), 16);
            map.setView(lastLatLng, targetZoom, { animate: true });
        }
    };

    window.fridayMapCenter = function() {
        if (lastLatLng) {
            var targetZoom = Math.max(map.getZoom(), 16);
            map.setView(lastLatLng, targetZoom, { animate: true });
        }
    };

    window.fridayMapResize = function() {
        setTimeout(function() { map.invalidateSize(true); }, 60);
    };

    window.fridayMapSetTheme = function(isLight) {
        if (isLight) {
            document.body.classList.add('light-map');
        } else {
            document.body.classList.remove('light-map');
        }
    };
})();
</script>
</body>
</html>
""";
    }

    private static async Task<string> ReadRawAssetAsync(string assetName)
    {
        using var stream = await FileSystem.OpenAppPackageFileAsync(assetName);
        using var reader = new StreamReader(stream);
        return await reader.ReadToEndAsync();
    }
}

