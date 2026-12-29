using System.Collections.Generic;
using System.Threading.Tasks;
using BenchmarkDotNet.Attributes;
using Robust.Shared;
using Robust.Shared.Analyzers;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Maths;
using Robust.Shared.Serialization;
using Robust.Shared.Timing;
using Robust.UnitTesting;

namespace Robust.Benchmarks.GameStates;

/// <summary>
/// The tiles of a planet: sent whole to someone who joins, and one changed chunk of it sent to everyone.
/// </summary>
[Virtual, MemoryDiagnoser]
public class MapStateBenchmark
{
    private readonly Host _host = new();
    private RobustIntegrationTest.ServerIntegrationInstance _server = default!;
    private IEntityManager _entMan = default!;
    private SharedMapSystem _maps = default!;
    private IRobustSerializer _serializer = default!;
    private EntityUid _map;
    private MapGridComponent _grid = default!;
    private GameTick _acked;

    /// <summary>Chunks of 16 by 16 tiles. All worlds of a Wolfgate round are thought to have 7,500 to 15,000.</summary>
    [Params(1_000, 10_000)]
    public int Chunks;

    /// <summary>Players who need the same change.</summary>
    [Params(160)]
    public int Players;

    [GlobalSetup]
    public void GlobalSetup() => Setup().GetAwaiter().GetResult();

    private async Task Setup()
    {
        ProgramShared.PathOffset = "../../../../"; // From where BenchmarkDotNet runs it.
        _server = _host.Start(new RobustIntegrationTest.ServerIntegrationOptions());
        await _server.WaitIdleAsync();
        _entMan = _server.EntMan;
        _maps = _server.System<SharedMapSystem>();
        _serializer = _server.ResolveDependency<IRobustSerializer>();

        await _server.WaitPost(() =>
        {
            var random = new System.Random(1229);
            _map = _maps.CreateMap();
            _grid = _entMan.EnsureComponent<MapGridComponent>(_map);
            var tiles = new List<(Vector2i, Tile)>();
            for (var chunk = 0; chunk < Chunks; chunk++)
            {
                var origin = new Vector2i(chunk % 100, chunk / 100) * 16;
                for (var x = 0; x < 16; x++)
                {
                    for (var y = 0; y < 16; y++)
                    {
                        tiles.Add((origin + new Vector2i(x, y), new Tile(random.Next(1, 4000), 0, (byte) random.Next(8))));
                    }
                }
            }

            _maps.SetTiles(_map, _grid, tiles);
        });

        // Longer than SharedMapSystem.RecentChunkTicks, or every chunk would count as a recent one.
        await _server.WaitRunTicks(20);

        // One chunk changes after everyone has the rest.
        _acked = _server.Timing.CurTick;
        await _server.WaitRunTicks(1);
        await _server.WaitPost(() => _maps.SetTile(_map, _grid, new Vector2i(3, 3), new Tile(4001)));
    }

    /// <summary>A joining player's state of the map, built and serialised.</summary>
    [Benchmark]
    public long FullState() => Send(GameTick.Zero, 1);

    /// <summary>The changed chunk, built and serialised for every player.</summary>
    [Benchmark]
    public long OneChangedChunk() => Send(_acked, Players);

    private long Send(GameTick from, int count)
    {
        var length = 0L;
        _server.WaitPost(() =>
        {
            _maps.BeginStates();
            for (var i = 0; i < count; i++)
            {
                var state = _entMan.GetComponentState(_entMan.EventBus, _grid, null, from)!;
                using var stream = RobustMemoryManager.GetMemoryStream();
                _serializer.Serialize(stream, state);
                length += stream.Length;
            }

            _maps.EndStates();
        }).GetAwaiter().GetResult();
        return length;
    }

    private sealed class Host : RobustIntegrationTest
    {
        public ServerIntegrationInstance Start(ServerIntegrationOptions options)
        {
            options.Pool = false;
            return StartServer(options);
        }
    }
}
