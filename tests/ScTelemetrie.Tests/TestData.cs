using ScTelemetrie.Core.Schema;

namespace ScTelemetrie.Tests;

internal static class TestData
{
    // The schemas come from StarCitizen.exe and belong to CIG. They only exist locally
    // in Fixtures/game (not in the repository, see DEVELOPMENT.md). If they are missing, the tests are skipped.
    private static string GameDir => Path.Combine(AppContext.BaseDirectory, "Fixtures", "game");

    public static readonly string[] GameFiles =
        ["live-13220821.desc", "ptu-13248297.desc", "ptu-13260598.desc", "ptu-13273298.desc"];

    public static bool HasGameSchemas => GameFiles.All(f => File.Exists(GameFile(f)));

    public const string NoGameSchemas = "Game schemas missing in tests/ScTelemetrie.Tests/Fixtures/game (see DEVELOPMENT.md)";

    public static string GameFile(string name) => Path.Combine(GameDir, name);

    /// <summary>Schema from PTU 5.0 (build 13248297), extracted from StarCitizen.exe with the C# extractor.</summary>
    public static TelemetrySchema Ptu => _ptu ??= TelemetrySchema.Load(File.ReadAllBytes(GameFile("ptu-13248297.desc")));

    /// <summary>Schema from LIVE 4.10 (build 13220821).</summary>
    public static TelemetrySchema Live => _live ??= TelemetrySchema.Load(File.ReadAllBytes(GameFile("live-13220821.desc")));

    private static TelemetrySchema? _ptu, _live;

    /// <summary>
    /// Optional: a real exe for the extractor test. Environment variable SCT_TEST_EXE (path)
    /// and SCT_TEST_REF (FileDescriptorSet from another extractor, for comparison).
    /// </summary>
    public static string? ExePath => Environment.GetEnvironmentVariable("SCT_TEST_EXE");
    public static string? RefPath => Environment.GetEnvironmentVariable("SCT_TEST_REF");
}

/// <summary>Test that needs the game schemas from Fixtures/game; skipped without them.</summary>
public sealed class GameFactAttribute : FactAttribute
{
    public GameFactAttribute()
    {
        if (!TestData.HasGameSchemas) Skip = TestData.NoGameSchemas;
    }
}

/// <summary>Like <see cref="GameFactAttribute"/>, for tests with parameters.</summary>
public sealed class GameTheoryAttribute : TheoryAttribute
{
    public GameTheoryAttribute()
    {
        if (!TestData.HasGameSchemas) Skip = TestData.NoGameSchemas;
    }
}
