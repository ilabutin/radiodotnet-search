namespace RadioDotNet.Search.Tests;

public sealed class ArchiveFixture : IDisposable
{
    public string Directory { get; } = Path.Combine(Path.GetTempPath(), "radiodotnet-test-" + Guid.NewGuid().ToString("N"));
    public string Index => Path.Combine(Directory, "index.sqlite3");
    public SearchEngine Engine => new(Index);

    public ArchiveFixture()
    {
        SearchIndex.Build([
            new Episode(1, "Оптимизация приложений")
            {
                Date = "2024-01-01", Home = "https://example.org/episode",
                Video = "https://www.youtube.com/watch?v=example", HasMetadata = true,
                Topics = [new(60, "Сборщик мусора", ["https://example.org/gc"]),
                          new(180, "Native AOT", ["https://example.org/aot"])],
                Segments = [new(10, 15, "А", "Начинаем наш выпуск"),
                    new(65, 70, "А", "Поговорим о сборщиках мусора и памяти"),
                    new(72, 78, "Б", "Память освобождается автоматически"),
                    new(90, 97, "А", "Сборщик мусора оптимизирует паузы"),
                    new(185, 190, "Б", "Компиляция Native AOT работает с .NET и C#"),
                    new(191, 195, "А", "Бенчмаркдотнет помогает измерять")]
            },
            new Episode(2, "Новости")
            {
                HasMetadata = true, Topics = [new(30, "Native AOT", ["https://example.org/aot2"])]
            },
            new Episode(3, "RadioDotNet №3") { Segments = [new(100, 110, "", "Обсуждаем Native AOT")] },
            new Episode(4, "F# и C++") { Segments = [new(1, 5, "", "Разные языки программирования")] }
        ], Index);
    }

    public void Dispose() => System.IO.Directory.Delete(Directory, true);
}
