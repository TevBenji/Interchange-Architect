// Placemaker — delete definitions, the way the game's bulldozer removes what it takes (GPL-3.0).
// An edge goes as CreationDefinition { m_Original, Delete } with a NetCourse along its own curve between its own nodes.
// Adapted from Placemaker (jackwrichards, GPL-3.0). Modified by TevBenji, 2026-11: by way of Stepped Streets' Remove last
// neighbourhood: a standalone system that takes a list of edges and loose nodes, 1500 a frame through the invisible build
// tool, and counts what is gone afterwards; no objects, buildings or areas, which an interchange doesn't place; a city road the
// build merged with one of its pieces goes back as it was, built again along its old line in the same Apply.

using System;
using System.Collections.Generic;
using Colossal.Mathematics;
using Game;
using Game.Common;
using Game.Net;
using Game.Tools;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine.Scripting;

namespace InterchangeArchitect.Build
{
    public sealed class RemoveBuildReport
    {
        public int Requested;
        public int Removed;
        public int Rebuilt;

        /// <summary>The game applied the removal (and the rebuilds with it); false when it stopped before, so nothing changed.</summary>
        public bool Applied;
        public string Summary = "";
    }

    /// <summary>Removes road edges and loose nodes through the invisible build tool: the undo of a build.</summary>
    public sealed partial class RemoveBuildSystem : GameSystemBase
    {
        // A whole build in one frame could stall it; Stepped Streets removed neighbourhoods this many a frame without trouble.
        private const int PerFrame = 1500;
        private readonly List<Entity> _definitions = new List<Entity>();
        private BuildToolSystem _tool;
        private List<Entity> _targets;
        private List<MergedEnd> _rebuilds;
        private int _cursor, _activationFrame, _emittedFrame = -1, _applyFrame = -1;
        private bool _applied;
        private Action<RemoveBuildReport> _whenDone;

        public bool Busy { get; private set; }

        [Preserve]
        protected override void OnCreate()
        {
            base.OnCreate();
            _tool = World.GetOrCreateSystemManaged<BuildToolSystem>();
        }

        public void Begin(IEnumerable<Entity> targets, Action<RemoveBuildReport> whenDone) => Begin(targets, null, whenDone);

        /// <summary>
        /// Removes the targets and, for each merged city road, removes the merged edge and builds the city's old part again on its
        /// old line, from its old far node: so the open end is back and no city road is lost (GAME-FACTS 12).
        /// </summary>
        public void Begin(IEnumerable<Entity> targets, IEnumerable<MergedEnd> rebuilds, Action<RemoveBuildReport> whenDone)
        {
            if (Busy) { Mod.Logger.Warn("Interchange Architect removal: Begin ignored while a build is busy."); return; }
            Busy = true;
            _whenDone = whenDone;
            _targets = new List<Entity>(targets ?? new Entity[0]);
            _rebuilds = new List<MergedEnd>(rebuilds ?? new MergedEnd[0]);
            foreach (var merged in _rebuilds) _targets.AddRange(merged.Edges);
            _cursor = 0;
            _emittedFrame = _applyFrame = -1;
            // Nothing to remove is done already.
            _applied = _targets.Count == 0;
            try
            {
                if (_targets.Count == 0) { Finish("nothing to remove"); return; }
                _tool.Activate();
                _activationFrame = UnityEngine.Time.frameCount;
            }
            catch (Exception exception)
            {
                Mod.Logger.Error(exception, "Interchange Architect removal: could not begin");
                Finish("could not begin: " + exception.Message);
            }
        }

        [Preserve]
        protected override void OnUpdate()
        {
            if (!Busy) return;
            try
            {
                int frame = UnityEngine.Time.frameCount;
                if (!_tool.IsActive && _applyFrame < 0) { _tool.Interrupted = true; Finish("interrupted by a tool change"); return; }
                if (_emittedFrame < 0)
                {
                    if (!_tool.Ready)
                    {
                        if (frame - _activationFrame >= 8) Finish("build tool did not start within eight frames");
                        return;
                    }
                    EmitBatch();
                    if (_cursor >= _targets.Count)
                    {
                        // In the same Apply as the deletions, so the old road and its open end come straight back.
                        EmitRebuilds();
                        _emittedFrame = frame;
                    }
                    return;
                }
                if (_applyFrame < 0)
                {
                    if (frame - _emittedFrame < 2) return;
                    _tool.Requested = ApplyMode.Apply;
                    _applyFrame = frame;
                    return;
                }
                if (frame - _applyFrame == 4) DestroyOwnDefinitions();
                if (frame - _applyFrame >= 20)
                {
                    _applied = _tool.LastAppliedFrame >= _applyFrame;
                    Finish(_applied ? "applied" : "the build tool never handed Apply to the game");
                }
            }
            catch (Exception exception)
            {
                Mod.Logger.Error(exception, "Interchange Architect removal: failed");
                Finish("failed: " + exception.Message);
            }
        }

        private void EmitBatch()
        {
            int end = math.min(_targets.Count, _cursor + PerFrame);
            for (; _cursor < end; _cursor++)
            {
                var target = _targets[_cursor];
                if (Gone(target) || EntityManager.HasComponent<Temp>(target)) continue;
                if (EntityManager.HasComponent<Edge>(target) && EntityManager.HasComponent<Curve>(target))
                {
                    var curve = EntityManager.GetComponentData<Curve>(target).m_Bezier;
                    var edge = EntityManager.GetComponentData<Edge>(target);
                    var definition = Definition(target);
                    EntityManager.AddComponentData(definition, new NetCourse
                    {
                        m_Curve = curve,
                        m_Length = MathUtils.Length(curve),
                        m_FixedIndex = -1,
                        m_StartPosition = new CoursePos
                        {
                            m_Entity = edge.m_Start, m_Position = curve.a, m_Rotation = NetUtils.GetNodeRotation(MathUtils.StartTangent(curve)),
                            m_CourseDelta = 0f, m_ParentMesh = -1,
                        },
                        m_EndPosition = new CoursePos
                        {
                            m_Entity = edge.m_End, m_Position = curve.d, m_Rotation = NetUtils.GetNodeRotation(MathUtils.EndTangent(curve)),
                            m_CourseDelta = 1f, m_ParentMesh = -1,
                        },
                    });
                }
                else if (EntityManager.HasComponent<Node>(target))
                {
                    // A loose node, as the bulldozer takes one: a course of no length on it.
                    var node = EntityManager.GetComponentData<Node>(target);
                    var definition = Definition(target);
                    EntityManager.AddComponentData(definition, new NetCourse
                    {
                        m_Curve = new Bezier4x3(node.m_Position, node.m_Position, node.m_Position, node.m_Position),
                        m_FixedIndex = -1,
                        m_StartPosition = new CoursePos { m_Entity = target, m_Position = node.m_Position, m_Rotation = node.m_Rotation, m_CourseDelta = 0f },
                        m_EndPosition = new CoursePos { m_Entity = target, m_Position = node.m_Position, m_Rotation = node.m_Rotation, m_CourseDelta = 1f },
                    });
                }
            }
        }

        private void EmitRebuilds()
        {
            var random = new Unity.Mathematics.Random(0x5EB017Du);
            foreach (var merged in _rebuilds)
            {
                if (!EntityManager.Exists(merged.Prefab)) continue;
                var course = NetBuildSystem.Course(merged.OldCurve, merged.StartElevation, merged.EndElevation);
                if (merged.FarNode != Entity.Null && !Gone(merged.FarNode))
                {
                    if (merged.FarAtStart) { course.m_StartPosition.m_Entity = merged.FarNode; course.m_StartPosition.m_Position = EntityManager.GetComponentData<Node>(merged.FarNode).m_Position; }
                    else { course.m_EndPosition.m_Entity = merged.FarNode; course.m_EndPosition.m_Position = EntityManager.GetComponentData<Node>(merged.FarNode).m_Position; }
                }
                _definitions.Add(NetBuildSystem.Define(EntityManager, merged.Prefab, course, random.NextInt()));
            }
        }

        private Entity Definition(Entity original)
        {
            var definition = EntityManager.CreateEntity();
            _definitions.Add(definition);
            EntityManager.AddComponentData(definition, new CreationDefinition { m_Original = original, m_Flags = CreationFlags.Delete });
            EntityManager.AddComponent<Updated>(definition);
            return definition;
        }

        private bool Gone(Entity entity) => !EntityManager.Exists(entity) || EntityManager.HasComponent<Deleted>(entity);

        private void DestroyOwnDefinitions()
        {
            foreach (var definition in _definitions)
                if (EntityManager.Exists(definition) && !EntityManager.HasComponent<Deleted>(definition))
                    EntityManager.AddComponent<Deleted>(definition);
            _definitions.Clear();
        }

        private void Finish(string details)
        {
            try { DestroyOwnDefinitions(); }
            catch (Exception exception) { Mod.Logger.Warn("Interchange Architect removal: definition cleanup failed: " + exception.Message); }
            try { _tool.Restore(); }
            catch (Exception exception) { Mod.Logger.Warn("Interchange Architect removal: restoring the previous tool failed: " + exception.Message); }
            var report = new RemoveBuildReport { Requested = _targets?.Count ?? 0, Rebuilt = _applied ? _rebuilds?.Count ?? 0 : 0, Applied = _applied };
            try { foreach (var target in _targets ?? new List<Entity>()) if (Gone(target)) report.Removed++; }
            catch (Exception exception) { Mod.Logger.Warn("Interchange Architect removal: counting what is gone failed: " + exception.Message); }
            report.Summary = $"Interchange Architect removal: {report.Removed} of {report.Requested} gone, {report.Rebuilt} city road ends built back; {details}.";
            if (report.Removed < report.Requested) Mod.Logger.Warn(report.Summary); else Mod.Logger.Info(report.Summary);
            var whenDone = _whenDone;
            _whenDone = null;
            _targets = null;
            _rebuilds = null;
            Busy = false;
            try { whenDone?.Invoke(report); }
            catch (Exception exception) { Mod.Logger.Error(exception, "Interchange Architect removal: completion callback failed"); }
        }

        [Preserve]
        protected override void OnDestroy()
        {
            if (Busy) Finish("system destroyed before the removal completed");
            base.OnDestroy();
        }
    }
}
