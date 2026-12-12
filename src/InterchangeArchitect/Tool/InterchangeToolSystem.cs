// Interchange Architect. Original work by TevBenji, 2026-11 (the area editing from Stepped Streets' neighbourhood tool). GPL-3.0.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Colossal.Serialization.Entities;
using Game;
using Game.Common;
using Game.Input;
using Game.Prefabs;
using Game.Tools;
using InterchangeArchitect.Core;
using Unity.Entities;
using Unity.Jobs;
using Unity.Mathematics;
using UnityEngine.InputSystem;
using UnityEngine.Scripting;
using static System.FormattableString;

namespace InterchangeArchitect.Tool
{
    /// <summary>
    /// The interchange tool: the player draws an area over the open ends of roads, the tool reads those ends and the planner
    /// works on them on a worker thread. Click places corners; clicking the first corner (or Enter) closes the area; dragging a
    /// corner, or the middle of an edge, reshapes it; right-click removes a corner; Ctrl+Z undoes; Esc steps back.
    /// </summary>
    public sealed partial class InterchangeToolSystem : ToolBaseSystem
    {
        // A big stack or a trumpet with long ramps still fits in well under this.
        private const float LargestSide = 3000f;
        private readonly List<float2> corners = new List<float2>();
        private readonly List<(float2[] Corners, bool Closed, float3[] Picked, float Margin, bool Picking)> history = new List<(float2[], bool, float3[], float, bool)>();
        private readonly RightClickGesture rightClick = new RightClickGesture();
        private bool areaClosed;
        private int dragging = -1;
        private float2[] beforeDrag;
        private float2 dragStart;
        private float nextErrorLog;

        // Planning on the worker: the latest request wins.
        private Task<InterchangePlan> planTask;
        private CancellationTokenSource planCancel;
        private bool replanOnOpen;
        private int requestedVersion, taskVersion;
        private SiteSnapshot taskSnapshot;
        private PlanRequest taskRequest;
        private string taskSignature;

        // The plan and its alternatives, best first; Next design steps through them.
        private readonly List<InterchangePlan> designs = new List<InterchangePlan>();
        private int designIndex;
        private string plannedSignature;

        // Picking (the default way to start): the open ends the player clicked, by place, and the area round them that the tool
        // works out itself, grown when the design needs more room.
        private const float PickMargin = 60f;
        // A click on open ground picks up every open end this near.
        private const float PickRadius = 500f;
        // A divided highway's other carriageway ends this near, heading the same way: picked with it.
        private const float PartnerReach = 60f;
        private static readonly float[] PickSteps = { 60f, 120f, 200f, 320f, 480f };
        private readonly List<float3> picked = new List<float3>();
        private float pickMargin = PickMargin;
        private bool autoGrown;

        /// <summary>Said first on the plan after anarchy grew a drawn area (AdoptRoom), then dropped.</summary>
        private string anarchyNote;

        // How much more room every turn needs, found on a worker after the plan is on show.
        private Task<(float Metres, string Line)> roomTask;
        private CancellationTokenSource roomCancel;
        private int roomVersion;
        private bool roomOnOpen;

        public ToolState State { get; } = new ToolState();
        public override string toolID => "Interchange Architect";
        public override PrefabBase GetPrefab() => null;
        public override bool TrySetPrefab(PrefabBase prefab) => false;
        internal bool IsActive => m_ToolSystem != null && m_ToolSystem.activeTool == this;
        internal IReadOnlyList<float2> Corners => corners;
        internal bool AreaClosed => areaClosed;
        internal int HoveredCorner { get; private set; } = -1;
        internal float3? Cursor { get; private set; }

        /// <summary>The corner the cursor has snapped to, for the preview's ring; null when it is free.</summary>
        internal float2? Snapped { get; private set; }

        /// <summary>World metres the picking reaches this frame; the preview sizes its lines from it.</summary>
        internal float Reach { get; private set; } = 6f;

        /// <summary>The open ends of the area as last read, shown by the preview before and after planning.</summary>
        internal SiteSnapshot Snapshot { get; private set; }

        internal InterchangePlan Plan { get; private set; }

        /// <summary>The design on show: the plan itself or one of its alternatives. What Build builds.</summary>
        internal InterchangePlan ShownPlan => designs.Count > 0 ? designs[math.clamp(designIndex, 0, designs.Count - 1)] : Plan;

        /// <summary>The request the current plan was made from.</summary>
        internal PlanRequest PlannedRequest { get; private set; }

        /// <summary>The snapshot the current plan was made from: a build compares a fresh one's fingerprint with it.</summary>
        internal SiteSnapshot PlannedSnapshot { get; private set; }

        [Preserve]
        protected override void OnCreate()
        {
            try { base.OnCreate(); }
            catch (Exception exception)
            {
                Fail(exception, "The interchange tool could not be created.");
                Enabled = false;
            }
        }

        public void Toggle()
        {
            if (IsActive) Close(); else Open();
        }

        public void Open()
        {
            try
            {
                m_ToolSystem.activeTool = this;
                RefreshStage();
                // The Options page saves without telling the tool, so a plan made under other settings is planned again.
                bool stale = Plan != null && plannedSignature != (Mod.Settings?.PlanSignature() ?? "");
                if (replanOnOpen || stale) { replanOnOpen = false; roomOnOpen = false; Replan(); }
                else if (roomOnOpen) { roomOnOpen = false; StartRoom(Plan, PlannedRequest); }
            }
            catch (Exception exception) { Fail(exception, "The interchange tool could not open."); }
        }

        public void Close()
        {
            try
            {
                // A build runs on without the tool: its stages call back to finish it, keep its undo record and put the ground back
                // if the game refuses it, and the panel stays to show how it went.
                if (State.Stage != ToolStage.Building) State.Stage = ToolStage.Closed;
                if (IsActive) m_ToolSystem.activeTool = m_DefaultToolSystem;
                Touch();
            }
            catch (Exception exception) { Fail(exception, "The interchange tool could not close."); }
        }

        /// <summary>Shows the next design of the plan's alternatives, wrapping round to the best.</summary>
        public void NextDesign()
        {
            if (State.Stage != ToolStage.Planned || designs.Count < 2) return;
            designIndex = (designIndex + 1) % designs.Count;
            ShowDesign();
            Log(Invariant($"design {designIndex + 1} of {designs.Count}: {ShownPlan.Label}, {ShownPlan.Pieces.Count} pieces, score {ShownPlan.Score:0.00}"));
        }

        /// <summary>A plan setting changed in the panel: plan again with it.</summary>
        public void SettingsChanged()
        {
            if (State.Stage == ToolStage.Building) { Message("The new settings will apply to the next plan."); return; }
            if (areaClosed) Replan();
        }

        /// <summary>Clears the area (undoable) and its plan.</summary>
        public void ClearArea()
        {
            if (State.Stage == ToolStage.Building) return;
            State.Report = new string[0];
            if (corners.Count > 0 || picked.Count > 0) Remember();
            ResetPick();
            corners.Clear();
            picked.Clear();
            pickMargin = PickMargin;
            laneChoices.Clear();
            laneEnd = null;
            areaClosed = false;
            dragging = -1;
            Replan();
        }

        public void CloseArea()
        {
            if (areaClosed || State.Stage == ToolStage.Building || State.Picking) return;
            if (corners.Count < 3) { Message("Place at least three corners first."); return; }
            if (SiteGeometry.CrossesItself(corners, true)) { Message("The outline crosses itself. Move a corner first."); return; }
            Remember();
            areaClosed = true;
            autoGrown = false;
            Replan();
        }

        public void Undo()
        {
            if (history.Count == 0 || State.Stage == ToolStage.Building) return;
            var last = history[history.Count - 1];
            history.RemoveAt(history.Count - 1);
            corners.Clear();
            corners.AddRange(last.Corners);
            areaClosed = last.Closed;
            picked.Clear();
            picked.AddRange(last.Picked);
            pickMargin = last.Margin;
            // Picked ends belong to picking: back in the mode they were saved in, or a drawn area would join every end in it.
            State.Picking = last.Picking;
            dragging = -1;
            Replan();
        }

        [Preserve]
        protected override void OnStartRunning()
        {
            try
            {
                base.OnStartRunning();
                EnableActions(true);
                if (State.Stage == ToolStage.Closed) RefreshStage();
            }
            catch (Exception exception) { Fail(exception, "The interchange tool could not start."); }
        }

        [Preserve]
        protected override void OnStopRunning()
        {
            try
            {
                applyMode = ApplyMode.None;
                EnableActions(false);
                rightClick.Reset();
                // A drag cut short goes back, or the outline would no longer match its plan.
                if (dragging >= 0) RestoreDrag();
                Cursor = null;
                HoveredCorner = -1;
                // A plan still being worked out stops with the tool and starts again when it opens: no planning in the
                // background while the player does something else.
                if (State.Stage != ToolStage.Building && planTask != null && !planTask.IsCompleted)
                {
                    planCancel?.Cancel();
                    planCancel = null;
                    planTask = null;
                    replanOnOpen = true;
                }
                if (roomTask != null && !roomTask.IsCompleted)
                {
                    roomCancel?.Cancel();
                    roomTask = null;
                    roomOnOpen = true;
                }
                // The invisible build tool briefly owns the tool slot while a build stage applies.
                if (State.Stage != ToolStage.Building) State.Stage = ToolStage.Closed;
                Touch();
                base.OnStopRunning();
            }
            catch (Exception exception) { Fail(exception, "The interchange tool could not stop cleanly."); }
        }

        public override void InitializeRaycast()
        {
            try
            {
                base.InitializeRaycast();
                // Picking clicks roads as well as the ground.
                m_ToolRaycastSystem.typeMask = State.Picking ? TypeMask.Terrain | TypeMask.Net : TypeMask.Terrain;
                m_ToolRaycastSystem.netLayerMask = Game.Net.Layer.Road;
            }
            catch (Exception exception) { LogUpdateError(exception, "Interchange Architect: setting up the terrain raycast failed"); }
        }

        [Preserve]
        protected override JobHandle OnUpdate(JobHandle inputDependencies)
        {
            try
            {
                applyMode = ApplyMode.None;
                AdoptFinishedPlan();
                AdoptRoom();
                WatchBuild();
                if (!IsActive || State.Stage == ToolStage.Building) return inputDependencies;
                var input = InputManager.instance;
                if (input == null || input.hasInputFieldFocus) return inputDependencies;
                HandleInput(input);
            }
            catch (Exception exception)
            {
                LogUpdateError(exception, "Interchange Architect: tool update failed");
            }
            return inputDependencies;
        }

        private void HandleInput(InputManager input)
        {
            var mouse = Mouse.current;
            var keyboard = Keyboard.current;
            bool overWorld = input.controlOverWorld;
            float3? hit = null;
            var hitEntity = Entity.Null;
            if (overWorld && GetRaycastResult(out hitEntity, out RaycastHit raycast) && math.all(math.isfinite(raycast.m_HitPosition))) hit = raycast.m_HitPosition;
            Cursor = hit;

            // Picking reach grows with the camera's distance, so corners stay grabbable when zoomed out.
            float reach = 6f;
            var camera = UnityEngine.Camera.main;
            if (hit.HasValue && camera != null)
                reach = math.clamp(math.distance((float3)camera.transform.position, hit.Value) * 0.03f, 4f, 80f);
            Reach = reach;
            float2? snapped = hit.HasValue && !State.Picking ? Snap(hit.Value.xz, reach) : (float2?)null;
            // The preview reads these directly and the panel shows neither, so no Touch (a full panel state rebuild).
            Snapped = snapped;
            float2 point = snapped ?? (hit.HasValue ? hit.Value.xz : float2.zero);
            int hovered = -1;
            if (hit.HasValue && dragging < 0 && !State.Picking)
            {
                float best = reach;
                for (int index = 0; index < corners.Count; index++)
                {
                    float distance = math.distance(corners[index], hit.Value.xz);
                    if (distance <= best) { best = distance; hovered = index; }
                }
            }
            else if (dragging >= 0) hovered = dragging;
            HoveredCorner = hovered;

            bool rawRightDown = mouse != null && mouse.rightButton.wasPressedThisFrame;
            bool rightHeld = (mouse != null && mouse.rightButton.isPressed) || secondaryApplyAction.IsPressed();
            float2 movement = mouse == null ? float2.zero : (float2)mouse.delta.ReadValue();
            bool rightClicked = rightClick.Update(overWorld && (rawRightDown || Pressed(secondaryApplyAction)), rightHeld, movement, overWorld,
                UnityEngine.Time.realtimeSinceStartup);
            bool control = keyboard != null && (keyboard.leftCtrlKey.isPressed || keyboard.rightCtrlKey.isPressed);
            bool escape = (Pressed(cancelAction) && !rawRightDown && !rightHeld) || (keyboard != null && keyboard.escapeKey.wasPressedThisFrame);

            if (escape)
            {
                if (dragging >= 0) { RestoreDrag(); return; }
                if (corners.Count > 0 || picked.Count > 0) ClearArea(); else Close();
                return;
            }
            if (control && keyboard.zKey.wasPressedThisFrame) { Undo(); return; }
            if (State.Picking)
            {
                if (rightClicked && hit.HasValue) { Unpick(hit.Value); return; }
                if (hit.HasValue && overWorld && (Pressed(applyAction) || (mouse != null && mouse.leftButton.wasPressedThisFrame))) Pick(hitEntity, hit.Value);
                return;
            }
            if (keyboard != null && (keyboard.enterKey.wasPressedThisFrame || keyboard.numpadEnterKey.wasPressedThisFrame)) { CloseArea(); return; }
            if (rightClicked && dragging < 0) { RemoveCorner(hovered); return; }

            bool leftPressed = overWorld && (Pressed(applyAction) || (mouse != null && mouse.leftButton.wasPressedThisFrame));
            bool leftHeld = mouse != null && mouse.leftButton.isPressed;
            if (dragging >= 0)
            {
                if (hit.HasValue && leftHeld && math.distance(corners[dragging], point) > 0.05f)
                {
                    corners[dragging] = point;
                    Touch();
                }
                if (!leftHeld) EndDrag();
                return;
            }
            if (!leftPressed || !hit.HasValue) return;
            bool closing = !areaClosed && corners.Count >= 3 && snapped.HasValue && math.distance(snapped.Value, corners[0]) < 0.01f;
            if (closing) { CloseArea(); return; }
            if (hovered >= 0)
            {
                StartDrag(hovered);
                return;
            }
            if (!areaClosed)
            {
                // Two corners on one spot would make a zero-length edge.
                if (corners.Count > 0 && math.distance(corners[corners.Count - 1], point) < 1f) return;
                Remember();
                corners.Add(point);
                RefreshStage();
                return;
            }
            // A closed area grows a corner where the player grabs one of its edges.
            for (int index = 0; index < corners.Count; index++)
            {
                float2 start = corners[index], end = corners[(index + 1) % corners.Count];
                if (SiteGeometry.DistanceSquared(hit.Value.xz, start, end) > reach * reach) continue;
                Remember();
                corners.Insert(index + 1, point);
                StartDrag(index + 1, remembered: true);
                return;
            }
        }

        /// <summary>The first corner when a click would close the area, another corner while dragging; null otherwise.</summary>
        private float2? Snap(float2 point, float reach)
        {
            if (!areaClosed && corners.Count >= 3 && dragging < 0 && math.distance(point, corners[0]) <= reach * 1.6f) return corners[0];
            if (dragging >= 0)
                for (int index = 0; index < corners.Count; index++)
                    if (index != dragging && math.distance(point, corners[index]) <= reach) return corners[index];
            return null;
        }

        private void StartDrag(int corner, bool remembered = false)
        {
            dragging = corner;
            beforeDrag = remembered ? null : corners.ToArray();
            dragStart = corners[corner];
            Touch();
        }

        private void EndDrag()
        {
            int corner = dragging;
            dragging = -1;
            bool moved = math.distance(corners[corner], dragStart) > 0.5f;
            // A corner grown from an edge was remembered when it was inserted, so it replans even if it did not move.
            bool inserted = beforeDrag == null;
            if (!inserted && moved) history.Add((beforeDrag, areaClosed, picked.ToArray(), pickMargin, State.Picking));
            beforeDrag = null;
            if (moved || inserted) Replan();
        }

        private void RestoreDrag()
        {
            if (beforeDrag != null) { corners.Clear(); corners.AddRange(beforeDrag); }
            // A corner grown from an edge goes again, with the undo step remembered when it was inserted.
            else if (dragging >= 0 && dragging < corners.Count)
            {
                corners.RemoveAt(dragging);
                if (history.Count > 0) history.RemoveAt(history.Count - 1);
            }
            dragging = -1;
            beforeDrag = null;
            Touch();
        }

        private void RemoveCorner(int hovered)
        {
            if (corners.Count == 0) return;
            int corner = hovered >= 0 ? hovered : areaClosed ? -1 : corners.Count - 1;
            if (corner < 0) return;
            Remember();
            corners.RemoveAt(corner);
            if (corners.Count < 3) areaClosed = false;
            Replan();
        }

        private void Remember()
        {
            history.Add((corners.ToArray(), areaClosed, picked.ToArray(), pickMargin, State.Picking));
            if (history.Count > 64) history.RemoveAt(0);
        }

        /// <summary>Reads the closed area's open ends and starts planning on a worker, or clears the plan when there is no closed area.</summary>
        private void Replan()
        {
            planCancel?.Cancel();
            planCancel = null;
            planTask = null;
            roomCancel?.Cancel();
            roomCancel = null;
            roomTask = null;
            roomOnOpen = false;
            State.Picked = picked.Count;
            Plan = null;
            PlannedRequest = null;
            designs.Clear();
            designIndex = 0;
            Snapshot = null;
            PlannedSnapshot = null;
            ClearPlanState();
            State.Corners = corners.Count;
            State.AreaClosed = areaClosed;
            State.AreaSquareMetres = corners.Count >= 3 ? math.abs(SiteGeometry.SignedArea(corners)) : 0f;
            if (!areaClosed || corners.Count < 3) { RefreshStage(); return; }
            // Every edit of a closed area comes through here (drags, removed corners, undo), so one check covers them all.
            if (SiteGeometry.CrossesItself(corners, true))
            {
                State.Stage = ToolStage.Drawing;
                Message("The outline crosses itself. Move a corner back.");
                Touch();
                return;
            }
            SiteGeometry.Bounds(corners, out var low, out var high);
            if (math.any(high - low > LargestSide))
            {
                State.Stage = ToolStage.Drawing;
                Message(Invariant($"The area is too large: keep it within {LargestSide / 1000f:0.0} km on each side."));
                Touch();
                return;
            }
            if (!IsActive) { replanOnOpen = true; Touch(); return; }
            var boundary = corners.ToArray();
            var clock = System.Diagnostics.Stopwatch.StartNew();
            var snapshot = SiteSnapshot.Capture(EntityManager, World, boundary, PickedEnds);
            double captureMilliseconds = clock.Elapsed.TotalMilliseconds;
            Snapshot = snapshot;
            State.OpenEnds = snapshot.Ends.Length;
            State.EndsLine = SiteWords.Describe(snapshot.Ends);
            State.Warning = Warning(snapshot, false);
            var settings = Mod.Settings;
            var request = new PlanRequest
            {
                Boundary = boundary, Ends = snapshot.Ends, LeftHandTraffic = snapshot.LeftHandTraffic,
                Terrain = snapshot.Terrain, Obstacles = snapshot.Obstacles,
                Priority = settings?.Priority ?? Priority.Balanced,
                Size = math.saturate(settings?.Size ?? 0.5f),
                ShapeGround = settings?.ShapeGround ?? true,
                Anarchy = settings?.AnarchyOn ?? true,
                LaneChoices = Choices(snapshot.Ends),
            };
            ApplyPick(request);
            var cancel = new CancellationTokenSource();
            planCancel = cancel;
            taskVersion = ++requestedVersion;
            taskSnapshot = snapshot;
            taskRequest = request;
            taskSignature = settings?.PlanSignature() ?? "";
            planTask = Core.Design.PlannerThreads.Run(() => Planner.Plan(request, cancel.Token), cancel.Token);
            State.Stage = ToolStage.Planning;
            Touch();
            Log(Invariant($"planning an area of {State.AreaSquareMetres / 10000f:0.0} ha with {boundary.Length} corners; snapshot {captureMilliseconds:0} ms, {snapshot.RoadEdges} road edges, {snapshot.Ends.Length} open ends, {snapshot.Obstacles.Length} obstacles, ground {snapshot.Terrain.Columns}x{snapshot.Terrain.Rows} at {snapshot.Terrain.Cell:0.#} m, {(snapshot.LeftHandTraffic ? "left" : "right")}-hand traffic, {request.Priority}, size {request.Size:0.00}, ground shaping {(request.ShapeGround ? "on" : "off")}, fingerprint {snapshot.Fingerprint}"));
            foreach (var end in snapshot.Ends) Log(Describe(end));
        }

        /// <summary>The Traffic mod's settings a build here resets: on the ends it joins and, when it rebuilds roads, on their stretches.</summary>
        private static string Warning(SiteSnapshot snapshot, bool rebuilt)
        {
            if (snapshot == null) return "";
            var lines = new List<string>();
            if (snapshot.CustomisedEnds > 0)
                lines.Add(Localization.Text("IA.Msg.TrafficEnds", snapshot.CustomisedEnds));
            if (rebuilt && snapshot.CustomisedStretchNodes > 0)
                lines.Add(Localization.Text("IA.Msg.TrafficStretch", snapshot.CustomisedStretchNodes));
            return string.Join(" ", lines);
        }

        internal static string Describe(OpenEnd end) => Invariant(
            $"open end of '{end.Prefab}' at ({end.Position.x:0.0}, {end.Position.y:0.0}, {end.Position.z:0.0}) heading ({end.Direction.x:0.00}, {end.Direction.y:0.000}, {end.Direction.z:0.00}), {end.LanesIn} lanes in, {end.LanesOut} out{(end.OneWay ? " (one-way)" : "")}, {end.Width:0.0} m wide{(end.Highway ? ", highway" : "")}, {end.HeightAboveGround:0.0} m above the ground, elevation {end.Elevation:0.0} m, last edge {end.EdgeLength:0.0} m");

        private void AdoptFinishedPlan()
        {
            var task = planTask;
            if (task == null || !task.IsCompleted) return;
            planTask = null;
            if (taskVersion != requestedVersion || task.IsCanceled) return;
            if (task.IsFaulted)
            {
                var error = task.Exception?.GetBaseException();
                if (error is OperationCanceledException) return;
                Mod.Logger.Error(error, "Interchange Architect: planning the area failed");
                State.Stage = ToolStage.Failed;
                State.Summary = "The area could not be planned. The log has the details.";
                State.Messages = new[] { State.Summary };
                Touch();
                return;
            }
            var plan = task.Result;
            Plan = plan;
            PlannedSnapshot = taskSnapshot;
            PlannedRequest = taskRequest;
            plannedSignature = taskSignature;
            designs.Clear();
            designIndex = 0;
            if (plan.Buildable)
            {
                designs.Add(plan);
                foreach (var alternative in plan.Alternatives) if (alternative != null && alternative.Buildable) designs.Add(alternative);
            }
            State.Summary = plan.SummaryLine;
            // The planner's own lines on movements it chose not to serve go with its messages, in plain words; the detail is logged.
            State.Messages = Core.Plain.Lines(plan.Messages.Concat(plan.LeftOut)).ToArray();
            if (anarchyNote != null) { State.Messages = new[] { anarchyNote }.Concat(State.Messages).ToArray(); anarchyNote = null; }
            if (State.Stage != ToolStage.Building) State.Stage = plan.Buildable ? ToolStage.Planned : ToolStage.Drawing;
            if (!IsActive && State.Stage != ToolStage.Building) State.Stage = ToolStage.Closed;
            ShowDesign();
            StartRoom(plan, taskRequest);
            Log(Invariant($"plan in {plan.Milliseconds:0.0} ms: {plan.Movements.Count} movements, {plan.Pieces.Count} pieces, {designs.Count} designs ({plan.DesignsTried} tried, {plan.DesignsPassed} passed); {plan.SummaryLine} {plan.Reason}"));
            foreach (var message in plan.Messages.Concat(plan.LeftOut).Distinct()) Log(message);
        }

        private void RefreshStage()
        {
            State.Corners = corners.Count;
            State.AreaClosed = areaClosed;
            State.AreaSquareMetres = corners.Count >= 3 ? math.abs(SiteGeometry.SignedArea(corners)) : 0f;
            if (State.Stage == ToolStage.Building) { }
            else if (!IsActive) State.Stage = ToolStage.Closed;
            else if (State.Stage == ToolStage.Built) { }
            else if (planTask != null) State.Stage = ToolStage.Planning;
            else if (Plan != null && Plan.Buildable) State.Stage = ToolStage.Planned;
            else if (State.Stage != ToolStage.Failed || corners.Count == 0) State.Stage = ToolStage.Drawing;
            if (State.Stage == ToolStage.Drawing && Plan == null)
            {
                State.Summary = "";
                State.Messages = corners.Count > 0 ? new string[0] : State.Picking
                    ? new[] { "Click the roads to join, or click once near the gap to pick up every open end there. Click a road again to leave it out." }
                    : new[] { "Draw an area over the open ends of the roads to join: click corners, then click the first corner to close it." };
            }
            Touch();
        }

        private void ClearPlanState()
        {
            State.Summary = "";
            State.Messages = new string[0];
            State.OpenEnds = 0;
            State.EndsLine = "";
            State.Warning = "";
            State.Label = State.Reason = State.Description = "";
            State.Design = State.Designs = State.Ramps = State.Bridges = State.Levels = 0;
            State.CanBuild = false;
            State.RoomMetres = 0f;
            State.RoomLine = "";
            State.LaneEnd = "";
            State.LaneEndLanes = 0;
            State.LaneWays = new string[0];
            State.WayLanes = new int[0];
        }

        /// <summary>The design on show, into the panel's state.</summary>
        private void ShowDesign()
        {
            var shown = ShownPlan;
            bool buildable = shown != null && shown.Buildable && designs.Count > 0;
            State.Label = buildable ? shown.Label : "";
            State.Reason = buildable ? shown.Reason : "";
            State.Description = buildable ? shown.Description : "";
            State.Design = buildable ? designIndex + 1 : 0;
            State.Designs = designs.Count;
            if (buildable)
            {
                // An alternative can leave out other ends or ramps than the best: its own text, not the best's.
                State.Summary = shown.SummaryLine;
                var rebuilds = LastStretch.Words(LastStretch.TakenUp(shown, PlannedSnapshot));
                State.Messages = Core.Plain.Lines(rebuilds.Concat(shown.Messages).Concat(shown.LeftOut)).ToArray();
                State.Warning = Warning(PlannedSnapshot, shown.Rebuilt);
                var (ramps, bridges, levels) = InterchangeArchitect.Build.BuildChecks.Count(shown);
                State.Ramps = ramps;
                State.Bridges = bridges;
                State.Levels = levels;
            }
            else State.Ramps = State.Bridges = State.Levels = 0;
            State.CanBuild = buildable && State.Stage == ToolStage.Planned;
            ShowLanes();
            ShowPicker();
        }

        protected override void OnGamePreload(Purpose purpose, GameMode mode)
        {
            try
            {
                // The snapshot's entity handles belong to the old city.
                planCancel?.Cancel();
                planTask = null;
                replanOnOpen = false;
                corners.Clear();
                history.Clear();
                picked.Clear();
                laneChoices.Clear();
                laneEnd = null;
                pickMargin = PickMargin;
                roomCancel?.Cancel();
                roomTask = null;
                roomOnOpen = false;
                areaClosed = false;
                dragging = -1;
                Plan = null;
                PlannedRequest = null;
                designs.Clear();
                designIndex = 0;
                Snapshot = null;
                PlannedSnapshot = null;
                ClearPlanState();
                ResetPick();
                ResetBuild();
                State.Stage = ToolStage.Closed;
                rightClick.Reset();
                Touch();
                base.OnGamePreload(purpose, mode);
            }
            catch (Exception exception) { Fail(exception, "The interchange tool could not reset for the next city."); }
        }

        private void EnableActions(bool enabled)
        {
            applyAction.shouldBeEnabled = enabled;
            secondaryApplyAction.shouldBeEnabled = enabled;
            cancelAction.shouldBeEnabled = enabled;
        }

        private static bool Pressed(IProxyAction action) => action != null && action.WasPressedThisFrame();

        private void Message(string message)
        {
            if (State.Messages.Contains(message)) return;
            State.Messages = State.Messages.Concat(new[] { message }).ToArray();
            Touch();
        }

        private void Fail(Exception exception, string message)
        {
            Mod.Logger.Error(exception, "Interchange Architect: " + message);
            State.Stage = ToolStage.Failed;
            State.Summary = message;
            Message(message);
            Touch();
        }

        private void LogUpdateError(Exception exception, string message)
        {
            float now = UnityEngine.Time.realtimeSinceStartup;
            if (now < nextErrorLog) return;
            nextErrorLog = now + 5f;
            Mod.Logger.Error(exception, message);
        }

        private void Touch() => State.Version++;
        private static void Log(string line) => Mod.Logger.Info("Interchange Architect: " + line);
    }
}
