using NUnit.Framework;
using Robust.Shared.Network.Messages;
using Robust.Shared.Serialization;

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
}
