using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Reflection;
using System.Reflection.Metadata;
using Robust.Shared.Utility;

namespace Robust.Shared.ContentPack;

// Lupine: a client or server started from the content project (ContentStart, never a full release) has no load context,
// since the runtime already has the content assemblies from its own folder. Loaded from memory they would each get a
// context of their own, and find a second copy of each other on disk whose types don't match. So with sandboxing on they
// are loaded from disk there too, and each file is kept open from before it is checked until after it is loaded, so that
// it can't change in between.
internal sealed partial class ModLoader
{
    /// <summary>
    /// Opens a module that has to be loaded from disk after its check, and keeps it open. Null if it doesn't have to be.
    /// </summary>
    private Stream? TryHoldModule(HeldFiles held, ResPath path)
    {
        if (!_sandboxingEnabled || _useLoadContext || !_res.TryGetDiskFilePath(path, out var diskPath))
            return null;

        return held.Add(path, diskPath).CopyToMemoryStream();
    }

    /// <summary>Opens a file so that nobody can write to it, replace it or delete it. On Linux others can ignore that.</summary>
    private static FileStream OpenHeld(string diskPath)
    {
        return new FileStream(diskPath, FileMode.Open, FileAccess.Read, FileShare.Read);
    }

    /// <summary>Loads an assembly from a file that is held open, and refuses it if it isn't the one that was checked.</summary>
    /// <param name="diskPath">The file.</param>
    /// <param name="checkedData">What was read from the file, and checked.</param>
    private void LoadHeldAssembly(string diskPath, Stream checkedData)
    {
        var assembly = Assembly.LoadFrom(diskPath);

        // The runtime may have loaded it before it was held, as it has the assembly with the entry point.
        checkedData.Position = 0;
        using var peReader = MakePEReader(checkedData, leaveOpen: true);
        var reader = peReader.GetMetadataReader();
        if (assembly.ManifestModule.ModuleVersionId != reader.GetGuid(reader.GetModuleDefinition().Mvid))
            throw new TypeCheckFailedException($"{diskPath} is not the file that this process has loaded. Restart it.");

        InitMod(assembly);
    }

    /// <summary>Module files that are kept open until the modules are loaded.</summary>
    private sealed class HeldFiles : IDisposable
    {
        private readonly Dictionary<ResPath, FileStream> _files = new();

        public FileStream Add(ResPath path, string diskPath)
        {
            var file = OpenHeld(diskPath);
            _files.Add(path, file);
            return file;
        }

        public bool TryGetPath(ResPath path, [NotNullWhen(true)] out string? diskPath)
        {
            diskPath = _files.GetValueOrDefault(path)?.Name;
            return diskPath != null;
        }

        public void Dispose()
        {
            foreach (var file in _files.Values)
            {
                file.Dispose();
            }
        }
    }
}
