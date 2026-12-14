namespace PlayAsTV;

/// <summary>
/// Point d'entrée. Toutes les exceptions qui échappent à l'interface sont écrites dans le journal.
/// </summary>
internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        ApplicationConfiguration.Initialize();
        if (args.Contains("--remote-play", StringComparer.OrdinalIgnoreCase))
        {
            Environment.ExitCode = OuvrirLectureADistance() ? 0 : 1;
            return;
        }

        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);

        Application.ThreadException += (_, e) =>
            Journal.Erreur(e.Exception, "Exception sur le thread de l'interface");

        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            if (e.ExceptionObject is Exception ex)
                Journal.Erreur(ex, "Exception non gérée");
            else
                Journal.Ecrire("ERREUR exception non gérée : " + e.ExceptionObject);
        };

        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            Journal.Erreur(e.Exception, "Exception de tâche non observée");
            e.SetObserved();
        };

        try
        {
            var configuration = ConfigurationClient.Charger(Environment.GetCommandLineArgs());
            Application.Run(new MainForm(configuration));
        }
        catch (ConfigurationInvalideException ex)
        {
            MessageBox.Show(
                ex.Message,
                "PlayAsTV — configuration",
                MessageBoxButtons.OK,
                MessageBoxIcon.Error);
            Environment.ExitCode = 1;
        }
        catch (Exception ex)
        {
            try
            {
                Journal.Erreur(ex, "Arrêt inattendu");
            }
            catch (Exception journalEx)
            {
                System.Diagnostics.Debug.WriteLine(journalEx);
            }

            MessageBox.Show(
                ex.Message,
                "PlayAsTV",
                MessageBoxButtons.OK,
                MessageBoxIcon.Error);
        }
    }

    // Utiliser le navigateur système, sans transmettre le profil ni les cookies de WebView2.
    internal static bool OuvrirLectureADistance()
    {
        const string url = "https://play.xbox.com/remoteplay";
        try
        {
            using var navigateur = System.Diagnostics.Process.Start(
                new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true });
            return true;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            MessageBox.Show("Could not start your browser. Open " + url + " to connect to your console.",
                "Xbox Remote Play", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return false;
        }
    }
}
