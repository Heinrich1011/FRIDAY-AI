using CommunityToolkit.Maui;
using Microsoft.Extensions.Logging;

namespace FridayAI.Mobile
{
    public static class MauiProgram
    {
        public static MauiApp CreateMauiApp()
        {
            var builder = MauiApp.CreateBuilder();
            builder
                .UseMauiApp<App>()
                .UseMauiCommunityToolkit()
                .ConfigureFonts(fonts =>
                {
                    fonts.AddFont("OpenSans-Regular.ttf", "OpenSansRegular");
                    fonts.AddFont("OpenSans-Semibold.ttf", "OpenSansSemibold");
                    fonts.AddFont("SegoeUI-Semibold.ttf", "SegoeSemibold");
                    fonts.AddFont("FluentSystemIcons-Regular.ttf", FluentUI.FontFamily);
                });

#if DEBUG
            builder.Logging.AddDebug();
#endif

            builder.Services.AddSingleton<AppSettingsService>();
            builder.Services.AddSingleton(_ => new HttpClient
            {
                Timeout = TimeSpan.FromSeconds(90)
            });
            builder.Services.AddSingleton<FridayApiService>();

#if ANDROID
            builder.Services.AddSingleton<IVoiceService, AndroidVoiceService>();
#else
            builder.Services.AddSingleton<IVoiceService, DefaultVoiceService>();
#endif
            builder.Services.AddSingleton<VoiceLoopCoordinator>();
            builder.Services.AddSingleton<MobileLocationService>();
            builder.Services.AddSingleton<ModalErrorHandler>();

            builder.Services.AddSingleton<ChatViewModel>();
            builder.Services.AddSingleton<TasksViewModel>();
            builder.Services.AddSingleton<LocationViewModel>();
            builder.Services.AddSingleton<ProfileViewModel>();
            builder.Services.AddSingleton<SessionsViewModel>();
            builder.Services.AddSingleton<SettingsViewModel>();

            builder.Services.AddSingleton<ChatPage>();
            builder.Services.AddSingleton<TasksPage>();
            builder.Services.AddSingleton<LocationPage>();
            builder.Services.AddSingleton<ProfilePage>();
            builder.Services.AddSingleton<SessionsPage>();
            builder.Services.AddSingleton<SettingsPage>();

            return builder.Build();
        }
    }
}
