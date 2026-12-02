using System.Globalization;

namespace FridayAI.Mobile.Services;

public enum MobileLocationState
{
    Disabled = 0,
    Requesting = 1,
    Active = 2,
    Tracking = 3,
    Denied = 4,
    Unavailable = 5,
    Error = 6
}

public sealed record MobileLocationSnapshot(
    MobileLocationState State,
    string StateCode,
    string StateLabel,
    bool IsTracking,
    bool HasCoordinates,
    double? Latitude,
    double? Longitude,
    double? AccuracyMeters,
    DateTimeOffset? TimestampUtc,
    string? ErrorMessage)
{
    public string LatitudeDisplay => HasCoordinates && Latitude.HasValue
        ? Latitude.Value.ToString("F6", CultureInfo.InvariantCulture)
        : "—";

    public string LongitudeDisplay => HasCoordinates && Longitude.HasValue
        ? Longitude.Value.ToString("F6", CultureInfo.InvariantCulture)
        : "—";

    public string AccuracyDisplay => HasCoordinates && AccuracyMeters.HasValue
        ? $"± {Math.Round(AccuracyMeters.Value)} m"
        : "—";

    public string LastUpdatedDisplay => TimestampUtc.HasValue
        ? TimestampUtc.Value.ToLocalTime().ToString("h:mm:ss tt")
        : "Never";
}

public sealed class MobileLocationService : IDisposable
{
    private MobileLocationState _state = MobileLocationState.Disabled;
    private bool _isTracking;
    private bool _isListening;
    private double? _latitude;
    private double? _longitude;
    private double? _accuracyMeters;
    private DateTimeOffset? _timestampUtc;
    private string? _errorMessage;

    public event EventHandler<MobileLocationSnapshot>? SnapshotChanged;

    public MobileLocationSnapshot CurrentSnapshot => BuildSnapshot();

    public async Task<MobileLocationSnapshot> LocateOnceAsync(CancellationToken ct = default)
    {
        var granted = await EnsureLocationPermissionAsync();
        if (!granted)
        {
            _isTracking = false;
            _state = MobileLocationState.Denied;
            _errorMessage = "Location permission was denied. Allow Location access for FRIDAY in Android Settings.";
            return EmitSnapshot();
        }

        _state = _isTracking ? MobileLocationState.Tracking : MobileLocationState.Requesting;
        _errorMessage = null;
        EmitSnapshot();

        try
        {
            var request = new GeolocationRequest(GeolocationAccuracy.High, TimeSpan.FromSeconds(12));
            var location = await MainThread.InvokeOnMainThreadAsync(
                () => Geolocation.Default.GetLocationAsync(request, ct));

            if (location is null)
            {
                location = await MainThread.InvokeOnMainThreadAsync(
                    () => Geolocation.Default.GetLastKnownLocationAsync());
            }

            if (location is null)
            {
                _state = MobileLocationState.Unavailable;
                _errorMessage = "Could not acquire a GPS fix yet. Ensure device Location/GPS is turned on and try again.";
                return EmitSnapshot();
            }

            ApplyFix(location);
            _state = _isTracking ? MobileLocationState.Tracking : MobileLocationState.Active;
            _errorMessage = null;
            return EmitSnapshot();
        }
        catch (FeatureNotSupportedException)
        {
            StopListeningInternal();
            _isTracking = false;
            _state = MobileLocationState.Unavailable;
            _errorMessage = "Location sensors are not supported on this device.";
            return EmitSnapshot();
        }
        catch (FeatureNotEnabledException)
        {
            StopListeningInternal();
            _isTracking = false;
            _state = MobileLocationState.Disabled;
            _errorMessage = "Device GPS / Location services appear turned off. Enable Location in quick settings and retry.";
            return EmitSnapshot();
        }
        catch (PermissionException)
        {
            StopListeningInternal();
            _isTracking = false;
            _state = MobileLocationState.Denied;
            _errorMessage = "Location permission denied. Grant Location permission in Android Settings.";
            return EmitSnapshot();
        }
        catch (TaskCanceledException)
        {
            _state = _isTracking ? MobileLocationState.Tracking : (_latitude.HasValue ? MobileLocationState.Active : MobileLocationState.Error);
            _errorMessage = "Location fix timed out. Try moving near a window or checking GPS.";
            return EmitSnapshot();
        }
        catch (Exception ex)
        {
            _state = MobileLocationState.Error;
            _errorMessage = $"Location error: {ex.Message}";
            return EmitSnapshot();
        }
    }

    public async Task<MobileLocationSnapshot> StartTrackingAsync(CancellationToken ct = default)
    {
        var granted = await EnsureLocationPermissionAsync();
        if (!granted)
        {
            _isTracking = false;
            _state = MobileLocationState.Denied;
            _errorMessage = "Location permission was denied. Enable Location access to start live tracking.";
            return EmitSnapshot();
        }

        _isTracking = true;
        _errorMessage = null;

        try
        {
            if (!_isListening)
            {
                Geolocation.Default.LocationChanged -= OnGeolocationChanged;
                Geolocation.Default.LocationChanged += OnGeolocationChanged;

                var listeningRequest = new GeolocationListeningRequest(GeolocationAccuracy.High, TimeSpan.FromSeconds(4));
                var started = await MainThread.InvokeOnMainThreadAsync(
                    () => Geolocation.Default.StartListeningForegroundAsync(listeningRequest));
                _isListening = started;
            }
        }
        catch (FeatureNotEnabledException)
        {
            _isTracking = false;
            StopListeningInternal();
            _state = MobileLocationState.Disabled;
            _errorMessage = "Device Location/GPS is switched off. Turn it on to enable live tracking.";
            return EmitSnapshot();
        }
        catch (PermissionException)
        {
            _isTracking = false;
            StopListeningInternal();
            _state = MobileLocationState.Denied;
            _errorMessage = "Location permission is required for live tracking.";
            return EmitSnapshot();
        }
        catch (Exception ex)
        {
            _errorMessage = $"Could not start continuous tracking: {ex.Message}";
        }

        if (!_latitude.HasValue)
        {
            return await LocateOnceAsync(ct);
        }

        _state = MobileLocationState.Tracking;
        return EmitSnapshot();
    }

    public MobileLocationSnapshot StopTracking()
    {
        _isTracking = false;
        StopListeningInternal();
        _errorMessage = null;
        _state = _latitude.HasValue ? MobileLocationState.Active : MobileLocationState.Disabled;
        return EmitSnapshot();
    }

    public string FormatChatReply(MobileLocationAction action, MobileLocationSnapshot snap)
    {
        if (snap.State == MobileLocationState.Denied)
            return snap.ErrorMessage ?? "Location permission was denied. Enable Location permission in Android Settings.";

        if (snap.State == MobileLocationState.Disabled || snap.State == MobileLocationState.Unavailable)
            return snap.ErrorMessage ?? "Location is currently unavailable on this device.";

        if (action == MobileLocationAction.StopTracking)
        {
            return snap.HasCoordinates
                ? $"Stopped live location tracking. Last device-only fix remains at {snap.LatitudeDisplay}, {snap.LongitudeDisplay} ({snap.AccuracyDisplay})."
                : "Stopped live location tracking.";
        }

        if (!snap.HasCoordinates)
            return "Map ready. Tap LOCATE ME below to acquire your device-only GPS position.";

        var prefix = action == MobileLocationAction.StartTracking
            ? "Live GPS tracking is now active"
            : action == MobileLocationAction.Center
                ? "Centered map on your current position"
                : "Here is your current device-only location";

        return $"{prefix}: Latitude {snap.LatitudeDisplay}, Longitude {snap.LongitudeDisplay} ({snap.AccuracyDisplay}). Coordinates stay on this device only.";
    }

    public string FormatSpokenReply(MobileLocationAction action, MobileLocationSnapshot snap)
    {
        if (snap.State is MobileLocationState.Denied or MobileLocationState.Disabled or MobileLocationState.Unavailable)
            return snap.ErrorMessage ?? "Location access is not available right now.";

        if (action == MobileLocationAction.StopTracking)
            return "Live location tracking stopped.";

        if (!snap.HasCoordinates)
            return "Map opened. Tap locate me when you are ready.";

        var roundedLat = snap.Latitude!.Value.ToString("F4", CultureInfo.InvariantCulture);
        var roundedLng = snap.Longitude!.Value.ToString("F4", CultureInfo.InvariantCulture);
        var accSpeech = snap.AccuracyMeters.HasValue
            ? $" within about {Math.Round(snap.AccuracyMeters.Value)} meters"
            : string.Empty;

        return action == MobileLocationAction.StartTracking
            ? $"Live tracking started at latitude {roundedLat}, longitude {roundedLng}{accSpeech}."
            : $"Your device is at latitude {roundedLat}, longitude {roundedLng}{accSpeech}.";
    }

    private async Task<bool> EnsureLocationPermissionAsync()
    {
        return await MainThread.InvokeOnMainThreadAsync(async () =>
        {
            var status = await Permissions.CheckStatusAsync<Permissions.LocationWhenInUse>();
            if (status != PermissionStatus.Granted)
            {
                status = await Permissions.RequestAsync<Permissions.LocationWhenInUse>();
            }
            return status == PermissionStatus.Granted;
        });
    }

    private void OnGeolocationChanged(object? sender, GeolocationLocationChangedEventArgs e)
    {
        if (e.Location is null) return;
        ApplyFix(e.Location);
        _state = _isTracking ? MobileLocationState.Tracking : MobileLocationState.Active;
        _errorMessage = null;
        EmitSnapshot();
    }

    private void ApplyFix(Location location)
    {
        _latitude = location.Latitude;
        _longitude = location.Longitude;
        _accuracyMeters = location.Accuracy;
        _timestampUtc = location.Timestamp != default ? location.Timestamp.ToUniversalTime() : DateTimeOffset.UtcNow;
    }

    private void StopListeningInternal()
    {
        if (!_isListening)
            return;

        _isListening = false;
        Geolocation.Default.LocationChanged -= OnGeolocationChanged;
        MainThread.BeginInvokeOnMainThread(() =>
        {
            try
            {
                Geolocation.Default.StopListeningForeground();
            }
            catch
            {
                // Ignore platform cleanup races when sensor already stopped
            }
        });
    }

    private MobileLocationSnapshot EmitSnapshot()
    {
        var snap = BuildSnapshot();
        SnapshotChanged?.Invoke(this, snap);
        return snap;
    }

    private MobileLocationSnapshot BuildSnapshot()
    {
        var (code, label) = _state switch
        {
            MobileLocationState.Requesting => ("LOCATION_REQUESTING", "Locating GPS..."),
            MobileLocationState.Active => ("LOCATION_ACTIVE", "Location Ready"),
            MobileLocationState.Tracking => ("LOCATION_TRACKING", "Live Tracking"),
            MobileLocationState.Denied => ("LOCATION_DENIED", "Permission Denied"),
            MobileLocationState.Unavailable => ("LOCATION_UNAVAILABLE", "GPS Unavailable"),
            MobileLocationState.Error => ("LOCATION_ERROR", "Location Error"),
            _ => ("LOCATION_DISABLED", "Location Idle")
        };

        return new MobileLocationSnapshot(
            _state,
            code,
            label,
            _isTracking,
            _latitude.HasValue && _longitude.HasValue,
            _latitude,
            _longitude,
            _accuracyMeters,
            _timestampUtc,
            _errorMessage);
    }

    public void Dispose()
    {
        StopListeningInternal();
    }
}

