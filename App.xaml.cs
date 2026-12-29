using System.Windows;

namespace XeneonMonitor;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // Une exception non prevue ne doit pas fermer l'application sans rien dire.
        DispatcherUnhandledException += (_, args) =>
        {
            MessageBox.Show(
                "Une erreur est survenue :\n\n" + args.Exception.Message,
                "Xeneon Monitor",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            args.Handled = true;
        };
    }
}
