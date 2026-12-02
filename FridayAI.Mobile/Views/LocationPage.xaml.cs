namespace FridayAI.Mobile.Views;

public partial class LocationPage : ContentPage
{
    private readonly LocationViewModel _vm;

    public LocationPage(LocationViewModel vm)
    {
        InitializeComponent();
        _vm = vm;
        BindingContext = _vm;

        _vm.MapSnapshotReady += OnMapSnapshotReady;
        _vm.CenterMapRequested += OnCenterMapRequested;
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();
        LocationMap.InvalidateSize();
        _vm.RefreshFromService();
    }

    private void OnMapSnapshotReady(object? sender, MobileLocationSnapshot snap)
    {
        if (!snap.HasCoordinates || !snap.Latitude.HasValue || !snap.Longitude.HasValue)
            return;

        LocationMap.UpdateLocation(
            snap.Latitude.Value,
            snap.Longitude.Value,
            snap.AccuracyMeters,
            snap.IsTracking,
            centerMap: true);
    }

    private void OnCenterMapRequested(object? sender, EventArgs e)
    {
        LocationMap.CenterOnCurrent();
    }
}

