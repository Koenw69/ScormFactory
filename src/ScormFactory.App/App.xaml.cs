#if WINDOWS
using Microsoft.UI;
using Microsoft.UI.Windowing;
using WinRT.Interop;
#endif

namespace ScormFactory.App;

public partial class App : Application
{
    public static string DisplayVersion => typeof(App).Assembly.GetName().Version!.ToString(3);

    private readonly IServiceProvider _services;

    public App(IServiceProvider services)
    {
        InitializeComponent();
        _services = services;
    }

    protected override Window CreateWindow(IActivationState? activationState)
    {
        var page = _services.GetRequiredService<MainPage>();
        var window = new Window(page) { Title = $"SCORM Factory v{DisplayVersion}", Width = 900, Height = 800 };
#if WINDOWS
        window.Created += (_, _) =>
        {
            if (window.Handler?.PlatformView is not Microsoft.UI.Xaml.Window nativeWindow)
            {
                page.ReportWindowCloseProtectionUnavailable();
                return;
            }

            var handle = WindowNative.GetWindowHandle(nativeWindow);
            var appWindow = AppWindow.GetFromWindowId(Win32Interop.GetWindowIdFromWindow(handle));
            if (appWindow is null)
            {
                page.ReportWindowCloseProtectionUnavailable();
                return;
            }

            appWindow.Closing += async (_, args) =>
            {
                if (page.ConsumeWindowCloseAuthorization()) return;
                args.Cancel = true;
                try
                {
                    if (await page.PrepareWindowCloseAsync())
                        nativeWindow.Close();
                }
                catch (Exception ex)
                {
                    page.ReportWindowCloseFailure(ex);
                }
            };
        };
#endif
        return window;
    }
}
