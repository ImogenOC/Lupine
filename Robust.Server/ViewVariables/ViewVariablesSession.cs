using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using Robust.Server.ViewVariables.Traits;
using Robust.Shared.GameObjects;
using Robust.Shared.Log;
using Robust.Shared.Network;
using Robust.Shared.Serialization;
using Robust.Shared.Utility;
using Robust.Shared.ViewVariables;

namespace Robust.Server.ViewVariables
{
    internal sealed class ViewVariablesSession : IViewVariablesSession
    {
        private readonly List<ViewVariablesTrait> _traits = new();
        private readonly ISawmill _logger;
        public IServerViewVariablesInternal Host { get; }
        public IRobustSerializer RobustSerializer { get; }
        public IEntityManager EntityManager { get; }
        public NetUserId PlayerUser { get; }
        public object Object { get; }
        public uint SessionId { get; }
        public Type ObjectType { get; }
        public Func<object, bool>? ObjectChangeDelegate { get; }

        /// <summary>
        ///     Where the object was found, as a VV path where it has one.
        /// </summary>
        public string Path { get; }

        /// <param name="playerUser">The session ID of the player who opened this session.</param>
        /// <param name="o">The object we represent.</param>
        /// <param name="sessionId">
        ///     The session ID for this session. This is what the server and client use to talk about this session.
        /// </param>
        /// <param name="host">The view variables host owning this session.</param>
        /// <param name="path">Where the object was found.</param>
        public ViewVariablesSession(NetUserId playerUser, object o, Func<object, bool>? objectChangeDelegate, uint sessionId, IServerViewVariablesInternal host,
            IRobustSerializer robustSerializer, IEntityManager entMan, ISawmill logger, string path)
        {
            PlayerUser = playerUser;
            Object = o;
            SessionId = sessionId;
            ObjectType = o.GetType();
            ObjectChangeDelegate = objectChangeDelegate;
            Host = host;
            RobustSerializer = robustSerializer;
            EntityManager = entMan;
            _logger = logger;
            Path = path;

            var traitIds = Host.TraitIdsFor(ObjectType);
            if (traitIds.Contains(ViewVariablesTraits.Members))
            {
                var trait = new ViewVariablesTraitMembers(this, _logger);
                _traits.Add(trait);
            }

            if (traitIds.Contains(ViewVariablesTraits.Enumerable))
            {
                var trait = new ViewVariablesTraitEnumerable(this);
                _traits.Add(trait);
            }

            if (traitIds.Contains(ViewVariablesTraits.Entity))
            {
                var trait = new ViewVariablesTraitEntity(this);
                _traits.Add(trait);
            }
        }

        public ViewVariablesBlob? DataRequest(ViewVariablesRequest messageRequestMeta)
        {
            if (messageRequestMeta is ViewVariablesRequestMetadata)
            {
                return new ViewVariablesBlobMetadata
                {
                    ObjectType = ObjectType.AssemblyQualifiedName,
                    ObjectTypePretty = TypeAbbreviation.Abbreviate(ObjectType),
                    Stringified = Object.ToString(),
                    Traits = new List<object>(Host.TraitIdsFor(ObjectType))
                };
            }

            foreach (var trait in _traits)
            {
                var blob = trait.DataRequest(messageRequestMeta);
                if (blob != null)
                {
                    return blob;
                }
            }

            return null;
        }

        /// <returns>Whether the change was made, and not only to a copy of a struct.</returns>
        public bool Modify(object[] propertyIndex, object value)
        {
            var modified = false;

            foreach (var trait in _traits)
            {
                if (trait.TryModifyProperty(propertyIndex, value))
                {
                    modified = true;
                    break;
                }
            }

            // Auto-dirty component. Only works when modifying a field that is directly on a component,
            // Does not work for nested objects.
            if (Object is Component { NetSyncEnabled: true } comp)
                EntityManager.Dirty(comp.Owner, comp);

            return modified;
        }

        /// <summary>
        ///     Finds the member that <see cref="Modify"/> would change, or null if there is none.
        /// </summary>
        public MemberInfo? GetMember(object[] propertyIndex)
        {
            if (propertyIndex.Length == 0)
                return null;

            foreach (var trait in _traits)
            {
                if (trait.GetMember(propertyIndex[0]) is {} member)
                    return member;
            }

            return null;
        }

        /// <summary>
        ///     Extends <see cref="Path"/> to an object relative to this one.
        /// </summary>
        public string PathTo(object[] propertyIndex)
        {
            var path = new StringBuilder(Path);
            foreach (var selector in propertyIndex)
            {
                path.Append(selector switch
                {
                    ViewVariablesMemberSelector => $"/{GetMember(propertyIndex)?.Name}",
                    ViewVariablesEnumerableIndexSelector item => $"[{item.Index}]",
                    ViewVariablesSelectorKeyValuePair pair => pair.Key ? "/Key" : "/Value",
                    ViewVariablesTupleIndexSelector item => $"/Item{item.Index + 1}",
                    _ => string.Empty,
                });
            }

            return path.ToString();
        }

        public bool TryGetRelativeObject(object[] propertyIndex, out object? value)
        {
            // First property chain entry is for the trait, rest is value.

            value = default;

            foreach (var trait in _traits)
            {
                if (trait.TryGetRelativeObject(propertyIndex[0], out value))
                {
                    goto found;
                }
            }

            return false;

            // Yes I just used goto.
            // The fuck you gonna do about it?
            found:

            for (var i = 1; i < propertyIndex.Length; i++)
            {
                var selector = propertyIndex[i];
                switch (selector)
                {
                    case ViewVariablesSelectorKeyValuePair kvPair:
                        if (value == null ||
                            !value.GetType().IsGenericType ||
                            value.GetType().GetGenericTypeDefinition() != typeof(KeyValuePair<,>))
                            return false;

                        dynamic kv = value;
                        value = kvPair.Key ? kv.Key : kv.Value;
                        break;
                    case ViewVariablesTupleIndexSelector indexSelector
                        when value is ITuple tuple:
                        value = indexSelector.Index <= tuple.Length - 1 ? tuple[indexSelector.Index] : null;
                        break;
                }
            }

            return true;
        }
    }
}
