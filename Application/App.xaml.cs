namespace MindWeave;

public partial class App : System.Windows.Application
{
    protected override async void OnStartup(System.Windows.StartupEventArgs e)
    {
        base.OnStartup(e);
        if (e.Args.Length == 2 && e.Args[0] == "--request")
        {
            try { Shutdown(await CommandInterface.ExecuteAsync(e.Args[1])); }
            catch { Shutdown(1); }
            return;
        }
        var window = new MainWindow(); MainWindow = window; window.Show();
    }
}
