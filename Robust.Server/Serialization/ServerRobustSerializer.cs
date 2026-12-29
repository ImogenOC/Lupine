using NetSerializer;
using Robust.Shared.Serialization;

namespace Robust.Server.Serialization;

internal sealed partial class ServerRobustSerializer : RobustSerializer
{
    // Lupine: who sends maps to everyone.
    protected override ITypeSerializer[] GetExtraTypeSerializers() => [new NetTileArraySerializer()];
}
