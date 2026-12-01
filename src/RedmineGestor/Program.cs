using RedmineGestor.Services;
using RedmineGestor.Ui;

namespace RedmineGestor;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        ApplicationConfiguration.Initialize();
        var config = AppConfig.Load();
        // el modo se fija antes de crear ventanas: cambiarlo reinicia la aplicación
        Theme.Use(config.IsLightMode);
        Application.SetColorMode(config.IsLightMode ? SystemColorMode.Classic : SystemColorMode.Dark);
        // la primera vez (sin dirección o sin clave de Redmine) se pide antes de abrir
        if (config.RedmineUrl.Length == 0 || !Secrets.TryRedmine(config, out _, out _))
        {
            using var settings = new SettingsDialog(config, firstRun: true);
            settings.ShowDialog();
        }
        Application.Run(new MainForm(config));
    }
}
