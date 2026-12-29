using System.Linq;
using Moq;
using NUnit.Framework;
using Robust.Shared;
using Robust.Shared.Configuration;
using Robust.Shared.Log;
using Robust.Shared.Timing;

namespace Robust.UnitTesting.Shared.Configuration;

/// <summary>
/// Lupine: settings that shared code reads but only a server has. On a client they would end up in the player's config,
/// and an official client can't play back a replay that names one of them.
/// </summary>
[TestFixture]
internal sealed class ServerOnlyPhysicsCVarsTest
{
    private static readonly CVarDef[] Settings =
    [
        CVars.PhysicsBroadphaseMargin,
        CVars.PhysicsTraversalTileFastPath,
        CVars.PhysicsAwakeContacts,
        CVars.PhysicsTreeRefit,
        CVars.LookupSkipContained,
        CVars.PhysicsSleepPausedBodies,
        CVars.PhysicsPreciseRootPositions,
        CVars.PhysicsPreciseContacts,
        CVars.MapAnchoredSwapRemove,
        CVars.NetParallelDecrypt,
        CVars.NetParallelDecryptMin,
        CVars.NetBroadcastSerializeOnce,
    ];

    [Test]
    public void OnlyTheServerHasThem([Values] bool isServer)
    {
        var log = new Mock<ILogManager>();
        log.Setup(l => l.GetSawmill(It.IsAny<string>())).Returns(new Mock<ISawmill>().Object);
        var cfg = MockInterfaces.MakeConfigurationManager(
            new Mock<IGameTiming>().Object,
            log.Object,
            isServer,
            [typeof(CVars)]);

        Assert.Multiple(() =>
        {
            foreach (var setting in Settings)
            {
                Assert.That(cfg.IsCVarRegistered(setting.Name), Is.EqualTo(isServer), setting.Name);
                Assert.That(setting.Flags & CVar.REPLICATED, Is.EqualTo(CVar.NONE), setting.Name);
            }
        });
    }
}
