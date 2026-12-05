// Placemaker — emitting CreationDefinitions for each plan element (GPL-3.0).
// Net courses follow ParkManager's CreateNetCourseDefinition and GridRoadGenerator's
// CreateGridDefinitions/MakeCoursePos (attach to an existing edge via m_Entity + m_SplitPosition,
// Upgraded composition flags on the definition). Credits: tomkpunkt, Ti4goc,
// KruemelGames (GPL-3.0).
// Adapted from Placemaker (jackwrichards, GPL-3.0). Modified by TevBenji, 2026-11: by way of Stepped Streets' NetBuildSystem
// (the build-tool cadence, the temporaries count before Apply) and Footbridge Builder's NetDefinitions (each end's own
// elevation, the forced-elevation flags, SubElevation so the game prices and charges the pieces); road prefabs by entity,
// ends joined to existing nodes, no Apply at all when the game refuses a piece (bar a short allow list of harmless marks),
// and what was built told by the entities that appeared.

using System;
using System.Collections.Generic;
using System.Linq;
using Colossal.Mathematics;
using Game;
using Game.Common;
using Game.Net;
using Game.Prefabs;
using Game.Simulation;
using Game.Tools;
using InterchangeArchitect.Core;
using InterchangeArchitect.Tool;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine.Scripting;

namespace InterchangeArchitect.Build
{
    /// <summary>What a build hands the net builder.</summary>
    public sealed class NetBuildOrder
    {
        public IReadOnlyList<PlannedPiece> Pieces = new PlannedPiece[0];

        /// <summary>Prefab entities by the names the plan uses: the legs' own (Road Builder renames its roads) and any stand-ins.</summary>
        public Dictionary<string, Entity> Prefabs = new Dictionary<string, Entity>(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// Stand-ins made moments ago (Road Builder ramps) by the plan's name: their entities come a few frames later. One that
        /// never comes falls back to the plan's own prefab.
        /// </summary>
        public Dictionary<string, PrefabBase> Pending = new Dictionary<string, PrefabBase>(StringComparer.OrdinalIgnoreCase);

        /// <summary>The stand-ins that never came, filled in by the builder.</summary>
        public readonly List<string> FellBack = new List<string>();

        /// <summary>The plan's joints, for the allow list (where our branches part).</summary>
        public IReadOnlyList<PlanJoint> Joints = new PlanJoint[0];

        /// <summary>City roads' last stretches the build takes up in the same Apply, the interchange rebuilding them.</summary>
        internal IReadOnlyList<LastStretch> Stretches = new LastStretch[0];
    }

    /// <summary>A city road the game merged with one of our pieces: undoing the build rebuilds its old part from these.</summary>
    public sealed class MergedEnd
    {
        /// <summary>The new edges along the old one's line: the merged edge, and any city part the game cut off it again.</summary>
        public readonly List<Entity> Edges = new List<Entity>();
        public Entity Prefab;
        public Bezier4x3 OldCurve;

        /// <summary>The old edge's node away from the open end, at the old curve's start or end; Null when it went too.</summary>
        public Entity FarNode;
        public bool FarAtStart;
        public float StartElevation, EndElevation;
        public CompositionFlags Upgrades;
    }

    public sealed class NetBuildReport
    {
        public int Pieces;

        /// <summary>Planned pieces that something built runs along.</summary>
        public int Built;
        public int Refused;
        public bool Applied;

        /// <summary>The game's own names and places for what it refused, e.g. "SteepSlope at (120, -40)"; empty when nothing was.</summary>
        public string Refusals = "";

        /// <summary>The marks that stopped the build, for the panel's plain words and places.</summary>
        public readonly List<GateError> RefusedMarks = new List<GateError>();

        /// <summary>Why the build was refused when no mark says it (a road it would change, an unnamed error), in plain words.</summary>
        public string RefusalWords = "";

        /// <summary>The marks the allow list let through, each with the entry that allowed it.</summary>
        public readonly List<string> Allowed = new List<string>();

        /// <summary>The marks the test runner's "apply anyway" forced through, on an applied build: for its experiments only.</summary>
        public readonly List<GateError> Forced = new List<GateError>();

        /// <summary>The edges and nodes the build made: what an undo removes.</summary>
        public readonly List<Entity> Edges = new List<Entity>();
        public readonly List<Entity> Nodes = new List<Entity>();

        public readonly List<MergedEnd> Merged = new List<MergedEnd>();

        /// <summary>City edges the game rebuilt round the joins (new entities, same road): left alone by an undo.</summary>
        public int Renewed;

        /// <summary>City edges that were there before and are gone, other than the merged open ends: should be none.</summary>
        public readonly List<string> CityRoadsGone = new List<string>();

        public string Summary = "";
    }

    /// <summary>
    /// Builds a list of road pieces through the game's own net pipeline: one CreationDefinition and NetCourse per piece, all in
    /// one frame, then Apply through the invisible build tool. Pieces that meet share a node because their ends are the very
    /// same point. When the game marks any temporary piece with an error the allow list doesn't cover, nothing is applied: half
    /// an interchange would leave traffic stuck at a dead end.
    /// </summary>
    public sealed partial class NetBuildSystem : GameSystemBase
    {
        private const int SettleFrames = 3;
        private const int MostWaitFrames = 90;
        private const int VerifyFrames = 30;
        private const int MostPrefabWaitFrames = 60;
        // Road Builder regenerates a new road once more on its next update before it is final (ROAD-BUILDER-NOTES 1.2).
        private const int NewPrefabFrames = 10;
        // The game's own net tool forces nothing; a node this far up is clearly meant to stand in the air (Footbridge Builder).
        private const float RaisedElevation = 0.75f;
        // Round the pieces: the edges the game may renew at the joins, and the city roads a wrong join would cut.
        private const float RecordMargin = 60f;
        // A rebuilt road's outside part joins the interchange's piece that starts within this of its end.
        private const float JoinReach = 2f;

        private readonly List<Entity> _definitions = new List<Entity>();
        // What the build joins on purpose: the nodes and edges its pieces end on, and what touches them. The game may change these.
        private readonly HashSet<Entity> _joined = new HashSet<Entity>();
        private readonly HashSet<Entity> _before = new HashSet<Entity>();
        private readonly Dictionary<Entity, (Entity Prefab, float3 Middle)> _cityEdgesBefore = new Dictionary<Entity, (Entity, float3)>();
        private readonly List<(Entity Node, Entity Edge, Entity Prefab, Bezier4x3 Curve, Entity Far, bool FarAtStart, float StartElevation, float EndElevation, CompositionFlags Upgrades)> _openEnds
            = new List<(Entity, Entity, Entity, Bezier4x3, Entity, bool, float, float, CompositionFlags)>();
        // City edges the build takes up (the order's stretches): put back by an undo from their own records, never as open ends.
        private readonly HashSet<Entity> _removed = new HashSet<Entity>();
        private BuildToolSystem _tool;
        private TerrainSystem _terrain;
        private EntityQuery _temporaryEdges, _temporaries;
        private NetBuildOrder _order;
        private readonly Dictionary<PlannedPiece, Entity> _prefabOf = new Dictionary<PlannedPiece, Entity>();
        private Action<NetBuildReport> _whenDone;
        private float2 _low, _high;
        private int _activationFrame, _emitFrame = -1, _applyFrame = -1, _clearFrame = -1, _lastTemporaryCount = -1, _stableSince, _refusedCount;
        private string _refusals = "", _refusalWords = "", _clearReason = "";
        private readonly List<string> _allowed = new List<string>();
        private readonly List<GateError> _forced = new List<GateError>(), _refusedMarks = new List<GateError>();

        public bool Busy { get; private set; }

        [Preserve]
        protected override void OnCreate()
        {
            base.OnCreate();
            _tool = World.GetOrCreateSystemManaged<BuildToolSystem>();
            _terrain = World.GetOrCreateSystemManaged<TerrainSystem>();
            _temporaryEdges = GetEntityQuery(ComponentType.ReadOnly<Edge>(), ComponentType.ReadOnly<Temp>());
            _temporaries = GetEntityQuery(ComponentType.ReadOnly<Temp>());
        }

        /// <summary>Plain pieces by prefab name, as the test runner lays its roads.</summary>
        public void Begin(IReadOnlyList<PlannedPiece> pieces, Action<NetBuildReport> whenDone) =>
            Begin(new NetBuildOrder { Pieces = pieces ?? new PlannedPiece[0] }, whenDone);

        public void Begin(NetBuildOrder order, Action<NetBuildReport> whenDone)
        {
            if (Busy) { Mod.Logger.Warn("Interchange Architect roads: Begin ignored while a build is busy."); return; }
            Busy = true;
            _whenDone = whenDone;
            _order = order ?? new NetBuildOrder();
            _emitFrame = _applyFrame = _clearFrame = _lastTemporaryCount = -1;
            _refusedCount = 0;
            _refusals = _refusalWords = _clearReason = "";
            _allowed.Clear();
            _forced.Clear();
            _refusedMarks.Clear();
            _joined.Clear();
            _before.Clear();
            _cityEdgesBefore.Clear();
            _openEnds.Clear();
            _removed.Clear();
            _prefabOf.Clear();
            try
            {
                if (_order.Pieces.Count == 0 && _order.Stretches.Count == 0) { Finish("nothing to build"); return; }
                var prefabs = World.GetOrCreateSystemManaged<PrefabSystem>();
                foreach (var piece in _order.Pieces)
                {
                    if (_order.Prefabs.ContainsKey(piece.Prefab) || _order.Pending.ContainsKey(piece.Prefab)) continue;
                    var prefab = RoadCatalog.FindNet(EntityManager, prefabs, piece.Prefab);
                    if (prefab == Entity.Null) { Finish($"no net prefab named '{piece.Prefab}'"); return; }
                    _order.Prefabs[piece.Prefab] = prefab;
                }
                _tool.Activate();
                _activationFrame = UnityEngine.Time.frameCount;
            }
            catch (Exception exception)
            {
                Mod.Logger.Error(exception, "Interchange Architect roads: could not begin");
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
                if (_clearFrame >= 0)
                {
                    if (frame - _clearFrame >= 2) Finish(_clearReason);
                    return;
                }
                if (!_tool.IsActive && _applyFrame < 0) { _tool.Interrupted = true; Finish("interrupted by a tool change before the roads were applied"); return; }
                if (_emitFrame < 0)
                {
                    // A road prefab made moments ago (a Road Builder ramp) must have its entity data before anything uses it: placing
                    // one too early is a hard crash, not an error (Bridge Builder's notes, ROAD-BUILDER-NOTES 2b).
                    bool prefabsReady = ResolvePending(frame - _activationFrame >= MostPrefabWaitFrames);
                    foreach (var prefab in _order.Prefabs.Values)
                        prefabsReady &= EntityManager.Exists(prefab) && EntityManager.HasComponent<NetGeometryData>(prefab) && EntityManager.HasComponent<PrefabData>(prefab);
                    if (_tool.Ready && prefabsReady)
                    {
                        string problem = Emit();
                        if (problem != null) Finish(problem);
                        else _emitFrame = frame;
                    }
                    else if (!prefabsReady && frame - _activationFrame >= MostPrefabWaitFrames) Finish("a road prefab never became ready");
                    else if (prefabsReady && frame - _activationFrame >= MostPrefabWaitFrames + 8) Finish("build tool did not start in time");
                    return;
                }
                if (_applyFrame < 0)
                {
                    // Wait until the game has turned every definition into temporaries (the count stops changing), then decide.
                    int count = _temporaryEdges.CalculateEntityCount();
                    if (count != _lastTemporaryCount) { _lastTemporaryCount = count; _stableSince = frame; }
                    bool settled = frame - _emitFrame >= 2 && count > 0 && frame - _stableSince >= SettleFrames;
                    if (!settled && frame - _emitFrame < MostWaitFrames) return;
                    var prefabs = World.GetOrCreateSystemManaged<PrefabSystem>();
                    var errors = TemporaryErrors.Marks(EntityManager, prefabs);
                    bool? verdict = null;
                    ReviewTemporaries(ref verdict);
                    if (verdict == false) { Clear(frame, "cleared after review"); return; }
                    // The test runner's "apply anyway" forces every mark, to see what the game builds.
                    var gate = ErrorGate.Judge(errors, _order.Joints, verdict == true || GateAllowList.ForceAnywhere);
                    _allowed.AddRange(gate.Allowed);
                    _forced.AddRange(gate.Forced);
                    foreach (var line in _allowed) Mod.Logger.Info("Interchange Architect roads: " + line);
                    foreach (var mark in _forced) Mod.Logger.Info("Interchange Architect roads: forced (rebuild with the forcebuild file present): " + mark.Text);
                    var refused = gate.Refused.Select(mark => mark.Text).ToList();
                    _refusedMarks.AddRange(gate.Refused);
                    // Temporaries marked with an error but with no icon to name the reason still stop the build.
                    int marked = TemporaryErrors.MarkedCount(EntityManager);
                    if (refused.Count == 0 && marked > 0 && errors.Count == 0 && verdict != true)
                    {
                        refused.Add($"{marked} pieces marked with an error the game didn't name");
                        _refusalWords = ErrorGate.UnnamedWords;
                    }
                    _refusedCount = refused.Count;
                    _refusals = string.Join(", ", refused);
                    if (_refusedCount > 0)
                    {
                        Mod.Logger.Warn($"Interchange Architect roads: the game refused {_refusedCount} marks ({_refusals}); clearing instead of Apply.");
                        Clear(frame, $"the game refused {_refusedCount} pieces, so nothing was built");
                        return;
                    }
                    // No error, but the game would cut or rebuild a road the plan only passes: a crossing too close to it in height
                    // becomes a junction, a piece laid along it replaces it. Never forced: Remove couldn't put that road back.
                    int changed = TemporaryErrors.Unplanned(EntityManager, prefabs, _joined, out string changes, out string renewed);
                    if (renewed.Length > 0) _allowed.Add($"renewed in place: {renewed}: allowed ({GateAllowList.Entries[1]})");
                    if (changed > 0)
                    {
                        _refusals = (_refusals.Length > 0 ? _refusals + ", " : "") + "would change " + changes;
                        Mod.Logger.Warn($"Interchange Architect roads: the game would change {changed} roads the build doesn't join ({changes}){(verdict == true ? "; applying anyway for the test runner" : "; clearing instead of Apply")}.");
                        if (verdict != true)
                        {
                            _refusedCount += changed;
                            _refusalWords = ErrorGate.ChangesRoadWords;
                            Clear(frame, $"the game would change {changed} roads the plan doesn't join, so nothing was built");
                            return;
                        }
                    }
                    // The game's Apply reads each temporary's original without checking it is still there: a road the build
                    // joins, renewed or removed since, crashed the game (Footbridge Builder, a player's crash, 11 November 2026).
                    var gone = MissingOriginal();
                    if (gone != Entity.Null)
                    {
                        Mod.Logger.Warn($"Interchange Architect roads: the build joins {gone}, which is gone; clearing instead of Apply.");
                        _refusalWords = ErrorGate.GoneWords;
                        Clear(frame, "a road the build joins has changed, so nothing was built");
                        return;
                    }
                    Mod.Logger.Info($"Interchange Architect roads: {count} temporary edges after {frame - _emitFrame} frames; Apply.");
                    _tool.Requested = ApplyMode.Apply;
                    _applyFrame = frame;
                    return;
                }
                if (frame - _applyFrame == 2) DestroyOwnDefinitions();
                if (frame - _applyFrame < VerifyFrames) return;
                Finish(_tool.LastAppliedFrame >= _applyFrame ? "applied" : "the build tool never handed Apply to the game");
            }
            catch (Exception exception)
            {
                Mod.Logger.Error(exception, "Interchange Architect roads: build failed");
                Finish("build failed: " + exception.Message);
            }
        }

        /// <summary>Takes up the stand-ins whose entities are ready; at the deadline the rest fall back to the plan's own prefabs.</summary>
        private bool ResolvePending(bool deadline)
        {
            if (_order.Pending.Count == 0) return true;
            var prefabs = World.GetOrCreateSystemManaged<PrefabSystem>();
            foreach (var name in new List<string>(_order.Pending.Keys))
            {
                bool ready = prefabs.TryGetEntity(_order.Pending[name], out var entity) && EntityManager.HasComponent<NetGeometryData>(entity)
                    && EntityManager.HasComponent<PrefabData>(entity) && UnityEngine.Time.frameCount - _activationFrame >= NewPrefabFrames;
                if (ready) { _order.Prefabs[name] = entity; _order.Pending.Remove(name); continue; }
                if (!deadline) continue;
                var own = RoadCatalog.FindNet(EntityManager, prefabs, name);
                if (own == Entity.Null) continue;
                _order.Prefabs[name] = own;
                _order.Pending.Remove(name);
                _order.FellBack.Add(name);
                Mod.Logger.Warn($"Interchange Architect roads: the stand-in for '{name}' never became ready; the game's own instead.");
            }
            return _order.Pending.Count == 0;
        }

        private void Clear(int frame, string reason)
        {
            _tool.Requested = ApplyMode.Clear;
            _clearFrame = frame;
            _clearReason = reason;
        }

        // Seams for the local test runner (its Dev folder): it reads the temporaries here and may say apply (true) or clear
        // (false) whatever the game marked, and may change a course before it goes out. A release build has neither.
        partial void ReviewTemporaries(ref bool? apply);
        partial void ReviewCourse(ref NetCourse course);

        private Entity MissingOriginal()
        {
            using (var temps = _temporaries.ToComponentDataArray<Temp>(Allocator.Temp))
                foreach (var temp in temps)
                    if (temp.m_Original != Entity.Null && (!EntityManager.Exists(temp.m_Original) || EntityManager.HasComponent<Deleted>(temp.m_Original)))
                        return temp.m_Original;
            return Entity.Null;
        }

        /// <summary>Every piece's definition, in one frame; the reason nothing was emitted, or null.</summary>
        private string Emit()
        {
            _low = float.MaxValue;
            _high = float.MinValue;
            foreach (var piece in _order.Pieces)
                foreach (var point in new[] { piece.Start, piece.StartControl, piece.EndControl, piece.End })
                {
                    _low = math.min(_low, point.xz);
                    _high = math.max(_high, point.xz);
                }
            _low -= RecordMargin;
            _high += RecordMargin;
            RecordBefore();
            _prefabOf.Clear();
            foreach (var piece in _order.Pieces) _prefabOf[piece] = _order.Prefabs[piece.Prefab];
            // Room in the terrain's road cull list before our nets come (TerrainCullGuard.cs: the CullForCascades crash).
            TerrainCullGuard.Reserve(_terrain, _order.Pieces.Count + _order.Stretches.Count);
            var random = new Unity.Mathematics.Random(0x1A7E3C0Au);
            string changed = TakeUp(ref random);
            if (changed != null) return changed;
            foreach (var piece in _order.Pieces)
            {
                var curve = new Bezier4x3(piece.Start, piece.StartControl, piece.EndControl, piece.End);
                var course = Course(curve, piece.StartElevation, piece.EndElevation);
                Attach(ref course.m_StartPosition, piece.StartNode);
                Attach(ref course.m_EndPosition, piece.EndNode);
                ReviewCourse(ref course);
                _definitions.Add(Define(EntityManager, _prefabOf[piece], course, random.NextInt()));
            }
            Mod.Logger.Info($"Interchange Architect roads: emitted {_order.Pieces.Count} courses in one frame.");
            return null;
        }

        /// <summary>
        /// The stretches the interchange rebuilds, taken up in the same Apply as it is built: so a refused build changes nothing.
        /// A stretch cut at the area's edge gets its outside part built again from the node it starts at, and the interchange's
        /// road carries on from that part's end. The reason nothing can be emitted, or null.
        /// </summary>
        private string TakeUp(ref Unity.Mathematics.Random random)
        {
            foreach (var stretch in _order.Stretches)
                foreach (var old in stretch.Edges) _removed.Add(old.Edge);
            foreach (var stretch in _order.Stretches)
            {
                foreach (var old in stretch.Edges)
                {
                    if (!EntityManager.Exists(old.Edge) || EntityManager.HasComponent<Deleted>(old.Edge)) return "a road the build rebuilds has changed";
                    Joins(old.Edge);
                    _definitions.Add(RemoveBuildSystem.DeleteDefinition(EntityManager, old.Edge));
                }
                // The road beyond the stretch's start: the game may merge it with what carries on from there, so an undo needs its old line.
                if (!EntityManager.HasBuffer<ConnectedEdge>(stretch.Outer)) continue;
                var beyond = new List<Entity>();
                foreach (var connected in EntityManager.GetBuffer<ConnectedEdge>(stretch.Outer, true))
                    if (!_removed.Contains(connected.m_Edge)) beyond.Add(connected.m_Edge);
                if (beyond.Count == 1 && EntityManager.HasComponent<Curve>(beyond[0])) RememberOpenEnd(stretch.Outer, beyond[0]);
                if (!stretch.Kept.HasValue) continue;
                var outermost = stretch.Edges[stretch.Edges.Count - 1];
                // It ends at the very point the interchange's road starts from, height and all, so the game gives the two one
                // node: the planner sets that point's height itself.
                // It keeps the old edge's direction (a one-way road's traffic), so the cut is at its end or its start.
                var kept = stretch.Kept.Value;
                float3 cut = stretch.CutPoint, join = cut;
                float joinElevation = stretch.CutAtEnd ? stretch.KeptEndElevation : stretch.KeptStartElevation, nearest = JoinReach;
                foreach (var piece in _order.Pieces)
                    foreach (var (point, elevation) in new[] { (piece.Start, piece.StartElevation), (piece.End, piece.EndElevation) })
                    {
                        float distance = math.distance(point.xz, cut.xz);
                        if (distance >= nearest) continue;
                        nearest = distance;
                        join = point;
                        joinElevation = elevation;
                    }
                if (stretch.CutAtEnd) { kept.c += join - cut; kept.d = join; }
                else { kept.b += join - cut; kept.a = join; }
                var course = Course(kept, stretch.CutAtEnd ? stretch.KeptStartElevation : joinElevation, stretch.CutAtEnd ? joinElevation : stretch.KeptEndElevation);
                if (stretch.CutAtEnd) Attach(ref course.m_StartPosition, SiteSnapshot.Pack(stretch.Outer));
                else Attach(ref course.m_EndPosition, SiteSnapshot.Pack(stretch.Outer));
                _definitions.Add(Define(EntityManager, outermost.Prefab, course, random.NextInt(), outermost.Upgrades));
            }
            if (_order.Stretches.Count > 0) Mod.Logger.Info($"Interchange Architect roads: taking up {_removed.Count} city edges on {_order.Stretches.Count} stretches.");
            return null;
        }

        /// <summary>A course along a curve, each end at its own elevation and forced elevated when raised (no joins).</summary>
        internal static NetCourse Course(Bezier4x3 curve, float startElevation, float endElevation)
        {
            bool raised = math.max(startElevation, endElevation) > RaisedElevation;
            return new NetCourse
            {
                m_Curve = curve,
                m_Length = MathUtils.Length(curve),
                m_FixedIndex = -1,
                m_Elevation = float2.zero,
                m_StartPosition = Position(curve.a, MathUtils.StartTangent(curve), 0f, CoursePosFlags.IsFirst, startElevation, raised),
                m_EndPosition = Position(curve.d, MathUtils.EndTangent(curve), 1f, CoursePosFlags.IsLast, endElevation, raised),
            };
        }

        /// <summary>
        /// One CreationDefinition with its course; SubElevation is what the game's net tool sets, so it prices and charges. A road
        /// built back keeps its upgrades: the game copies Upgraded from the definition onto the edge (GridRoadGenerator).
        /// </summary>
        internal static Entity Define(EntityManager entities, Entity prefab, NetCourse course, int seed, CompositionFlags upgrades = default)
        {
            var definition = entities.CreateEntity();
            entities.AddComponentData(definition, new CreationDefinition { m_Prefab = prefab, m_RandomSeed = seed, m_Flags = CreationFlags.SubElevation });
            entities.AddComponent<Updated>(definition);
            entities.AddComponentData(definition, course);
            if (!upgrades.Equals(default(CompositionFlags))) entities.AddComponentData(definition, new Upgraded { m_Flags = upgrades });
            return definition;
        }

        // Each end carries its own height above the ground; an end clearly in the air, and both ends of a raised piece, are forced
        // elevated, so the game builds at the planned heights instead of laying the piece on the ground.
        private static CoursePos Position(float3 position, float3 tangent, float delta, CoursePosFlags flags, float elevation, bool raisedPiece)
        {
            if (elevation > RaisedElevation) flags |= CoursePosFlags.ForceElevatedNode;
            if (raisedPiece) flags |= CoursePosFlags.ForceElevatedEdge;
            return new CoursePos
            {
                m_Entity = Entity.Null,
                m_Position = position,
                m_Rotation = NetUtils.GetNodeRotation(tangent),
                m_CourseDelta = delta,
                m_Elevation = new float2(elevation),
                m_Flags = flags,
                m_ParentMesh = -1,
                m_SplitPosition = 0f,
            };
        }

        /// <summary>Joins a course end to an existing node, or to an edge (split there), by packed id.</summary>
        private void Attach(ref CoursePos course, long node)
        {
            if (node == 0) return;
            var target = SiteSnapshot.Unpack(node);
            // A node or edge gone since the plan: the piece ends beside it rather than on a stranger's road.
            bool isNode = EntityManager.Exists(target) && EntityManager.HasComponent<Node>(target);
            bool isEdge = EntityManager.Exists(target) && EntityManager.HasComponent<Edge>(target) && EntityManager.HasComponent<Curve>(target);
            if (!(isNode || isEdge) || EntityManager.HasComponent<Deleted>(target))
            {
                Mod.Logger.Warn("Interchange Architect roads: a road the build joins has gone; that piece ends beside it instead.");
                return;
            }
            course.m_Entity = target;
            Joins(target);
            if (isNode)
            {
                course.m_Position = EntityManager.GetComponentData<Node>(target).m_Position;
                return;
            }
            // An edge is split where it passes nearest the piece's end, the way the game's own net tool joins the middle of a road.
            var road = EntityManager.GetComponentData<Curve>(target).m_Bezier;
            MathUtils.Distance(road.xz, course.m_Position.xz, out float along);
            course.m_SplitPosition = along;
            course.m_Position = MathUtils.Position(road, along);
        }

        // The game rebuilds round a join: a same-prefab piece carrying straight on merges with the old edge and deletes it, and
        // splitting an edge replaces the edges on either side too (test city, 27 November 2026). So the joined node or edge, its
        // nodes and every edge at those nodes may change.
        // ponytail: one ring round each join; a crossing planned within that ring would slip past the check.
        private void Joins(Entity target)
        {
            var nodes = new List<Entity>();
            if (EntityManager.HasComponent<Node>(target)) nodes.Add(target);
            else
            {
                var ends = EntityManager.GetComponentData<Edge>(target);
                nodes.Add(ends.m_Start);
                nodes.Add(ends.m_End);
            }
            _joined.Add(target);
            foreach (var node in nodes)
            {
                _joined.Add(node);
                if (!EntityManager.HasBuffer<ConnectedEdge>(node)) continue;
                var connected = EntityManager.GetBuffer<ConnectedEdge>(node, true);
                foreach (var edge in connected) _joined.Add(edge.m_Edge);
                // An open end: if our piece carries straight on with its prefab, the game merges the two and this edge goes, so
                // its old line is kept for the undo to put back (GAME-FACTS 12).
                if (connected.Length == 1 && EntityManager.HasComponent<Curve>(connected[0].m_Edge)) RememberOpenEnd(node, connected[0].m_Edge);
            }
        }

        private void RememberOpenEnd(Entity node, Entity edge)
        {
            if (_removed.Contains(edge)) return;
            foreach (var known in _openEnds) if (known.Node == node) return;
            var ends = EntityManager.GetComponentData<Edge>(edge);
            bool farAtStart = ends.m_End == node;
            float Elevation(Entity of) => EntityManager.HasComponent<Elevation>(of) ? math.csum(EntityManager.GetComponentData<Elevation>(of).m_Elevation) * 0.5f : 0f;
            _openEnds.Add((node, edge, EntityManager.GetComponentData<PrefabRef>(edge).m_Prefab, EntityManager.GetComponentData<Curve>(edge).m_Bezier,
                farAtStart ? ends.m_Start : ends.m_End, farAtStart, Elevation(ends.m_Start), Elevation(ends.m_End),
                EntityManager.HasComponent<Upgraded>(edge) ? EntityManager.GetComponentData<Upgraded>(edge).m_Flags : default));
        }

        // ── what was there, and what appeared ──

        private IEnumerable<(Entity Entity, bool IsEdge)> Standing()
        {
            using (var query = EntityManager.CreateEntityQuery(new EntityQueryDesc
            {
                All = new[] { ComponentType.ReadOnly<Edge>(), ComponentType.ReadOnly<Curve>(), ComponentType.ReadOnly<PrefabRef>() },
                None = new[] { ComponentType.ReadOnly<Temp>(), ComponentType.ReadOnly<Deleted>() },
            }))
            using (var edges = query.ToEntityArray(Allocator.Temp))
                foreach (var edge in edges)
                {
                    var box = MathUtils.Bounds(EntityManager.GetComponentData<Curve>(edge).m_Bezier);
                    if (math.any(box.max.xz < _low) || math.any(box.min.xz > _high)) continue;
                    yield return (edge, true);
                }
            using (var query = EntityManager.CreateEntityQuery(new EntityQueryDesc
            {
                All = new[] { ComponentType.ReadOnly<Node>(), ComponentType.ReadOnly<PrefabRef>() },
                None = new[] { ComponentType.ReadOnly<Temp>(), ComponentType.ReadOnly<Deleted>() },
            }))
            using (var nodes = query.ToEntityArray(Allocator.Temp))
                foreach (var node in nodes)
                {
                    var position = EntityManager.GetComponentData<Node>(node).m_Position;
                    if (math.any(position.xz < _low) || math.any(position.xz > _high)) continue;
                    yield return (node, false);
                }
        }

        private void RecordBefore()
        {
            foreach (var (entity, isEdge) in Standing())
            {
                _before.Add(entity);
                if (!isEdge || EntityManager.HasComponent<Owner>(entity)) continue;
                _cityEdgesBefore[entity] = (EntityManager.GetComponentData<PrefabRef>(entity).m_Prefab,
                    MathUtils.Position(EntityManager.GetComponentData<Curve>(entity).m_Bezier, 0.5f));
            }
        }

        /// <summary>
        /// What the build made, by the entities that appeared (GAME-FACTS 13): new edges running along the plan are ours; new edges
        /// that only partly do are city roads the game merged with our pieces; new edges that don't at all are city roads it
        /// renewed. New nodes are ours when every edge at them is.
        /// </summary>
        private void FindBuilt(NetBuildReport report)
        {
            var coverage = new BuildChecks.PlanCoverage(_order.Pieces);
            var builtLines = new List<float3[]>();
            var ours = new HashSet<Entity>();
            var appearedNodes = new List<Entity>();
            // City roads the game made anew: wholly city (renewed) or partly ours (merged with one of our pieces).
            var cityNew = new List<(Entity Edge, List<float3> Samples, bool Mixed)>();
            foreach (var (entity, isEdge) in Standing())
            {
                if (_before.Contains(entity) || EntityManager.HasComponent<Owner>(entity)) continue;
                if (!isEdge) { appearedNodes.Add(entity); continue; }
                var curve = EntityManager.GetComponentData<Curve>(entity).m_Bezier;
                // Every 4 m, so a short piece inside a long merged edge is seen too.
                int steps = math.max(8, (int)math.ceil(MathUtils.Length(curve) / 4f));
                var samples = new List<float3>();
                for (int step = 0; step <= steps; step++) samples.Add(MathUtils.Position(curve, step / (float)steps));
                builtLines.Add(samples.ToArray());
                var kind = BuildChecks.Classify(coverage.Fraction(samples));
                if (kind == BuildChecks.Kind.Ours) { ours.Add(entity); report.Edges.Add(entity); }
                else cityNew.Add((entity, samples, kind == BuildChecks.Kind.Merged));
            }
            // An open end the game merged one of our pieces into: its old edge is gone, and the new edges along its old line
            // (the game may cut the merged edge again where it grew past its longest) include one that is partly ours.
            var claimed = new HashSet<Entity>();
            foreach (var open in _openEnds)
            {
                // The old edge may go, or stay cut short with the merged part a new edge (on the east legs of a T in the fourth
                // build run, 27 November 2026, while the west legs' went): either way it no longer runs where it did.
                bool kept = EntityManager.Exists(open.Edge) && !EntityManager.HasComponent<Deleted>(open.Edge);
                bool cut = kept && !SameCurve(EntityManager.GetComponentData<Curve>(open.Edge).m_Bezier, open.Curve);
                if (kept && !cut) continue;
                var parts = cityNew.Where(edge => !claimed.Contains(edge.Edge) && edge.Samples.Any(sample => Along(open.Curve, sample))).ToList();
                // Or the old edge itself now carries on into our piece: the stem of a T, run 20261130-135947, where the game merged
                // the two, cut the result in two past its longest edge and kept the old edge as the first half. Remove then left
                // that half standing, the road 43 m longer, and the check read the cut as an at-grade join and two pieces missing.
                bool carries = false;
                if (cut)
                {
                    var now = EntityManager.GetComponentData<Curve>(open.Edge).m_Bezier;
                    int steps = math.max(8, (int)math.ceil(MathUtils.Length(now) / 4f));
                    var samples = new List<float3>();
                    for (int step = 0; step <= steps; step++) samples.Add(MathUtils.Position(now, step / (float)steps));
                    carries = coverage.Fraction(samples) > 0.001f;
                    if (carries) builtLines.Add(samples.ToArray());
                }
                if (!carries && !parts.Any(edge => edge.Mixed)) continue;
                var far = open.Far;
                if (!EntityManager.Exists(far) || EntityManager.HasComponent<Deleted>(far)) far = Entity.Null;
                var merged = new MergedEnd
                {
                    Prefab = open.Prefab, OldCurve = open.Curve, FarNode = far, FarAtStart = open.FarAtStart,
                    StartElevation = open.StartElevation, EndElevation = open.EndElevation, Upgrades = open.Upgrades,
                };
                foreach (var part in parts) { merged.Edges.Add(part.Edge); claimed.Add(part.Edge); }
                if (cut) merged.Edges.Add(open.Edge);
                report.Merged.Add(merged);
            }
            // Every edge a stretch took up goes back on undo, along its old line, with whatever city edge now runs along it (the
            // outside part built again, merged or not) taken away first; the outermost from the node the stretch starts at.
            foreach (var stretch in _order.Stretches)
                foreach (var old in stretch.Edges)
                {
                    bool outermost = old == stretch.Edges[stretch.Edges.Count - 1];
                    var far = outermost && EntityManager.Exists(stretch.Outer) && !EntityManager.HasComponent<Deleted>(stretch.Outer) ? stretch.Outer : Entity.Null;
                    var merged = new MergedEnd
                    {
                        Prefab = old.Prefab, OldCurve = old.Curve, FarNode = far, FarAtStart = old.StartNode == stretch.Outer,
                        StartElevation = old.StartElevation, EndElevation = old.EndElevation, Upgrades = old.Upgrades,
                    };
                    foreach (var part in cityNew.Where(edge => !claimed.Contains(edge.Edge) && edge.Samples.Any(sample => Along(old.Curve, sample))).ToList())
                    {
                        merged.Edges.Add(part.Edge);
                        claimed.Add(part.Edge);
                    }
                    report.Merged.Add(merged);
                }
            foreach (var edge in cityNew)
            {
                if (claimed.Contains(edge.Edge)) continue;
                if (!edge.Mixed) { report.Renewed++; continue; }
                var middle = edge.Samples[edge.Samples.Count / 2];
                report.CityRoadsGone.Add($"a road at ({middle.x:0}, {middle.z:0}) partly along the plan that the build can't take back");
                // What the merge left, for the log: where this edge runs, and each open end's old edge and how far off its line.
                var ends = EntityManager.GetComponentData<Edge>(edge.Edge);
                Mod.Logger.Warn($"Interchange Architect roads: unmatched edge from ({edge.Samples[0].x:0.0}, {edge.Samples[0].z:0.0}) to ({edge.Samples[edge.Samples.Count - 1].x:0.0}, {edge.Samples[edge.Samples.Count - 1].z:0.0}), nodes {ends.m_Start}/{ends.m_End}; open ends: "
                    + string.Join("; ", _openEnds.Select(open => $"node {open.Node} old edge {open.Edge} {(EntityManager.Exists(open.Edge) && !EntityManager.HasComponent<Deleted>(open.Edge) ? "kept" : "gone")} from ({open.Curve.a.x:0.0}, {open.Curve.a.z:0.0}) to ({open.Curve.d.x:0.0}, {open.Curve.d.z:0.0}), nearest sample {edge.Samples.Min(sample => MathUtils.Distance(open.Curve.xz, sample.xz, out _)):0.0} m")));
            }
            foreach (var node in appearedNodes)
            {
                if (!EntityManager.HasBuffer<ConnectedEdge>(node)) continue;
                bool allOurs = true;
                foreach (var connected in EntityManager.GetBuffer<ConnectedEdge>(node, true)) allOurs &= ours.Contains(connected.m_Edge);
                if (allOurs) report.Nodes.Add(node);
            }
            // A planned piece counts as built when new edges run along all of it, since the game cuts and merges pieces.
            foreach (var piece in _order.Pieces)
                if (BuildChecks.Covered(piece, builtLines)) report.Built++;
            var mergedEdges = new HashSet<Entity>();
            foreach (var open in _openEnds) mergedEdges.Add(open.Edge);
            foreach (var pair in _cityEdgesBefore)
            {
                if (EntityManager.Exists(pair.Key) && !EntityManager.HasComponent<Deleted>(pair.Key)) continue;
                if (mergedEdges.Contains(pair.Key) || _joined.Contains(pair.Key)) continue;
                // Renewed in place is fine: another edge of the same prefab runs through its middle now.
                if (RenewedAt(pair.Value.Prefab, pair.Value.Middle)) continue;
                report.CityRoadsGone.Add($"a city road at ({pair.Value.Middle.x:0}, {pair.Value.Middle.z:0})");
            }
        }

        private static bool SameCurve(Bezier4x3 a, Bezier4x3 b) =>
            (math.distance(a.a, b.a) < 0.5f && math.distance(a.d, b.d) < 0.5f) || (math.distance(a.a, b.d) < 0.5f && math.distance(a.d, b.a) < 0.5f);

        /// <summary>A point on (within 2 m across, 3 m up) an old edge's line.</summary>
        private static bool Along(Bezier4x3 curve, float3 point)
        {
            float across = MathUtils.Distance(curve.xz, point.xz, out float t);
            return across <= 2f && math.abs(MathUtils.Position(curve, t).y - point.y) <= 3f;
        }

        private bool RenewedAt(Entity prefab, float3 middle)
        {
            foreach (var (entity, isEdge) in Standing())
            {
                if (!isEdge || EntityManager.GetComponentData<PrefabRef>(entity).m_Prefab != prefab) continue;
                var curve = EntityManager.GetComponentData<Curve>(entity).m_Bezier;
                if (MathUtils.Distance(curve.xz, middle.xz, out _) < 1f) return true;
            }
            return false;
        }

        private void DestroyOwnDefinitions()
        {
            foreach (var definition in _definitions)
                if (EntityManager.Exists(definition) && !EntityManager.HasComponent<Deleted>(definition))
                    EntityManager.AddComponent<Deleted>(definition);
            _definitions.Clear();
        }

        private void Finish(string details)
        {
            bool applied = details == "applied";
            var report = new NetBuildReport { Pieces = _order?.Pieces.Count ?? 0, Refused = applied ? 0 : _refusedCount, Refusals = _refusals, RefusalWords = _refusalWords, Applied = applied };
            report.Allowed.AddRange(_allowed);
            if (applied) report.Forced.AddRange(_forced);
            else report.RefusedMarks.AddRange(_refusedMarks);
            try { if (report.Applied) FindBuilt(report); }
            catch (Exception exception) { Mod.Logger.Warn("Interchange Architect roads: finding what was built failed: " + exception.Message); }
            try { DestroyOwnDefinitions(); }
            catch (Exception exception) { Mod.Logger.Warn("Interchange Architect roads: definition cleanup failed: " + exception.Message); }
            try { _tool.Restore(); }
            catch (Exception exception) { Mod.Logger.Warn("Interchange Architect roads: restoring the previous tool failed: " + exception.Message); }
            report.Summary = $"Interchange Architect roads: {report.Built} of {report.Pieces} pieces found built ({report.Edges.Count} new edges, {report.Merged.Count} merged with a city road, {report.Renewed} city edges renewed), {report.Refused} refused"
                + (report.Refusals.Length > 0 ? $" ({report.Refusals})" : "") + (report.Allowed.Count > 0 ? $", {report.Allowed.Count} marks allowed" : "")
                + (report.Forced.Count > 0 ? $", {report.Forced.Count} marks forced" : "") + $"; {details}.";
            if (report.Built < report.Pieces || report.CityRoadsGone.Count > 0) Mod.Logger.Warn(report.Summary); else Mod.Logger.Info(report.Summary);
            foreach (var line in report.CityRoadsGone) Mod.Logger.Warn("Interchange Architect roads: gone after the build: " + line);
            var whenDone = _whenDone;
            _whenDone = null;
            _order = null;
            Busy = false;
            try { whenDone?.Invoke(report); }
            catch (Exception exception) { Mod.Logger.Error(exception, "Interchange Architect roads: completion callback failed"); }
        }

        [Preserve]
        protected override void OnDestroy()
        {
            if (Busy) Finish("system destroyed before the build completed");
            base.OnDestroy();
        }
    }
}
