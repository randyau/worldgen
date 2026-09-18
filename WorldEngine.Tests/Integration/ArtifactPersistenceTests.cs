using FluentAssertions;
using WorldEngine.Sim.Core;
using WorldEngine.Sim.Entities.Artifacts;
using WorldEngine.Sim.Persistence;
using WorldEngine.Tests.Helpers;

namespace WorldEngine.Tests.Integration;

/// <summary>
/// M17 — artifacts (M5) were never persisted before this; a round-trip through save/load must
/// preserve ownership, quality, and the M17 17.2 ruin-origin provenance fields.
/// </summary>
public class ArtifactPersistenceTests : IDisposable
{
    private readonly string _saveDir = Path.Combine(Path.GetTempPath(), $"artifact_save_test_{Guid.NewGuid():N}");

    public void Dispose() => WorldStateSaver.DeleteSave(_saveDir);

    [Fact]
    public void CharacterOwnedArtifact_RoundTripsThroughSaveLoad()
    {
        var world = WorldTestHelper.CreateSmallWorld(seed: 5);
        var simCfg = TestSimConfig.Default();

        var artifact = ArtifactRegistry.Create(world, "Sunblade", ArtifactCategory.Weapon,
            year: 10, creatorId: 42, creatorName: "Smith", origin: "masterwork", quality: 0.85f,
            owner: ArtifactOwner.OfCharacter(new EntityId(42)));

        WorldStateSaver.Save(world, _saveDir, simCfg);
        var loaded = WorldStateSaver.Load(_saveDir, simCfg);

        loaded.Artifacts.Should().ContainKey(artifact.Id);
        var restored = loaded.Artifacts[artifact.Id];
        restored.Name.Should().Be("Sunblade");
        restored.Category.Should().Be(ArtifactCategory.Weapon);
        restored.Quality.Should().BeApproximately(0.85f, 0.001f);
        restored.Owner.Kind.Should().Be(ArtifactOwnerKind.Character);
        restored.Owner.CharacterId.Should().Be(42);
    }

    [Fact]
    public void RuinLostArtifact_RoundTripsTileAndProvenance()
    {
        var world = WorldTestHelper.CreateSmallWorld(seed: 5);
        var simCfg = TestSimConfig.Default();
        var tile = new TileCoord(3, 4);

        var artifact = ArtifactRegistry.Create(world, "Heirloom Blade", ArtifactCategory.Weapon,
            year: 1, creatorId: 0, creatorName: "Anon", origin: "battle", quality: 0.9f,
            owner: new ArtifactOwner(ArtifactOwnerKind.Lost, 0, tile));
        world.Artifacts[artifact.Id] = artifact with
        {
            RuinOriginSettlementName = "Oldtown",
            RuinOriginCivId = 7,
            RuinOriginYear = 100,
        };

        WorldStateSaver.Save(world, _saveDir, simCfg);
        var loaded = WorldStateSaver.Load(_saveDir, simCfg);

        var restored = loaded.Artifacts[artifact.Id];
        restored.Owner.Kind.Should().Be(ArtifactOwnerKind.Lost);
        restored.Owner.SettlementTile.Should().Be(tile);
        restored.RuinOriginSettlementName.Should().Be("Oldtown");
        restored.RuinOriginCivId.Should().Be(7);
        restored.RuinOriginYear.Should().Be(100);
    }

    [Fact]
    public void GenericLostSentinel_RoundTripsWithoutColliding()
    {
        var world = WorldTestHelper.CreateSmallWorld(seed: 5);
        var simCfg = TestSimConfig.Default();

        var artifact = ArtifactRegistry.Create(world, "Orphaned Ring", ArtifactCategory.Jewelry,
            year: 1, creatorId: 0, creatorName: "Anon", origin: "inheritance", quality: 0.5f,
            owner: ArtifactOwner.Lost);

        WorldStateSaver.Save(world, _saveDir, simCfg);
        var loaded = WorldStateSaver.Load(_saveDir, simCfg);

        var restored = loaded.Artifacts[artifact.Id];
        restored.Owner.SettlementTile.Should().Be(new TileCoord(-1, -1));
        ArtifactRegistry.LostAt(loaded, new TileCoord(0, 0)).Should().NotContain(a => a.Id == artifact.Id);
    }
}
