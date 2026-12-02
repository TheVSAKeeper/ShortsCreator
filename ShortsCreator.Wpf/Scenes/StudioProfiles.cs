namespace ShortsCreator.Wpf.Scenes;

internal static class StudioProfiles
{
    public static ShortsProfile Default(string name = "Новая сцена") => new()
    {
        SchemaVersion = 1,
        Format = "shorts-profile",
        Name = name,
        SourceWidth = 1920,
        SourceHeight = 1080,
        OutputWidth = 1080,
        OutputHeight = 1920,
        Layers =
        [
            new() { Id = "game", Name = "Игра", Crop = new(558, 112, 804, 968), Layout = new(0, 620, 1080, 1300), Vignette = true },
            new() { Id = "camera", Name = "Камера", Crop = new(48, 628, 220, 180), Layout = new(148, 28, 480, 300),
                BorderWidth = 3, BorderColor = "#FFFFFF99" },
            new() { Id = "health", Name = "Здоровье", Crop = new(12, 0, 164, 244), Layout = new(712, 28, 216, 300),
                BorderWidth = 3, BorderColor = "#FFFFFF99" },
            new() { Id = "inventory", Name = "Инвентарь", Crop = new(570, 0, 898, 112), Layout = new(0, 506, 1080, 124) },
        ],
        Caption = new() { Y = 350 },
    };
}
