using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace FridayAI.Mobile.ViewModels;

public partial class LocationViewModel : ObservableObject
{
    private readonly MobileLocationService _location;

    public event EventHandler<MobileLocationSnapshot>? MapSnapshotReady;
    public event EventHandler? CenterMapRequested;

    [ObservableProperty]
    public partial string StateCode { get; set; } = "LOCATION_DISABLED";

    [ObservableProperty]
    public partial string StateLabel { get; set; } = "Location Idle";

    [ObservableProperty]
    public partial string TrackingPillText { get; set; } = "Tracking: OFF";

    [ObservableProperty]
    public partial Color StatusBadgeBg { get; set; } = Color.FromArgb("#1E293B");

    [ObservableProperty]
    public partial Color StatusBadgeBorder { get; set; } = Color.FromArgb("#475569");

    [ObservableProperty]
    public partial Color StatusBadgeTextColor { get; set; } = Color.FromArgb("#CBD5E1");

    [ObservableProperty]
    public partial string LatitudeDisplay { get; set; } = "—";

    [ObservableProperty]
    public partial string LongitudeDisplay { get; set; } = "—";

    [ObservableProperty]
    public partial string AccuracyDisplay { get; set; } = "—";

    [ObservableProperty]
    public partial string LastUpdatedDisplay { get; set; } = "Never";

    [ObservableProperty]
    public partial bool IsBusy { get; set; }

    [ObservableProperty]
    public partial bool IsTracking { get; set; }

    [ObservableProperty]
    public partial bool HasCoordinates { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    public partial string ErrorMessage { get; set; } = string.Empty;

    public bool HasError => !string.IsNullOrWhiteSpace(ErrorMessage);

    public LocationViewModel(MobileLocationService location)
    {
        _location = location;
        _location.SnapshotChanged += (_, snap) => MainThread.BeginInvokeOnMainThread(() => ApplySnapshot(snap, centerIfNew: true));
        ApplySnapshot(_location.CurrentSnapshot, centerIfNew: false);
    }

    public void RefreshFromService()
    {
        ApplySnapshot(_location.CurrentSnapshot, centerIfNew: true);
    }

    [RelayCommand]
    public async Task LocateMeAsync()
    {
        if (IsBusy) return;
        IsBusy = true;
        try
        {
            var snap = await _location.LocateOnceAsync();
            ApplySnapshot(snap, centerIfNew: true);
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    public async Task StartTrackingAsync()
    {
        if (IsBusy) return;
        IsBusy = true;
        try
        {
            var snap = await _location.StartTrackingAsync();
            ApplySnapshot(snap, centerIfNew: true);
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    public void StopTracking()
    {
        var snap = _location.StopTracking();
        ApplySnapshot(snap, centerIfNew: false);
    }

    [RelayCommand]
    public void CenterMap()
    {
        CenterMapRequested?.Invoke(this, EventArgs.Empty);
    }

    private void ApplySnapshot(MobileLocationSnapshot snap, bool centerIfNew)
    {
        StateCode = snap.StateCode;
        StateLabel = snap.StateLabel;
        IsTracking = snap.IsTracking;
        TrackingPillText = snap.IsTracking ? "Tracking: ON" : "Tracking: OFF";
        HasCoordinates = snap.HasCoordinates;
        LatitudeDisplay = snap.LatitudeDisplay;
        LongitudeDisplay = snap.LongitudeDisplay;
        AccuracyDisplay = snap.AccuracyDisplay;
        LastUpdatedDisplay = snap.LastUpdatedDisplay;
        ErrorMessage = snap.ErrorMessage ?? string.Empty;

        (StatusBadgeBg, StatusBadgeBorder, StatusBadgeTextColor) = snap.State switch
        {
            MobileLocationState.Tracking => (Color.FromArgb("#064E3B"), Color.FromArgb("#10B981"), Color.FromArgb("#6EE7B7")),
            MobileLocationState.Active => (Color.FromArgb("#083344"), Color.FromArgb("#22D3EE"), Color.FromArgb("#67E8F9")),
            MobileLocationState.Requesting => (Color.FromArgb("#1E1B4B"), Color.FromArgb("#6366F1"), Color.FromArgb("#C7D2FE")),
            MobileLocationState.Denied or MobileLocationState.Unavailable or MobileLocationState.Error
                => (Color.FromArgb("#450A0A"), Color.FromArgb("#EF4444"), Color.FromArgb("#FCA5A5")),
            _ => (Color.FromArgb("#1E293B"), Color.FromArgb("#475569"), Color.FromArgb("#CBD5E1"))
        };

        if (snap.HasCoordinates)
        {
            MapSnapshotReady?.Invoke(this, snap);
        }
    }
}

