using System.Text;
using StoneText.App.Bootstrap;

namespace StoneText.App.Persistence;

/// <summary>
/// File traffic for the Settings configuration buttons. Export writes the current record as a
/// schema-8 document with an empty <c>data_root</c>, so the file is portable to another install.
/// Import reads a file and hands it to <see cref="ConfigStore.Import"/>; the strict validator runs
/// when the merged record is saved, never here. Every read, write, and JSON failure names the
/// picked path.
/// </summary>
internal static class ConfigExchange
{
    public static string ExportJson(AppConfig config) =>
        ConfigStore.Serialize(config with { DataRoot = "" });

    public static void Export(AppConfig config, string path)
    {
        string json = ExportJson(config);
        try
        {
            AtomicFile.WriteAllBytesAtomic(path, Encoding.UTF8.GetBytes(json + "\n"), overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new BootstrapFailedException(
                $"{path}: the configuration file could not be written ({ex.Message})");
        }
    }

    public static ConfigImport Import(string path, AppConfig current)
    {
        string json;
        try
        {
            json = File.ReadAllText(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new BootstrapFailedException(
                $"{path}: the configuration file could not be read ({ex.Message})");
        }

        try
        {
            return ConfigStore.Import(json, current);
        }
        catch (BootstrapFailedException failure)
        {
            throw new BootstrapFailedException($"{path}: {failure.Message}");
        }
    }
}
