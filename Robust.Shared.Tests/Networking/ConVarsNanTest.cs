using System.Numerics;
using NUnit.Framework;
using Robust.Shared.GameObjects;
using Robust.Shared.Input;
using Robust.Shared.Map;
using Robust.Shared.Network.Messages;
using Robust.Shared.Serialization;
using Robust.Shared.Timing;

namespace Robust.Shared.Tests.Networking;

/// <summary>
/// Lupine: a replicated setting follows the serializer's rule for NaN, though it isn't read through it.
/// </summary>
[TestFixture, TestOf(typeof(MsgConVars)), NonParallelizable]
internal sealed class ConVarsNanTest
{
    [Test]
    [TestCase(SerializerFloatFlags.None, float.NaN, double.NaN)]
    [TestCase(SerializerFloatFlags.RemoveReadNan, 0f, 0d)]
    public void NanIsReadAsTheSerializerWould(SerializerFloatFlags flags, float single, double @double)
    {
        MsgConVars? received = null;
        using var harness = new ServerNetManagerHarness();
        harness.FloatFlags = flags;
        harness.Server.RegisterNetMessage<MsgConVars>(message => received = message);
        harness.ConnectAndLogin();

        harness.Send(new MsgConVars
        {
            NetworkedVars = [("a", float.NaN), ("b", double.NaN), ("c", 1.5f), ("d", 2)],
        });
        harness.PumpUntil(() => received != null, "the message never arrived");

        Assert.That(received!.NetworkedVars.Select(v => v.value),
            Is.EqualTo(new object[] { single, @double, 1.5f, 2 }));
    }

    /// <summary>The same for input commands, which write their coordinates themselves.</summary>
    [Test]
    [TestCase(SerializerFloatFlags.None, float.NaN)]
    [TestCase(SerializerFloatFlags.RemoveReadNan, 0f)]
    public void NanInInputIsReadAsTheSerializerWould(SerializerFloatFlags flags, float expected)
    {
        MsgInputCmds? received = null;
        using var harness = new ServerNetManagerHarness();
        harness.FloatFlags = flags;
        harness.Server.RegisterNetMessage<MsgInputCmds>(message => received = message);
        harness.ConnectAndLogin();

        // The second repeats the coordinates of the first, which is sent as a flag.
        var coordinates = new NetCoordinates(new NetEntity(5), new Vector2(float.NaN, 3));
        var screen = new ScreenCoordinates(2.5f, float.NaN, new WindowId(1));
        harness.Send(new MsgInputCmds { Commands = [Command(1), Command(2)] });
        harness.PumpUntil(() => received != null, "the message never arrived");

        Assert.That(received!.Commands, Has.Count.EqualTo(2));
        foreach (var command in received.Commands.Cast<FullInputCmdMessage>())
        {
            Assert.That(command.Coordinates.Position, Is.EqualTo(new Vector2(expected, 3)));
            Assert.That(command.ScreenCoordinates.Position, Is.EqualTo(new Vector2(2.5f, expected)));
        }

        FullInputCmdMessage Command(uint sequence)
        {
            return new FullInputCmdMessage(new GameTick(10), 0, new KeyFunctionId(1), BoundKeyState.Down, coordinates, screen, NetEntity.Invalid)
            {
                InputSequence = sequence,
            };
        }
    }
}
