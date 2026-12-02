namespace FridayAI.Mobile.Views;

public partial class TasksPage : ContentPage
{
    private readonly TasksViewModel _vm;

    public TasksViewModel ViewModel => _vm;

    public TasksPage(TasksViewModel vm)
    {
        InitializeComponent();
        _vm = vm;
        BindingContext = _vm;
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        await _vm.LoadTasksAsync();
    }
}

