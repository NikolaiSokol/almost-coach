namespace AlmostCoach.Desktop.Model;

public sealed class GarageSetupPreference(string folder)
{
    private readonly string path = Path.Combine(folder, "garage61-setup.txt");

    public GarageClient.Setup Load()
    {
        try
        {
            return File.ReadAllText(path).Trim() switch
            {
                nameof(GarageClient.Setup.Fixed) => GarageClient.Setup.Fixed,
                nameof(GarageClient.Setup.Open) => GarageClient.Setup.Open,
                _ => GarageClient.Setup.All
            };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return GarageClient.Setup.All;
        }
    }

    public bool Save(GarageClient.Setup setup)
    {
        try
        {
            Directory.CreateDirectory(folder);
            File.WriteAllText(path, setup.ToString());
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
