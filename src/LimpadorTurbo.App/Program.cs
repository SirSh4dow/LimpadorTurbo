namespace LimpadorTurbo.App;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        // Se algo quebrar na abertura, deixa rastro em vez de fechar em silêncio.
        Application.ThreadException += (_, e) => ReportCrash(e.Exception);
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            if (e.ExceptionObject is Exception ex)
                ReportCrash(ex);
        };

        try
        {
            ApplicationConfiguration.Initialize();
            Application.Run(new MainForm());
        }
        catch (Exception ex)
        {
            ReportCrash(ex);
        }
    }

    private static void ReportCrash(Exception ex)
    {
        try
        {
            string logPath = Path.Combine(AppContext.BaseDirectory, "LimpadorTurbo-erro.log");
            File.AppendAllText(logPath,
                $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {ex}\n\n");
        }
        catch
        {
            // Sem log, pelo menos a caixa de erro abaixo aparece.
        }

        try
        {
            MessageBox.Show(
                $"O LimpadorTurbo encontrou um erro:\n\n{ex.Message}\n\nDetalhes em LimpadorTurbo-erro.log, na pasta do exe.",
                "LimpadorTurbo", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        catch
        {
            // Nada mais a fazer.
        }
    }
}
