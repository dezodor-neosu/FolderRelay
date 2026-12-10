namespace FolderRelay;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        ApplicationConfiguration.Initialize();
        try
        {
            var directory = AppContext.BaseDirectory;
            var store = new Store(Path.Combine(directory, "FolderRelay-data"));
            Directory.CreateDirectory(store.Path);
            Paths.CheckDirectoryChain(store.Path);
            using var instance = new FileStream(Path.Combine(store.Path, "app.lock"),
                FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            Application.Run(new MainForm(store, new Engine(store, directory)));
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Не удалось открыть приложение. Проверьте, что папка доступна для записи и эта копия Folder Relay ещё не запущена.\n\n{ex.Message}",
                "Folder Relay", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }
}

