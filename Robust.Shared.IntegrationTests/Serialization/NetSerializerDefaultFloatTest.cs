using System.Numerics;
using JetBrains.Annotations;
using NUnit.Framework;
using Robust.Shared.GameObjects;
using Robust.Shared.IoC;
using Robust.Shared.Map;
using Robust.Shared.Maths;
using Robust.Shared.Serialization;
using Robust.UnitTesting.Shared;

namespace Robust.Shared.IntegrationTests.Serialization;

[Serializable, NetSerializable]
[UsedImplicitly(Reason = "Needed so RobustSerializer is guaranteed to pick up on the unsafe types.")]
internal sealed class MakeTheseSerializable
{
#pragma warning disable CS0649
    public UnsafeFloat Single;
    public UnsafeDouble Double;
    public UnsafeHalf Half;
    public Half SafeHalf;
#pragma warning restore CS0649
}

/// <summary>
/// Tests the serialization behavior of float types when <see cref="IRobustSerializer"/> is *not* set to do anything special.
/// Tests both primitives and Robust's "Unsafe" variants.
/// </summary>
[TestFixture, TestOf(typeof(RobustSerializer)), TestOf(typeof(NetUnsafeFloatSerializer))]
internal sealed class NetSerializerDefaultFloatTest : OurRobustUnitTest
{
    private IRobustSerializer _serializer = null!;

    [OneTimeSetUp]
    public void Setup()
    {
        _serializer = IoCManager.Resolve<IRobustSerializer>();
        _serializer.Initialize();
    }

    internal static readonly TestCaseData[] PassThroughFloatTests =
    [
        new TestCaseData(0.0).Returns(0.0),
        new TestCaseData(1.0).Returns(1.0),
        new TestCaseData(double.NaN).Returns(double.NaN),
        new TestCaseData(double.PositiveInfinity).Returns(double.PositiveInfinity),
    ];

    [TestCaseSource(nameof(PassThroughFloatTests))]
    public double TestSingle(double input)
    {
        var ms = new MemoryStream();
        _serializer.Serialize(ms, (float)input);

        ms.Position = 0;

        return _serializer.Deserialize<float>(ms);
    }

    [TestCaseSource(nameof(PassThroughFloatTests))]
    public double TestUnsafeSingle(double input)
    {
        var ms = new MemoryStream();
        _serializer.Serialize(ms, (UnsafeFloat)input);

        ms.Position = 0;

        return _serializer.Deserialize<UnsafeFloat>(ms);
    }

    [TestCaseSource(nameof(PassThroughFloatTests))]
    public double TestDouble(double input)
    {
        var ms = new MemoryStream();
        _serializer.Serialize(ms, input);

        ms.Position = 0;

        return _serializer.Deserialize<double>(ms);
    }

    [TestCaseSource(nameof(PassThroughFloatTests))]
    public double TestUnsafeDouble(double input)
    {
        var ms = new MemoryStream();
        _serializer.Serialize(ms, (UnsafeDouble)input);

        ms.Position = 0;

        return _serializer.Deserialize<UnsafeDouble>(ms);
    }

    [TestCaseSource(nameof(PassThroughFloatTests))]
    public double TestHalf(double input)
    {
        var ms = new MemoryStream();
        _serializer.Serialize(ms, (Half)input);

        ms.Position = 0;

        return (double)_serializer.Deserialize<Half>(ms);
    }

    [TestCaseSource(nameof(PassThroughFloatTests))]
    public double TestUnsafeHalf(double input)
    {
        var ms = new MemoryStream();
        _serializer.Serialize(ms, (UnsafeHalf)(Half)input);

        ms.Position = 0;

        return (double)(Half)_serializer.Deserialize<UnsafeHalf>(ms);
    }

    [Test]
    public void TestVector()
    {
        var ms = new MemoryStream();
        _serializer.Serialize(ms, new Vector2(1, float.NaN));

        ms.Position = 0;

        Assert.That(_serializer.Deserialize<Vector2>(ms), Is.EqualTo(new Vector2(1, float.NaN)));
    }
}

/// <summary>
/// Tests the serialization behavior of float types when <see cref="IRobustSerializer"/> is set to remove NaNs on read.
/// Tests both primitives and Robust's "Unsafe" variants.
/// </summary>
[TestFixture]
[TestOf(typeof(RobustSerializer)), TestOf(typeof(NetUnsafeFloatSerializer)), TestOf(typeof(NetSafeFloatSerializer))]
internal sealed class NetSerializerSafeFloatTest : OurRobustUnitTest
{
    private IRobustSerializer _serializer = default!;

    [OneTimeSetUp]
    public void Setup()
    {
        _serializer = IoCManager.Resolve<IRobustSerializer>();
        _serializer.FloatFlags = SerializerFloatFlags.RemoveReadNan;
        _serializer.Initialize();
    }

    internal static readonly TestCaseData[] SafeFloatTests =
    [
        new TestCaseData(0.0).Returns(0.0),
        new TestCaseData(1.0).Returns(1.0),
        new TestCaseData(double.NaN).Returns(0.0),
        new TestCaseData(double.PositiveInfinity).Returns(double.PositiveInfinity),
    ];

    [TestCaseSource(nameof(SafeFloatTests))]
    public double TestSingle(double input)
    {
        var ms = new MemoryStream();
        _serializer.Serialize(ms, (float)input);

        ms.Position = 0;

        return _serializer.Deserialize<float>(ms);
    }

    [TestCaseSource(typeof(NetSerializerDefaultFloatTest), nameof(NetSerializerDefaultFloatTest.PassThroughFloatTests))]
    public double TestUnsafeSingle(double input)
    {
        var ms = new MemoryStream();
        _serializer.Serialize(ms, (UnsafeFloat)input);

        ms.Position = 0;

        return _serializer.Deserialize<UnsafeFloat>(ms);
    }

    [TestCaseSource(nameof(SafeFloatTests))]
    public double TestDouble(double input)
    {
        var ms = new MemoryStream();
        _serializer.Serialize(ms, input);

        ms.Position = 0;

        return _serializer.Deserialize<double>(ms);
    }

    [TestCaseSource(typeof(NetSerializerDefaultFloatTest), nameof(NetSerializerDefaultFloatTest.PassThroughFloatTests))]
    public double TestUnsafeDouble(double input)
    {
        var ms = new MemoryStream();
        _serializer.Serialize(ms, (UnsafeDouble)input);

        ms.Position = 0;

        return _serializer.Deserialize<UnsafeDouble>(ms);
    }


    [TestCaseSource(nameof(SafeFloatTests))]
    public double TestHalf(double input)
    {
        var ms = new MemoryStream();
        _serializer.Serialize(ms, (Half)input);

        ms.Position = 0;

        return (double)_serializer.Deserialize<Half>(ms);
    }

    [TestCaseSource(typeof(NetSerializerDefaultFloatTest), nameof(NetSerializerDefaultFloatTest.PassThroughFloatTests))]
    public double TestUnsafeHalf(double input)
    {
        var ms = new MemoryStream();
        _serializer.Serialize(ms, (UnsafeHalf)(Half)input);

        ms.Position = 0;

        return (double)(Half)_serializer.Deserialize<UnsafeHalf>(ms);
    }

    /// <summary>
    /// Lupine: vectors, and the coordinates made of them, lose their NaN components and nothing else.
    /// </summary>
    [Test]
    public void TestVectors()
    {
        Assert.Multiple(() =>
        {
            Assert.That(RoundTrip(new Vector2(1, float.NaN)), Is.EqualTo(new Vector2(1, 0)));
            Assert.That(RoundTrip(new Vector2(-2.5f, float.PositiveInfinity)),
                Is.EqualTo(new Vector2(-2.5f, float.PositiveInfinity)));
            Assert.That(RoundTrip(new NetCoordinates(new NetEntity(5), new Vector2(float.NaN, 3))),
                Is.EqualTo(new NetCoordinates(new NetEntity(5), new Vector2(0, 3))));
            Assert.That(RoundTrip(new ScreenCoordinates(float.NaN, 4, new WindowId(1))),
                Is.EqualTo(new ScreenCoordinates(0, 4, new WindowId(1))));
        });
    }


    private T RoundTrip<T>(T value) where T : notnull
    {
        var ms = new MemoryStream();
        _serializer.Serialize(ms, value);
        ms.Position = 0;
        return _serializer.Deserialize<T>(ms);
    }
}