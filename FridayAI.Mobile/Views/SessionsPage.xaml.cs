namespace FridayAI.Mobile.Views;

public partial class SessionsPage : ContentPage
{
    private readonly SessionsViewModel _vm;

    public SessionsViewModel ViewModel => _vm;

    public SessionsPage(SessionsViewModel vm)
    {
        InitializeComponent();
        _vm = vm;
        BindingContext = _vm;
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        await _vm.LoadAllAsync();
    }
}

