using System;
using System.Globalization;
using System.Linq;
using System.Reflection;

namespace Robust.Shared;

/// <summary>
/// Lupine: which build this is, compiled in from <c>MSBuild/Lupine.Version.props</c>.
/// </summary>
internal static class LupineVersion
{
    /// <summary>For example <c>lupine-299.2.4-1</c>.</summary>
    public static readonly string Build = Read("LupineBuild");

    public static readonly ushort Protocol = ushort.Parse(Read("LupineProtocol"), CultureInfo.InvariantCulture);

    /// <summary>The oldest protocol this build works with on the other side.</summary>
    public static readonly ushort MinProtocol = ushort.Parse(Read("LupineMinProtocol"), CultureInfo.InvariantCulture);

    /// <summary>Whether this build works with one that has the given protocols.</summary>
    public static bool IsCompatible(ushort protocol, ushort minProtocol)
    {
        return protocol >= MinProtocol && minProtocol <= Protocol;
    }

    private static string Read(string key)
    {
        return typeof(LupineVersion).Assembly
                   .GetCustomAttributes<AssemblyMetadataAttribute>()
                   .FirstOrDefault(attribute => attribute.Key == key)
                   ?.Value
               ?? throw new InvalidOperationException($"Robust.Shared was built without {key}.");
    }
}
