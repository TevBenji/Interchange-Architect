// Interchange Architect. Original work by TevBenji, 2026-11. GPL-3.0.
using System;
using System.Collections.Generic;
using System.Linq;
using Colossal.Mathematics;
using Game.Common;
using Game.Net;
using Game.Prefabs;
using Game.Tools;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;

namespace InterchangeArchitect.Build
{
    /// <summary>
    /// What the game refuses among a build's temporaries, read before anything is applied. Only the game's own tools hold back
    /// Apply on an error; a mod's tool has to read them itself.
    /// </summary>
    internal static class TemporaryErrors
    {
        /// <summary>
        /// How many temporaries carry the game's Error mark, and the game's own reasons in plain words, one per warning icon:
        /// "SteepSlope at (120, -40) on a 'Highway Oneway - 1 lane' edge", with "hits a 'Small Road' edge" when it names what it meets.
        /// </summary>
        public static int Read(EntityManager entities, PrefabSystem prefabs, out string reasons)
        {
            var lines = new SortedSet<string>(StringComparer.Ordinal);
            foreach (var mark in Marks(entities, prefabs)) lines.Add(mark.Text);
            reasons = string.Join(", ", lines);
            return MarkedCount(entities);
        }

        /// <summary>Temporaries carrying the game's Error component.</summary>
        public static int MarkedCount(EntityManager entities)
        {
            using (var marked = entities.CreateEntityQuery(ComponentType.ReadOnly<Temp>(), ComponentType.ReadOnly<Error>()))
                return marked.CalculateEntityCount();
        }

        /// <summary>
        /// Every error icon the game put on the temporaries (its warning icons only advise; an Error-priority one refuses), with
        /// what it is on and what it hits, for the gate and its allow list.
        /// </summary>
        public static List<GateError> Marks(EntityManager entities, PrefabSystem prefabs)
        {
            var marks = new List<GateError>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            using (var query = entities.CreateEntityQuery(ComponentType.ReadOnly<Game.Notifications.Icon>(), ComponentType.ReadOnly<PrefabRef>()))
            using (var icons = query.ToEntityArray(Allocator.Temp))
                foreach (var icon in icons)
                {
                    var prefab = entities.GetComponentData<PrefabRef>(icon).m_Prefab;
                    if (!entities.HasComponent<ToolErrorData>(prefab)) continue;
                    var data = entities.GetComponentData<Game.Notifications.Icon>(icon);
                    if (data.m_Priority < Game.Notifications.IconPriority.Error) continue;
                    var owner = entities.HasComponent<Owner>(icon) ? entities.GetComponentData<Owner>(icon).m_Owner : Entity.Null;
                    bool ownerLive = owner != Entity.Null && entities.Exists(owner);
                    if (!entities.HasComponent<Temp>(icon) && !(ownerLive && entities.HasComponent<Temp>(owner))) continue;
                    var at = data.m_Location;
                    var mark = new GateError { Type = entities.GetComponentData<ToolErrorData>(prefab).m_Error.ToString(), Location = at };
                    string line = $"{mark.Type} at ({at.x:0}, {at.z:0})";
                    if (ownerLive)
                    {
                        line += " on " + Describe(entities, prefabs, owner);
                        mark.OwnerNew = New(entities, owner);
                        mark.OwnerName = Name(entities, prefabs, owner);
                    }
                    var target = entities.HasComponent<Target>(icon) ? entities.GetComponentData<Target>(icon).m_Target : Entity.Null;
                    if (target != Entity.Null && entities.Exists(target))
                    {
                        line += " hits " + Describe(entities, prefabs, target);
                        mark.HasTarget = true;
                        mark.TargetNew = New(entities, target);
                        mark.TargetName = Name(entities, prefabs, target);
                    }
                    mark.BothEdges = ownerLive && entities.HasComponent<Edge>(owner) && target != Entity.Null && entities.Exists(target) && entities.HasComponent<Edge>(target);
                    mark.Text = line;
                    if (seen.Add(line)) marks.Add(mark);
                }
            return marks;
        }

        // One of this build's own new pieces (or a part of one): a temporary with no original, or owned by one.
        private static bool New(EntityManager entities, Entity entity)
        {
            for (int depth = 0; depth < 4 && entity != Entity.Null && entities.Exists(entity); depth++)
            {
                if (entities.HasComponent<Temp>(entity) && entities.GetComponentData<Temp>(entity).m_Original == Entity.Null
                    && (entities.HasComponent<Edge>(entity) || entities.HasComponent<Node>(entity))) return true;
                entity = entities.HasComponent<Owner>(entity) ? entities.GetComponentData<Owner>(entity).m_Owner : Entity.Null;
            }
            return false;
        }

        /// <summary>
        /// How many existing roads the game would delete or replace although the build doesn't join them, and where. It does that
        /// without any error when a piece meets a road at grade (it makes a junction, up to 3.5 m apart) or is laid along one (it
        /// rebuilds that stretch), as measured in the test city on 27 November 2026. `joined` holds what the build joins on purpose.
        /// </summary>
        public static int Unplanned(EntityManager entities, PrefabSystem prefabs, HashSet<Entity> joined, out string changes) =>
            Unplanned(entities, prefabs, joined, out changes, out _);

        /// <summary>
        /// As above; <paramref name="renewed"/> names the roads the game takes down and puts back on the very same line with the
        /// same prefab, which the allow list lets through: a path bridged over a road made the game rejoin two of that road's
        /// edges into one, at every height (the third build run, 27 November 2026), and the road is the same road after.
        /// </summary>
        public static int Unplanned(EntityManager entities, PrefabSystem prefabs, HashSet<Entity> joined, out string changes, out string renewed)
        {
            var lines = new SortedSet<string>(StringComparer.Ordinal);
            var renewedLines = new SortedSet<string>(StringComparer.Ordinal);
            var seen = new HashSet<Entity>();
            var replacements = new List<(Entity Prefab, float3[] Line)>();
            var changed = new List<(Entity Original, TempFlags Flags)>();
            using (var query = entities.CreateEntityQuery(ComponentType.ReadOnly<Temp>()))
            using (var temps = query.ToEntityArray(Allocator.Temp))
                foreach (var entity in temps)
                {
                    var temp = entities.GetComponentData<Temp>(entity);
                    bool isEdge = entities.HasComponent<Edge>(entity) && entities.HasComponent<Curve>(entity) && entities.HasComponent<PrefabRef>(entity);
                    if (isEdge && (temp.m_Flags & TempFlags.Delete) == 0)
                        replacements.Add((entities.GetComponentData<PrefabRef>(entity).m_Prefab, Line(entities.GetComponentData<Curve>(entity).m_Bezier)));
                    if ((temp.m_Flags & (TempFlags.Delete | TempFlags.Replace)) != 0) changed.Add((temp.m_Original, temp.m_Flags));
                }
            foreach (var (original, flags) in changed)
            {
                if (original == Entity.Null || joined.Contains(original)) continue;
                if (!entities.Exists(original) || entities.HasComponent<Temp>(original)) continue;
                bool edge = entities.HasComponent<Edge>(original) && entities.HasComponent<Curve>(original);
                if (!edge && !entities.HasComponent<Node>(original)) continue;
                if (!seen.Add(original)) continue;
                var at = edge ? MathUtils.Position(entities.GetComponentData<Curve>(original).m_Bezier, 0.5f) : entities.GetComponentData<Node>(original).m_Position;
                string line = $"{Describe(entities, prefabs, original)} at ({at.x:0}, {at.z:0})";
                var prefab = entities.HasComponent<PrefabRef>(original) ? entities.GetComponentData<PrefabRef>(original).m_Prefab : Entity.Null;
                var own = edge ? Line(entities.GetComponentData<Curve>(original).m_Bezier) : new[] { at };
                // A node only when it goes (rejoined away); one the game replaces is where a junction is being made.
                bool back = (edge || (flags & TempFlags.Delete) != 0)
                    && replacements.Any(replacement => (!edge || replacement.Prefab == prefab) && BuildChecks.OnLine(own, replacement.Line, 1f));
                if (back) renewedLines.Add(line);
                else lines.Add(line);
            }
            changes = string.Join(", ", lines);
            renewed = string.Join(", ", renewedLines);
            return lines.Count;
        }

        private static float3[] Line(Bezier4x3 curve)
        {
            var line = new float3[17];
            for (int step = 0; step <= 16; step++) line[step] = MathUtils.Position(curve, step / 16f);
            return line;
        }

        private static string Describe(EntityManager entities, PrefabSystem prefabs, Entity entity)
        {
            string kind = entities.HasComponent<Edge>(entity) ? "edge" : entities.HasComponent<Node>(entity) ? "node" : "object";
            return $"a '{Name(entities, prefabs, entity)}' {kind}";
        }

        private static string Name(EntityManager entities, PrefabSystem prefabs, Entity entity) =>
            entities.HasComponent<PrefabRef>(entity) && prefabs.TryGetPrefab<PrefabBase>(entities.GetComponentData<PrefabRef>(entity), out var found) && found != null
                ? found.name : "?";
    }
}
