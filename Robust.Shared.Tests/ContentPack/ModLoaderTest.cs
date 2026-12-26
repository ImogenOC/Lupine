using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using Moq;
using NUnit.Framework;
using Robust.Shared.ContentPack;
using Robust.Shared.IoC;
using Robust.Shared.Log;
using Robust.Shared.Reflection;
using Robust.Shared.Utility;

namespace Robust.Shared.Tests.ContentPack;

/// <summary>Lupine: loading checked modules with and without a load context.</summary>
[TestFixture]
[Parallelizable(ParallelScope.All)]
[TestOf(typeof(ModLoader))]
internal sealed class ModLoaderTest
{
    private const string Namespace = "Content.Test";

    private string _directory = default!;

    [OneTimeSetUp]
    public void Setup()
    {
        _directory = Directory.CreateTempSubdirectory("ModLoaderTest").FullName;
    }

    [OneTimeTearDown]
    public void TearDown()
    {
        try
        {
            Directory.Delete(_directory, true);
        }
        catch (Exception e) when (e is UnauthorizedAccessException or IOException)
        {
            // Windows keeps the files of loaded assemblies until the process ends.
        }
    }

    /// <summary>A content assembly has to find the others that were loaded, not a second copy of them.</summary>
    [Test]
    public void ModulesShareTypes([Values] bool sandbox, [Values] bool loadContext)
    {
        var (shared, client) = (NewName(), NewName());
        var directory = NewDirectory();
        Write(directory, shared, "Base");
        Write(directory, client, "Derived", (shared, "Base"));

        var loader = MakeLoader(directory, sandbox, loadContext);
        Assert.That(loader.TryLoadModulesFrom(ResPath.Root, "Content."), Is.True);

        var derived = loader.GetAssembly(client).GetType($"{Namespace}.Derived", true)!;
        var @base = loader.GetAssembly(shared).GetType($"{Namespace}.Base", true)!;
        Assert.That(derived.BaseType, Is.SameAs(@base));
    }

    [Test]
    public void SingleAssemblyLoads([Values] bool loadContext)
    {
        var name = NewName();
        var directory = NewDirectory();
        var path = Write(directory, name, "Type");

        var loader = MakeLoader(directory, sandbox: true, loadContext);
        loader.LoadGameAssembly(path);

        Assert.That(loader.GetAssembly(name).GetType($"{Namespace}.Type"), Is.Not.Null);
    }

    /// <summary>What was checked is not what the process has loaded under that name.</summary>
    [Test]
    public void OtherFileWithSameNameRefused()
    {
        var name = NewName();
        var first = NewDirectory();
        var second = NewDirectory();
        Write(first, name, "First");
        var path = Write(second, name, "Second");

        Assert.That(MakeLoader(first, true, false).TryLoadModulesFrom(ResPath.Root, "Content."), Is.True);

        var loader = MakeLoader(second, true, false);
        Assert.That(loader.TryLoadModulesFrom(ResPath.Root, "Content."), Is.False);
        Assert.That(() => loader.LoadGameAssembly(path), Throws.Exception);
        Assert.That(loader.LoadedModules, Is.Empty);
    }

    /// <summary>
    /// The file was replaced after the process loaded it, as can happen to the assembly with the entry point.
    /// </summary>
    [Test]
    public void ReplacedFileRefused()
    {
        var name = NewName();
        var directory = NewDirectory();
        var path = Write(directory, name, "First");
        var loaded = Assembly.LoadFrom(path);

        File.Move(path, path + ".old");
        Write(directory, name, "Second");

        var loader = MakeLoader(directory, true, false);
        Assert.That(loader.TryLoadModulesFrom(ResPath.Root, "Content."), Is.False);
        Assert.That(loader.LoadedModules, Is.Empty);

        File.Delete(path);
        File.Move(path + ".old", path);

        loader = MakeLoader(directory, true, false);
        Assert.That(loader.TryLoadModulesFrom(ResPath.Root, "Content."), Is.True);
        Assert.That(loader.GetAssembly(name), Is.SameAs(loaded));
    }

    [Test]
    public void BadAssemblyRefused([Values] bool loadContext)
    {
        var name = NewName();
        var directory = NewDirectory();
        var path = Write(directory, name, "Type", ("System.Runtime", "System.IO.FileStream"));

        var loader = MakeLoader(directory, true, loadContext);
        Assert.That(() => loader.TryLoadModulesFrom(ResPath.Root, "Content."), Throws.Exception);
        Assert.That(() => loader.LoadGameAssembly(path), Throws.TypeOf<TypeCheckFailedException>());
        Assert.That(loader.LoadedModules, Is.Empty);
    }

    /// <summary>The file can't be changed after it was read for the check, and can be again once it is loaded.</summary>
    [Test]
    [Platform("Win")]
    public void FileHeldWhileChecked()
    {
        var name = NewName();
        var directory = NewDirectory();
        var path = Write(directory, name, "Type");

        Exception? write = null;
        Exception? move = null;
        var checks = 0;
        var loader = MakeLoader(directory, true, false, () =>
        {
            checks++;
            write = Try(() => File.WriteAllBytes(path, [0]));
            move = Try(() => File.Move(path, path + ".old"));
        });

        Assert.That(loader.TryLoadModulesFrom(ResPath.Root, "Content."), Is.True);
        Assert.Multiple(() =>
        {
            Assert.That(checks, Is.Not.Zero);
            Assert.That(write, Is.InstanceOf<IOException>());
            Assert.That(move, Is.InstanceOf<IOException>());
            Assert.That(() => File.Move(path, path + ".old"), Throws.Nothing);
        });
    }

    private static Exception? Try(Action action)
    {
        try
        {
            action();
            return null;
        }
        catch (Exception e)
        {
            return e;
        }
    }

    private static string NewName() => $"Content.ModLoaderTest{Guid.NewGuid():N}";

    private string NewDirectory() => Directory.CreateDirectory(Path.Combine(_directory, Guid.NewGuid().ToString("N"))).FullName;

    /// <param name="onCheck">Run while assemblies are being checked.</param>
    private static ModLoader MakeLoader(string directory, bool sandbox, bool loadContext, Action? onCheck = null)
    {
        var res = new Mock<IResourceManagerInternal>();
        res.Setup(r => r.ContentFindRelativeFiles(It.IsAny<ResPath>()))
            .Returns(() => Directory.GetFiles(directory).Select(f => new ResPath(Path.GetFileName(f))).ToArray());
        res.Setup(r => r.ContentFileRead(It.IsAny<ResPath>()))
            .Returns((ResPath path) => File.OpenRead(Path.Combine(directory, path.Filename)));
        var disk = "";
        res.Setup(r => r.TryGetDiskFilePath(It.IsAny<ResPath>(), out disk))
            .Callback(new DiskPathCallback((ResPath path, out string? diskPath) => diskPath = Path.Combine(directory, path.Filename)))
            .Returns(true);

        var sawmill = new Mock<ISawmill>();
        var checkSawmill = new Mock<ISawmill>();
        checkSawmill.Setup(s => s.Debug("Checking assembly...")).Callback(() => onCheck?.Invoke());
        var log = new Mock<ILogManager>();
        log.Setup(l => l.GetSawmill(It.IsAny<string>()))
            .Returns((string name) => name == "res.typecheck" ? checkSawmill.Object : sawmill.Object);

        var deps = new DependencyCollection();
        deps.RegisterInstance<IResourceManagerInternal>(res.Object);
        deps.RegisterInstance<ILogManager>(log.Object);
        deps.RegisterInstance<IReflectionManager>(new Mock<IReflectionManager>().Object);
        deps.Register<ModLoader>();
        deps.BuildGraph();

        var loader = deps.Resolve<ModLoader>();
        loader.SetUseLoadContext(loadContext);
        loader.SetEnableSandboxing(sandbox);
        return loader;
    }

    private delegate void DiskPathCallback(ResPath path, out string? diskPath);

    /// <summary>Writes an assembly with one class.</summary>
    private static string Write(string directory, string name, string type, (string Assembly, string Type)? parent = null)
    {
        var metadata = new MetadataBuilder();
        metadata.AddModule(0, metadata.GetOrAddString($"{name}.dll"), metadata.GetOrAddGuid(Guid.NewGuid()), default, default);
        metadata.AddAssembly(metadata.GetOrAddString(name), new Version(1, 0, 0, 0), default, default, 0, AssemblyHashAlgorithm.None);

        var (assembly, parentName) = parent ?? ("System.Runtime", "System.Object");
        var reference = metadata.AddAssemblyReference(metadata.GetOrAddString(assembly), new Version(1, 0, 0, 0), default, default, default, default);
        var dot = parentName.LastIndexOf('.');
        var baseType = metadata.AddTypeReference(reference,
            metadata.GetOrAddString(dot < 0 ? Namespace : parentName[..dot]),
            metadata.GetOrAddString(parentName[(dot + 1)..]));

        var field = MetadataTokens.FieldDefinitionHandle(1);
        var method = MetadataTokens.MethodDefinitionHandle(1);
        metadata.AddTypeDefinition(default, default, metadata.GetOrAddString("<Module>"), default, field, method);
        metadata.AddTypeDefinition(TypeAttributes.Public,
            metadata.GetOrAddString(Namespace),
            metadata.GetOrAddString(type),
            baseType,
            field,
            method);

        var blob = new BlobBuilder();
        new ManagedPEBuilder(PEHeaderBuilder.CreateLibraryHeader(), new MetadataRootBuilder(metadata), new BlobBuilder())
            .Serialize(blob);

        var path = Path.Combine(directory, $"{name}.dll");
        File.WriteAllBytes(path, blob.ToArray());
        return path;
    }
}
