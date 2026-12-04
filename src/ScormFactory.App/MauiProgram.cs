using CommunityToolkit.Maui;
using ScormFactory.App.Services;

namespace ScormFactory.App;

public static class MauiProgram
{
    public static MauiApp CreateMauiApp()
    {
        var builder = MauiApp.CreateBuilder();
        builder
            .UseMauiApp<App>()
            .UseMauiCommunityToolkit();

        builder.Services.AddSingleton<IFolderAccess, FolderAccess>();
        builder.Services.AddSingleton<IFileOpener, FileOpener>();
        builder.Services.AddSingleton<TemplateFolderProvider>();
        builder.Services.AddSingleton<ProjectAccess>();
        builder.Services.AddSingleton<ScormFactory.Core.ProjectStore>();
        builder.Services.AddSingleton<ScormFactory.Core.CourseGenerator>();
        builder.Services.AddSingleton<MainPage>();
        return builder.Build();
    }
}
