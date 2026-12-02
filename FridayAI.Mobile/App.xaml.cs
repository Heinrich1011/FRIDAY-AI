namespace FridayAI.Mobile
{
    public partial class App : Application
    {
        public App()
        {
            InitializeComponent();
            UserAppTheme = Services.AppSettingsService.ReadSavedIsLightMode()
                ? AppTheme.Light
                : AppTheme.Dark;
        }

        protected override Window CreateWindow(IActivationState? activationState)
        {
            return new Window(new AppShell());
        }
    }
}