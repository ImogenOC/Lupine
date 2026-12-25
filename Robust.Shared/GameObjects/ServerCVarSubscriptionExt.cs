using System;
using Robust.Shared.Configuration;

namespace Robust.Shared.GameObjects;

/// <summary>
/// Lupine: for shared systems that read a <see cref="CVar.SERVERONLY"/> setting.
/// </summary>
internal static class ServerCVarSubscriptionExt
{
    /// <summary>
    /// Runs the callback with the setting's value, now and when it changes. On a client, where the setting doesn't exist,
    /// it runs once with the default.
    /// </summary>
    public static void ServerCVar<T>(
        this EntitySystem.Subscriptions subs,
        IConfigurationManager cfg,
        CVarDef<T> cVar,
        Action<T> onValueChanged)
        where T : notnull
    {
        if (cfg.IsCVarRegistered(cVar.Name))
            subs.CVar(cfg, cVar, onValueChanged, true);
        else
            onValueChanged(cVar.DefaultValue);
    }
}
