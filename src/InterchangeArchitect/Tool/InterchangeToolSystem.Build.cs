// Interchange Architect. Original work by TevBenji, 2026-11 (the build chain of Stepped Streets' neighbourhood tool). GPL-3.0.
using System;
using System.Collections.Generic;
using System.Linq;
using Game.Prefabs;
using InterchangeArchitect.Build;
using InterchangeArchitect.Core;
using Unity.Entities;
using Unity.Mathematics;
using static System.FormattableString;

namespace InterchangeArchitect.Tool
{
    /// <summary>
    /// The build, in Stepped Streets' order: the ground first, so ramps sit on graded corridors; then the roads in one go through
    /// the game's own pipeline, behind the error gate; then the checks of what the game really built. Each stage calls back once
    /// and logs a line. A refused build changes nothing: the ground goes back too. Remove last interchange takes away exactly
    /// what the build made, puts back any city road end the game merged with it, and then the ground.
    /// </summary>
    public sealed partial class InterchangeToolSystem
    {
        // Every stage calls back within its own frame limits, so a build with no stage running this long is stuck.
        private const int MostIdleBuildFrames = 300;

        private sealed class BuildRun
        {
            public InterchangePlan Plan;
            public SiteSnapshot Snapshot;
            public float2[] Boundary;
            public TerraformRaster Undo;
            public string GroundLine = "";
            public readonly List<string> Report = new List<string>();
            public bool Removing;
            public NetBuildOrder Order;

            /// <summary>A junction's roads, taken up in an Apply of their own before the ground is shaped; null otherwise.</summary>
            public NetBuildReport TakenUp;
            public LastStretch[] TakenUpStretches = new LastStretch[0];
            public string RoadBuilderStyle = "";
        }

        /// <summary>What the last build made, for Remove last interchange: kept until the next build or another city.</summary>
        internal sealed class BuildRecord
        {
            public float2[] Boundary;
            public OpenEnd[] EndsBefore;

            /// <summary>The ends picked for the build, by place; null when the area was drawn.</summary>
            public float3[] Picked;
            public readonly List<Entity> Edges = new List<Entity>();
            public readonly List<Entity> Nodes = new List<Entity>();
            public readonly List<MergedEnd> Merged = new List<MergedEnd>();
            public TerraformRaster Undo;
            public string Label = "";
            public AfterBuildCheck.Result Checks;
        }

        private BuildRun run;
        private int idleBuildFrames;

        internal BuildRecord LastBuild { get; private set; }

        /// <summary>The last build's or removal's report lines and whether its checks passed, for the test runner.</summary>
        internal AfterBuildCheck.Result LastChecks { get; private set; }
        internal NetBuildReport LastNetReport { get; private set; }
        internal string LastRemoval { get; private set; } = "";

        private bool BuildersBusy() =>
            World.GetOrCreateSystemManaged<NetBuildSystem>().Busy || World.GetOrCreateSystemManaged<RemoveBuildSystem>().Busy
            || World.GetOrCreateSystemManaged<TerrainBuildSystem>().Busy;

        public void Build()
        {
            try
            {
                var plan = ShownPlan;
                if (State.Stage != ToolStage.Planned || plan == null || !plan.Buildable) { Message("Draw an area over open road ends and wait for a design before building."); return; }
                if (BuildersBusy()) { Message("Still building. Wait until it is done."); return; }
                if ((Mod.Settings?.PlanSignature() ?? "") != plannedSignature)
                {
                    Replan();
                    Message("The settings changed, so the design was made again. Look at it, then press Build.");
                    return;
                }
                // Roads can change while the plan is on show; the build joins them by id, so it must be the same site.
                var fresh = SiteSnapshot.Capture(EntityManager, World, corners.ToArray(), PickedEnds);
                if (PlannedSnapshot == null || fresh.Fingerprint != PlannedSnapshot.Fingerprint)
                {
                    Replan();
                    Message("The roads in the area changed, so the design was made again. Look at it, then press Build.");
                    return;
                }
                LastChecks = null;
                LastNetReport = null;
                run = new BuildRun { Plan = plan, Snapshot = fresh, Boundary = corners.ToArray() };
                idleBuildFrames = 0;
                State.Report = new string[0];
                State.Stage = ToolStage.Building;
                State.CanBuild = false;
                State.Progress = 0.05f;
                Log(Invariant($"build: {plan.Label}, {plan.Pieces.Count} pieces, {plan.Joints.Count} joints, ground {(PlannedRequest?.ShapeGround == true && plan.Ground != null ? "shaped" : "as it is")}"));
                var raster = PlannedRequest?.ShapeGround == true && plan.Ground != null
                    ? TerraformRaster.FromNodes(plan.Ground.Origin, plan.Ground.Cell, plan.Ground.Columns, plan.Ground.Rows, plan.Ground.Target) : null;
                var terrain = World.GetOrCreateSystemManaged<TerrainBuildSystem>();
                // The ground as it is now wherever the plan changes it or a road of it lies on the ground: what Remove puts back.
                run.Undo = Footprint(plan, raster).Undo(terrain.LiveGround());
                // A junction's roads run through the middle of the ground the design shapes, and a road holds the ground under it
                // level (the junction site was 8.5 m off its fill under them): they go first, in an Apply of their own.
                var junction = fresh.Ends.Any(end => end.AtJunction) ? LastStretch.TakenUp(plan, fresh) : new LastStretch[0];
                if (junction.Length > 0)
                {
                    run.TakenUpStretches = junction;
                    State.Summary = Localization.Text("IA.Summary.TakingUp");
                    Touch();
                    World.GetOrCreateSystemManaged<NetBuildSystem>().Begin(new NetBuildOrder { Stretches = junction }, taken => AfterTakingUp(taken, raster));
                    return;
                }
                ShapeGround(raster);
            }
            catch (Exception exception) { BuildFailed(exception, "The build could not start. Nothing was changed."); }
        }

        private void ShapeGround(TerraformRaster raster)
        {
            if (raster == null) { AfterGround(null); return; }
            var terrain = World.GetOrCreateSystemManaged<TerrainBuildSystem>();
            LogGround(raster, raster.Undo(terrain.LiveGround()));
            State.Summary = Localization.Text("IA.Summary.ShapingGround");
            Touch();
            terrain.Begin(raster, AfterGround);
        }

        /// <summary>The junction's roads are up: the design's pieces join the parts left outside where they were cut, then the ground.</summary>
        private void AfterTakingUp(NetBuildReport taken, TerraformRaster raster)
        {
            try
            {
                if (run == null || State.Stage != ToolStage.Building) return;
                Log("junction taken up: " + taken.Summary);
                if (!taken.Applied)
                {
                    run.TakenUpStretches = new LastStretch[0];
                    run.Report.Insert(0, "Nothing was built. " + (taken.Refused > 0 ? "The game refused to take up the junction: " + taken.Refusals + "." : "It stopped: " + taken.Summary));
                    FinishBuild(false, "Not built: the junction could not be taken up. Nothing changed.");
                    return;
                }
                run.TakenUp = taken;
                var nodes = taken.Merged.SelectMany(merged => merged.Edges).Where(edge => EntityManager.Exists(edge) && EntityManager.HasComponent<Game.Net.Edge>(edge))
                    .SelectMany(edge => new[] { EntityManager.GetComponentData<Game.Net.Edge>(edge).m_Start, EntityManager.GetComponentData<Game.Net.Edge>(edge).m_End }).Distinct().ToList();
                foreach (var stretch in run.TakenUpStretches.Where(stretch => stretch.Kept.HasValue))
                {
                    float3 cut = stretch.CutPoint;
                    var node = nodes.FirstOrDefault(candidate => EntityManager.HasComponent<Game.Net.Node>(candidate)
                        && math.distance(EntityManager.GetComponentData<Game.Net.Node>(candidate).m_Position.xz, cut.xz) < 1.5f);
                    if (node == Entity.Null) continue;
                    foreach (var piece in run.Plan.Pieces)
                    {
                        if (math.distance(piece.Start.xz, cut.xz) < 1.5f) piece.StartNode = SiteSnapshot.Pack(node);
                        if (math.distance(piece.End.xz, cut.xz) < 1.5f) piece.EndNode = SiteSnapshot.Pack(node);
                    }
                }
                ShapeGround(raster);
            }
            catch (Exception exception) { BuildFailed(exception, "The junction was taken up, but the build could not go on. Remove last interchange can't put it back; the log has the details."); }
        }

        private static TerraformRaster Footprint(InterchangePlan plan, TerraformRaster ground)
        {
            float2 low = float.MaxValue, high = float.MinValue;
            var roads = new List<(float3[] Line, float[] Elevation, float HalfWidth)>();
            foreach (var piece in plan.Pieces)
            {
                var line = new float3[9];
                var elevation = new float[9];
                for (int step = 0; step <= 8; step++)
                {
                    line[step] = BuildChecks.Bezier(piece.Start, piece.StartControl, piece.EndControl, piece.End, step / 8f);
                    elevation[step] = math.lerp(piece.StartElevation, piece.EndElevation, step / 8f);
                    low = math.min(low, line[step].xz);
                    high = math.max(high, line[step].xz);
                }
                // The road, its shoulders and the slope the game flattens beside it.
                roads.Add((line, elevation, piece.Width * 0.5f + 6f));
            }
            if (ground != null)
            {
                low = math.min(low, ground.Origin);
                high = math.max(high, ground.Origin + new float2(ground.Width, ground.Height) * ground.Cell);
            }
            return TerraformRaster.Footprint(roads, 4f, low - 20f, high + 20f, ground == null ? (Func<float2, bool>)null : ground.Changes);
        }

        /// <summary>How much ground the build moves, and the biggest change and where: a target far off the ground is a planning slip.</summary>
        private static void LogGround(TerraformRaster raster, TerraformRaster undo)
        {
            int count = 0;
            float low = float.MaxValue, high = float.MinValue, biggest = 0f;
            float2 at = float2.zero;
            for (int index = 0; index < raster.Target.Length; index++)
            {
                if (!math.isfinite(raster.Target[index]) || !math.isfinite(undo.Target[index])) continue;
                count++;
                low = math.min(low, raster.Target[index]);
                high = math.max(high, raster.Target[index]);
                float change = raster.Target[index] - undo.Target[index];
                if (math.abs(change) > math.abs(biggest)) { biggest = change; at = raster.Center(index % raster.Width, index / raster.Width); }
            }
            Log(Invariant($"ground: {count} of {raster.Count} texels at {raster.Cell:0.#} m change, targets {low:0.0} to {high:0.0} m, the biggest change {biggest:+0.0;-0.0} m at ({at.x:0}, {at.y:0})"));
        }

        private void AfterGround(TerrainBuildReport ground)
        {
            try
            {
                if (run == null || State.Stage != ToolStage.Building) return;
                if (ground != null)
                {
                    Log("ground: " + ground.Summary);
                    // Keep going: a ramp on ground a little off its plan still works, and the roads level their own beds.
                    run.GroundLine = ground.Reached ? "The ground is shaped." : Invariant($"The ground is shaped, at worst {ground.WorstError:0.0} m off its plan.");
                }
                State.Progress = 0.4f;
                State.Summary = Localization.Text("IA.Summary.BuildingRoads");
                Touch();
                var order = new NetBuildOrder { Pieces = run.Plan.Pieces, Joints = run.Plan.Joints };
                // A design made with roads' last stretches rebuilt takes up, in the same Apply, those it rebuilds and no others.
                order.Stretches = run.TakenUp != null ? new LastStretch[0] : LastStretch.TakenUp(run.Plan, run.Snapshot);
                // The legs' own prefabs by entity: Road Builder renames a road when the player edits it.
                for (int index = 0; index < run.Snapshot.Ends.Length; index++)
                    if (run.Snapshot.Ends[index].Prefab.Length > 0) order.Prefabs[run.Snapshot.Ends[index].Prefab] = run.Snapshot.EndPrefabs[index];
                RoadBuilderStandIns(order);
                run.Order = order;
                World.GetOrCreateSystemManaged<NetBuildSystem>().Begin(order, AfterRoads);
            }
            catch (Exception exception) { BuildFailed(exception, "The roads could not be built."); }
        }

        /// <summary>
        /// When the legs are Road Builder highways and Road Builder is loaded, the ramps (the game's one-way highways in the plan)
        /// become Road Builder roads in the legs' own style; on any failure they stay the game's own.
        /// </summary>
        private void RoadBuilderStandIns(NetBuildOrder order)
        {
            var prefabs = World.GetOrCreateSystemManaged<PrefabSystem>();
            // ponytail: one style per interchange, the commonest Road Builder highway among the legs.
            PrefabBase style = null;
            var counts = new Dictionary<PrefabBase, int>();
            foreach (var prefab in run.Snapshot.EndPrefabs)
            {
                if (!prefabs.TryGetPrefab<PrefabBase>(prefab, out var leg) || leg == null || !RoadBuilderRamps.IsRoadBuilderRoad(leg)) continue;
                if (!EntityManager.HasComponent<RoadData>(prefab) || (EntityManager.GetComponentData<RoadData>(prefab).m_Flags & Game.Prefabs.RoadFlags.UseHighwayRules) == 0) continue;
                counts.TryGetValue(leg, out int count);
                counts[leg] = count + 1;
            }
            if (counts.Count > 0) style = counts.OrderByDescending(pair => pair.Value).First().Key;
            if (style == null) return;
            var made = new List<string>();
            foreach (var piece in run.Plan.Pieces)
            {
                if (!piece.Prefab.StartsWith("Highway Oneway - ", StringComparison.Ordinal) || order.Prefabs.ContainsKey(piece.Prefab) || order.Pending.ContainsKey(piece.Prefab)) continue;
                var ramp = RoadBuilderRamps.Ramp(World, style, piece.Lanes, out string why);
                if (ramp == null)
                {
                    run.Report.Add("Road Builder ramps: the game's own highways instead (" + why + ").");
                    Log("Road Builder ramp for '" + piece.Prefab + "' failed: " + why);
                    return;
                }
                order.Pending[piece.Prefab] = ramp;
                made.Add(piece.Prefab);
            }
            if (made.Count > 0) run.RoadBuilderStyle = style.name;
        }

        private void AfterRoads(NetBuildReport roads)
        {
            try
            {
                if (run == null || State.Stage != ToolStage.Building) return;
                Log("roads: " + roads.Summary);
                LastNetReport = roads;
                foreach (var line in roads.Allowed) Log("allowed: " + line);
                if (!roads.Applied)
                {
                    run.Report.Insert(0, "Nothing was built. " + Refusal(roads, Middle(run.Boundary)));
                    // The ground goes back first; a junction taken up before the build comes back after it, on the old ground, as
                    // Remove does (a road holds the ground under it at its own height).
                    var taken = run.TakenUp;
                    void Done()
                    {
                        if (taken == null) { FinishBuild(false, "Not built: the game refused parts of this design. Nothing changed."); return; }
                        State.Summary = Localization.Text("IA.Summary.PuttingJunctionBack");
                        Touch();
                        World.GetOrCreateSystemManaged<RemoveBuildSystem>().Begin(new Entity[0], taken.Merged, back =>
                        {
                            Log("junction put back: " + back.Summary);
                            if (back.Applied) { FinishBuild(false, "Not built: the game refused parts of this design. Nothing changed."); return; }
                            // Not back: a record of the junction's roads, so Remove last interchange can build them again.
                            var record = new BuildRecord { Boundary = run.Boundary, EndsBefore = run.Snapshot.Ends, Label = "the junction's old roads", Picked = PickedEnds?.ToArray() };
                            record.Merged.AddRange(taken.Merged);
                            LastBuild = record;
                            run.Report.Add("The junction's old roads aren't back yet. Press Remove last interchange to build them again.");
                            FinishBuild(false, "Not built, and the junction's old roads aren't back yet: press Remove last interchange.");
                        });
                    }
                    if (run.Undo != null)
                    {
                        State.Summary = Localization.Text("IA.Summary.PuttingGroundBack");
                        Touch();
                        World.GetOrCreateSystemManaged<TerrainBuildSystem>().Begin(run.Undo, ground =>
                        {
                            Log("ground put back: " + ground.Summary);
                            Done();
                        });
                        return;
                    }
                    Done();
                    return;
                }
                // The ends the design joined: where the rebuilt roads start, for those it rebuilt.
                var rebuilt = run.Plan.RebuildsEnds(run.Snapshot.Ends);
                var ends = run.Snapshot.Ends.Select((end, index) => rebuilt[index] ? end.Back : end).ToArray();
                var checks = AfterBuildCheck.Run(EntityManager, World.GetOrCreateSystemManaged<PrefabSystem>(), run.Plan, ends, run.Snapshot.EndClasses, roads);
                LastChecks = checks;
                var (ramps, bridges, levels) = BuildChecks.Count(run.Plan);
                string summary = $"Built: {BuildChecks.Words(ramps, "ramp")}{BuildChecks.Links(run.Plan)}, {BuildChecks.Words(bridges, "bridge")}, {BuildChecks.Words(levels, "level")}.";
                var record = new BuildRecord
                {
                    Boundary = run.Boundary, EndsBefore = run.Snapshot.Ends, Undo = run.Undo, Label = run.Plan.Label, Checks = checks,
                    Picked = PickedEnds?.ToArray(),
                };
                record.Edges.AddRange(roads.Edges);
                record.Nodes.AddRange(roads.Nodes);
                if (run.TakenUp == null) record.Merged.AddRange(roads.Merged);
                else
                {
                    // The junction's old roads go back whole on undo; a piece of ours the game merged with a part left outside the
                    // cut is ours to take away first.
                    record.Merged.AddRange(run.TakenUp.Merged);
                    var cuts = run.TakenUpStretches.Where(stretch => stretch.Kept.HasValue).Select(stretch => stretch.CutPoint).ToList();
                    foreach (var merged in roads.Merged)
                        if (cuts.Any(cut => math.distance(cut.xz, merged.OldCurve.a.xz) < 1.5f || math.distance(cut.xz, merged.OldCurve.d.xz) < 1.5f)) record.Edges.AddRange(merged.Edges);
                        else record.Merged.Add(merged);
                }
                LastBuild = record;
                run.Report.Insert(0, summary);
                run.Report.AddRange(LastStretch.Words(run.TakenUp != null ? run.TakenUpStretches : run.Order.Stretches).Take(1));
                run.Report.AddRange(checks.Lines);
                if (run.GroundLine.Length > 0) run.Report.Add(run.GroundLine);
                if (run.RoadBuilderStyle.Length > 0)
                    run.Report.Add(run.Order.FellBack.Count == 0 ? $"Ramps made in the style of the Road Builder highway '{run.RoadBuilderStyle}'."
                        : "Road Builder's ramps weren't ready in time, so the ramps are the game's own highways.");
                if (roads.Allowed.Count > 0) run.Report.Add($"{BuildChecks.Words(roads.Allowed.Count, "harmless mark")} of the game's let through (the log lists them).");
                // Anarchy: what the game objected to and where, so the player can fix it by hand.
                if (roads.Forced.Count > 0 || roads.UnnamedForced > 0)
                {
                    var places = ErrorGate.Lines(roads.Forced, Middle(run.Boundary));
                    if (roads.UnnamedForced > 0) places.Add($"{BuildChecks.Words(roads.UnnamedForced, "piece")} the game marked without saying why");
                    run.Report.Add("Anarchy: built though the game objected. Check these spots and fix them by hand: " + string.Join("; ", places) + ".");
                }
                foreach (var line in checks.Lines) Log("check: " + line);
                FinishBuild(true, summary);
            }
            catch (Exception exception) { BuildFailed(exception, "The roads were built, but checking them failed. The log has the details."); }
        }

        private void FinishBuild(bool built, string summary)
        {
            State.Report = run?.Report.ToArray() ?? new string[0];
            bool removing = run?.Removing == true;
            run = null;
            State.Progress = 1f;
            State.CanRemove = LastBuild != null;
            State.RemoveSummary = RemoveSummary();
            if (built)
            {
                // The ends it joined are no longer open: the plan is spent, and Build stays off until the area is planned again.
                Plan = null;
                designs.Clear();
                designIndex = 0;
                PlannedSnapshot = null;
                State.Stage = ToolStage.Built;
                State.Summary = summary;
                State.CanBuild = false;
                Touch();
                Log(summary);
                return;
            }
            // Not built, or removed: the area is still drawn, so plan it again (the site may have changed).
            Log(summary);
            State.Stage = ToolStage.Drawing;
            var report = State.Report;
            Replan();
            State.Report = report;
            if (!removing) Message(summary);
            Touch();
        }

        private string RemoveSummary()
        {
            var record = LastBuild;
            if (record == null) return "";
            string text = $"the last interchange ({(record.Label.Length > 0 ? record.Label + ", " : "")}{BuildChecks.Words(record.Edges.Count + record.Merged.Count, "road piece")}";
            return text + (record.Undo != null ? ") and puts the ground back" : ")");
        }

        /// <summary>Removes what the last build made, builds back any city road end it merged, then puts the ground back.</summary>
        public void RemoveLast()
        {
            try
            {
                if (State.Stage == ToolStage.Building || BuildersBusy()) { Message("Still building. Wait until it is done."); return; }
                var record = LastBuild;
                if (record == null) { Message("There is nothing to remove. Remove works on the last build until the next one, or until you load a city."); return; }
                run = new BuildRun { Removing = true, Boundary = record.Boundary };
                idleBuildFrames = 0;
                State.Stage = ToolStage.Building;
                State.Progress = 0.1f;
                State.Summary = Localization.Text("IA.Summary.Removing");
                State.Report = new string[0];
                Touch();
                var targets = record.Edges.Concat(record.Nodes).Where(entity => EntityManager.Exists(entity)).ToList();
                Log(Invariant($"removing the last interchange: {record.Edges.Count} edges, {record.Nodes.Count} nodes, {record.Merged.Count} city road ends to build back"));
                // Ours and the city edges merged with ours go first; the ground goes back; then the city's roads are built again on
                // it, so a road's level bed doesn't hold the ground off its old shape.
                targets.AddRange(record.Merged.SelectMany(merged => merged.Edges).Where(entity => EntityManager.Exists(entity)));
                World.GetOrCreateSystemManaged<RemoveBuildSystem>().Begin(targets, null, AfterRemovingRoads);
            }
            catch (Exception exception) { BuildFailed(exception, "The interchange could not be removed. The log has the details."); }
        }

        private void AfterRemovingRoads(RemoveBuildReport removal)
        {
            try
            {
                if (run == null || !run.Removing) return;
                Log("removal: " + removal.Summary);
                var record = LastBuild;
                if (!removal.Applied || removal.Removed < removal.Requested)
                {
                    // The ground stays under what still stands, and the record keeps it so Remove can try again.
                    string why = removal.Applied ? $"Removed {removal.Removed} of {BuildChecks.Words(removal.Requested, "road piece")}." : "The removal stopped before the game applied it, so nothing changed.";
                    if (removal.Applied && record != null) KeepStanding(record);
                    run.Report.Add(why + " Press Remove last interchange again.");
                    FinishBuild(false, "Not removed: " + why);
                    return;
                }
                run.Report.Add($"Removed {BuildChecks.Words(removal.Requested, "road piece")}.");
                var undo = record?.Undo;
                if (undo == null) { AfterRemovingGround(null); return; }
                State.Progress = 0.6f;
                State.Summary = Localization.Text("IA.Summary.PuttingGroundBack");
                Touch();
                World.GetOrCreateSystemManaged<TerrainBuildSystem>().Begin(undo, AfterRemovingGround);
            }
            catch (Exception exception) { BuildFailed(exception, "The interchange could not be removed. The log has the details."); }
        }

        /// <summary>
        /// After a removal the game applied only in part: the record keeps what still stands. The city's roads are built back
        /// only after the ground, so every merged record stays, with just its edges still standing to remove.
        /// </summary>
        private void KeepStanding(BuildRecord record)
        {
            bool Standing(Entity entity) => EntityManager.Exists(entity) && !EntityManager.HasComponent<Game.Common.Deleted>(entity);
            foreach (var merged in record.Merged) merged.Edges.RemoveAll(entity => !Standing(entity));
            record.Edges.RemoveAll(entity => !Standing(entity));
            record.Nodes.RemoveAll(entity => !Standing(entity));
        }

        private void AfterRemovingGround(TerrainBuildReport ground)
        {
            try
            {
                if (run == null || !run.Removing) return;
                var record = LastBuild;
                if (ground != null)
                {
                    Log("ground put back: " + ground.Summary);
                    run.Report.Add(ground.Reached ? "The ground is back as it was." : Invariant($"The ground is back, at worst {ground.WorstError:0.0} m off."));
                }
                if (record.Merged.Count == 0) { AfterBuildingBack(null); return; }
                State.Progress = 0.8f;
                State.Summary = Localization.Text("IA.Summary.BuildingRoadsBack");
                Touch();
                World.GetOrCreateSystemManaged<RemoveBuildSystem>().Begin(new Entity[0], record.Merged, AfterBuildingBack);
            }
            catch (Exception exception) { BuildFailed(exception, "The interchange was removed, but putting your roads back failed. The log has the details."); }
        }

        private void AfterBuildingBack(RemoveBuildReport rebuilt)
        {
            try
            {
                if (run == null || !run.Removing) return;
                var record = LastBuild;
                if (rebuilt != null)
                {
                    Log("roads built back: " + rebuilt.Summary);
                    // The interchange is gone but the old roads aren't back: the record stays, so Remove can build them again.
                    if (!rebuilt.Applied)
                    {
                        run.Report.Add("Your old roads aren't back yet. Press Remove last interchange again to build them.");
                        FinishBuild(false, "Not finished: your old roads aren't back yet.");
                        return;
                    }
                }
                // The open ends the build joined should all be there again, as they were.
                // With the picked ends again: a junction the interchange replaced is back when its roads read as its arms.
                var now = SiteSnapshot.Capture(EntityManager, World, record.Boundary, record.Picked);
                int back = 0;
                foreach (var before in record.EndsBefore)
                    if (now.Ends.Any(end => math.distance(end.Position.xz, before.Position.xz) < 1f && end.Prefab == before.Prefab
                        && end.LanesIn == before.LanesIn && end.LanesOut == before.LanesOut)) back++;
                LastRemoval = $"{back} of {record.EndsBefore.Length} open ends back, {now.Ends.Length} found";
                run.Report.Add(back == record.EndsBefore.Length ? $"All {BuildChecks.Words(back, "open road end")} are back."
                    : $"{back} of {BuildChecks.Words(record.EndsBefore.Length, "open road end")} are back as they were.");
                LastBuild = null;
                FinishBuild(false, "Removed the last interchange.");
            }
            catch (Exception exception) { BuildFailed(exception, "The interchange was removed, but checking the site failed. The log has the details."); }
        }

        /// <summary>A build or removal no stage is working on any more is stuck: say so rather than wait for ever.</summary>
        private void WatchBuild()
        {
            if (State.Stage != ToolStage.Building || run == null) { idleBuildFrames = 0; return; }
            if (BuildersBusy()) { idleBuildFrames = 0; return; }
            if (++idleBuildFrames < MostIdleBuildFrames) return;
            Mod.Logger.Warn("Interchange Architect: the build stopped with no stage running.");
            run.Report.Add("The build stopped part way. The log has the details.");
            FinishBuild(false, "The build stopped part way. The log has the details.");
        }

        private void BuildFailed(Exception exception, string message)
        {
            Mod.Logger.Error(exception, "Interchange Architect: " + message);
            run = null;
            State.Stage = ToolStage.Failed;
            State.Summary = message;
            State.CanRemove = LastBuild != null;
            State.RemoveSummary = RemoveSummary();
            Message(message);
            Touch();
        }

        /// <summary>A new city: the record's entities belong to the old one.</summary>
        private void ResetBuild()
        {
            run = null;
            LastBuild = null;
            LastChecks = null;
            LastNetReport = null;
            State.CanRemove = false;
            State.RemoveSummary = "";
            State.Report = new string[0];
            State.Progress = 0f;
        }

        /// <summary>The middle of the drawn area, for saying where things are.</summary>
        private static float2 Middle(float2[] boundary)
        {
            if (boundary == null || boundary.Length == 0) return float2.zero;
            float2 low = boundary[0], high = boundary[0];
            foreach (var corner in boundary) { low = math.min(low, corner); high = math.max(high, corner); }
            return (low + high) * 0.5f;
        }

        /// <summary>Why nothing was built, in plain words, with the places the game said no.</summary>
        private static string Refusal(NetBuildReport roads, float2 middle)
        {
            if (roads.RefusedMarks.Count > 0)
                return ErrorGate.Why(roads.RefusedMarks) + " Where: " + string.Join("; ", ErrorGate.Lines(roads.RefusedMarks, middle)) + ".";
            if (roads.RefusalWords.Length > 0) return roads.RefusalWords;
            return "It stopped: " + roads.Summary;
        }
    }
}
