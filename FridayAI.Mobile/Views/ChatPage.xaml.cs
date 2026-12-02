using System.ComponentModel;

namespace FridayAI.Mobile.Views;

public partial class ChatPage : ContentPage
{
    private readonly ChatViewModel _vm;
    private CancellationTokenSource? _animCts;

    public ChatViewModel ViewModel => _vm;

    public ChatPage(ChatViewModel vm)
    {
        InitializeComponent();
        _vm = vm;
        BindingContext = _vm;
        _vm.PropertyChanged += OnViewModelPropertyChanged;
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        await _vm.InitializeAsync();
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ChatViewModel.VoiceState))
        {
            UpdateOrbAnimation(_vm.VoiceState);
        }
    }

    private void UpdateOrbAnimation(MobileVoiceState state)
    {
        _animCts?.Cancel();
        _animCts?.Dispose();
        _animCts = null;

        MainThread.BeginInvokeOnMainThread(async () =>
        {
            VoiceOrbRing.Scale = 1.0;
            VoiceOrbRing.Opacity = 1.0;

            if (state != MobileVoiceState.Listening
                && state != MobileVoiceState.Speaking
                && state != MobileVoiceState.Processing)
            {
                return;
            }

            var cts = new CancellationTokenSource();
            _animCts = cts;
            double targetScale = state == MobileVoiceState.Speaking ? 1.18 : 1.12;
            uint duration = state == MobileVoiceState.Speaking ? 420u : 700u;

            try
            {
                while (!cts.IsCancellationRequested)
                {
                    await Task.WhenAll(
                        VoiceOrbRing.ScaleToAsync(targetScale, duration, Easing.SinInOut),
                        VoiceOrbRing.FadeToAsync(0.55, duration, Easing.SinInOut));
                    if (cts.IsCancellationRequested) break;

                    await Task.WhenAll(
                        VoiceOrbRing.ScaleToAsync(1.0, duration, Easing.SinInOut),
                        VoiceOrbRing.FadeToAsync(1.0, duration, Easing.SinInOut));
                }
            }
            catch
            {
                // Ignored when animation stops or page leaves
            }
        });
    }
}

