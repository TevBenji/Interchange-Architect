// Interchange Architect. Original work by TevBenji, 2026-11 (from Footbridge Builder). GPL-3.0.
const assert = require("node:assert/strict");
const { test } = require("node:test");
const fs = require("node:fs");
const path = require("node:path");

async function stateModule() {
    const source = fs.readFileSync(path.join(__dirname, "../src/lib/state.ts"), "utf8");
    const { transpileModule, ModuleKind } = require("typescript");
    const { outputText } = transpileModule(source, { compilerOptions: { module: ModuleKind.ESNext } });
    return import(`data:text/javascript;base64,${Buffer.from(outputText).toString("base64")}`);
}

const CLOSED = {
    stage: "Closed", corners: 0, areaClosed: false, areaSquareMetres: 0, openEnds: 0, endsLine: "", summary: "", label: "",
    reason: "", description: "", design: 0, designs: 0, ramps: 0, bridges: 0, levels: 0, progress: 0, canBuild: false,
    canRemove: false, removeSummary: "", report: [], warning: "", messages: [], discord: false,
    picking: true, picked: 0, roomMetres: 0, roomLine: "", laneEnd: "", laneEndLanes: 0, laneWays: [],
    settings: { panelX: -1, panelY: -1, panelCollapsed: false, priority: "Balanced", size: 0.5, shapeGround: true, anarchy: true },
    picker: {
        pick: "", options: [], failed: "", others: [], cramped: "", canSave: false, custom: false, canEdit: false, turns: [], choices: [],
        collectorsShown: false, collectors: false, levels: 0, mostLevels: 6, longestName: 32,
    },
};

test("missing, broken or non-object state reads as a closed tool with the defaults", async () => {
    const { readState } = await stateModule();
    for (const value of [null, undefined, "", "{", "null", "[]", 12, true]) assert.deepEqual(readState(value), CLOSED);
});

test("an unknown stage reads as closed, and every known one from a JSON string is kept", async () => {
    const { readState } = await stateModule();
    assert.equal(readState({ stage: "Hovering" }).stage, "Closed");
    assert.equal(readState({ stage: 3 }).stage, "Closed");
    for (const stage of ["Closed", "Drawing", "Planning", "Planned", "Building", "Built", "Failed"])
        assert.equal(readState(`{"stage":"${stage}"}`).stage, stage);
});

test("fields of the wrong type fall back, and numbers are clamped and whole where they count", async () => {
    const { readState } = await stateModule();
    const state = readState({
        stage: "Drawing", corners: 3.6, areaClosed: "yes", areaSquareMetres: -5, openEnds: 1e9, summary: 5,
        messages: ["a", 1, null, "b"], discord: 1, settings: { panelX: 4, panelY: -9, panelCollapsed: "no" },
    });
    assert.equal(state.corners, 4);
    assert.equal(state.areaClosed, false);
    assert.equal(state.areaSquareMetres, 0);
    assert.equal(state.openEnds, 10000);
    assert.equal(state.summary, "");
    assert.deepEqual(state.messages, ["a", "b"]);
    assert.equal(state.discord, false);
    assert.deepEqual(state.settings, { panelX: 1, panelY: -1, panelCollapsed: false, priority: "Balanced", size: 0.5, shapeGround: true, anarchy: true });
});

test("the design, build and removal fields are read, clamped and fall back by type", async () => {
    const { readState } = await stateModule();
    const good = readState(JSON.stringify({
        stage: "Planned", endsLine: "4 open ends: two highways crossing at 72°", label: "Trumpet B", reason: "Cheapest for this angle",
        description: "one loop, 2 levels", design: 2, designs: 4, ramps: 6, bridges: 3, levels: 2, progress: 0.4, canBuild: true,
        canRemove: true, removeSummary: "14 pieces and the ground", report: ["Built: 14 ramps", 7], warning: "Traffic lanes lost",
    }));
    assert.equal(good.endsLine, "4 open ends: two highways crossing at 72°");
    assert.equal(good.label, "Trumpet B");
    assert.equal(good.reason, "Cheapest for this angle");
    assert.equal(good.description, "one loop, 2 levels");
    assert.deepEqual([good.design, good.designs, good.ramps, good.bridges, good.levels], [2, 4, 6, 3, 2]);
    assert.equal(good.progress, 0.4);
    assert.equal(good.canBuild, true);
    assert.equal(good.canRemove, true);
    assert.equal(good.removeSummary, "14 pieces and the ground");
    assert.deepEqual(good.report, ["Built: 14 ramps"]);
    assert.equal(good.warning, "Traffic lanes lost");

    const bad = readState({
        endsLine: 4, label: null, reason: [], description: {}, design: 2.6, designs: 5000, ramps: -3, bridges: "2", levels: 1e9,
        progress: 7, canBuild: "true", canRemove: 1, removeSummary: false, report: "Built", warning: 0,
    });
    assert.deepEqual([bad.endsLine, bad.label, bad.reason, bad.description, bad.removeSummary, bad.warning], ["", "", "", "", "", ""]);
    assert.deepEqual([bad.design, bad.designs, bad.ramps, bad.bridges, bad.levels], [3, 1000, 0, 0, 10000]);
    assert.equal(bad.progress, 1);
    assert.equal(bad.canBuild, false);
    assert.equal(bad.canRemove, false);
    assert.deepEqual(bad.report, []);
    assert.equal(readState({ progress: -1 }).progress, 0);
});

test("the settings: a known priority is kept, anything else is Balanced; size is clamped to 0..1", async () => {
    const { readState, PRIORITIES } = await stateModule();
    for (const { id } of PRIORITIES) assert.equal(readState({ settings: { priority: id } }).settings.priority, id);
    for (const priority of ["Fastest", "balanced", 3, null]) assert.equal(readState({ settings: { priority } }).settings.priority, "Balanced");
    assert.equal(readState({ settings: { size: 0.25 } }).settings.size, 0.25);
    assert.equal(readState({ settings: { size: -2 } }).settings.size, 0);
    assert.equal(readState({ settings: { size: 3 } }).settings.size, 1);
    assert.equal(readState({ settings: { size: "big" } }).settings.size, 0.5);
    assert.equal(readState({ settings: { shapeGround: false } }).settings.shapeGround, false);
    assert.equal(readState({ settings: { shapeGround: "no" } }).settings.shapeGround, true);
    assert.equal(readState({ settings: { anarchy: false } }).settings.anarchy, false);
    assert.equal(readState({ settings: { anarchy: "yes" } }).settings.anarchy, true);
    assert.equal(PRIORITIES.length, 10);
});

test("picking and the room search: read, clamped and falling back by type", async () => {
    const { readState, statusLine, hintLine } = await stateModule();
    const good = readState({ picking: false, picked: 6, roomMetres: 120, roomLine: "Every turn fits with the area about 120 m further out." });
    assert.deepEqual([good.picking, good.picked, good.roomMetres, good.roomLine], [false, 6, 120, "Every turn fits with the area about 120 m further out."]);
    const bad = readState({ picking: "no", picked: -2.4, roomMetres: 1e9, roomLine: 7 });
    assert.deepEqual([bad.picking, bad.picked, bad.roomMetres, bad.roomLine], [true, 0, 10000, ""]);
    assert.equal(readState({ picked: 2.6 }).picked, 3);
    assert.equal(readState({ roomMetres: "far" }).roomMetres, 0);
    assert.equal(statusLine(readState({ stage: "Drawing" })), "IA.Click.the.roads.to.join");
    assert.equal(statusLine(readState({ stage: "Drawing", picked: 2, areaClosed: true, summary: "2 open road ends: nothing to join." })), "2 open road ends: nothing to join.");
    assert.match(hintLine(readState({ stage: "Drawing" })), /^IA\.Click\.a\.road/);
});

test("lanes by hand: the ways are read and clamped, and the strips follow them left to right", async () => {
    const { readState, laneStrips } = await stateModule();
    const good = readState({ laneEnd: "From the west", laneEndLanes: 4, laneWays: [{ words: "Left to the north", lanes: 1 }, { words: "Straight on to the east", lanes: 0 }] });
    assert.equal(good.laneEnd, "From the west");
    assert.equal(good.laneEndLanes, 4);
    assert.deepEqual(good.laneWays, [{ words: "Left to the north", lanes: 1 }, { words: "Straight on to the east", lanes: 0 }]);
    const bad = readState({ laneEnd: 3, laneEndLanes: -2, laneWays: [null, 4, { words: "", lanes: 2 }, { words: "Right", lanes: 2.6 }, { words: "Left", lanes: "x" }] });
    assert.deepEqual([bad.laneEnd, bad.laneEndLanes], ["", 0]);
    assert.deepEqual(bad.laneWays, [{ words: "Right", lanes: 3 }, { words: "Left", lanes: 0 }]);
    assert.deepEqual(readState({ laneWays: "no" }).laneWays, []);
    assert.deepEqual(laneStrips(4, [{ words: "a", lanes: 1 }, { words: "b", lanes: 0 }, { words: "c", lanes: 2 }]), [0, 2, 2, -1]);
    assert.deepEqual(laneStrips(2, [{ words: "a", lanes: 3 }]), [0, 0]);
    assert.deepEqual(laneStrips(3, []), [-1, -1, -1]);
});

test("the status line follows the drawing, then the tool's own summary", async () => {
    const { readState, statusLine } = await stateModule();
    assert.equal(statusLine(readState({ stage: "Drawing", picking: false })), "IA.Draw.the.area");
    assert.equal(statusLine(readState({ stage: "Drawing", picking: false, corners: 2 })), "IA.Click.the.first.corner.to.close.the.area");
    assert.equal(statusLine(readState({ stage: "Drawing", picking: false, corners: 4, areaClosed: true, summary: "4 open road ends, 5 ways through." })),
        "4 open road ends, 5 ways through.");
    assert.equal(statusLine(readState({ stage: "Planning", corners: 4, areaClosed: true })), "IA.Designing.the.interchange");
    assert.equal(statusLine(readState({ stage: "Building" })), "IA.Building");
    assert.equal(statusLine(readState({ stage: "Building", summary: "Building the roads..." })), "Building the roads...");
    assert.equal(statusLine(readState({ stage: "Built" })), "IA.Built");
    assert.equal(statusLine(readState({ stage: "Built", summary: "Built: 14 ramps, 6 bridges, 3 levels" })), "Built: 14 ramps, 6 bridges, 3 levels");
    assert.equal(statusLine(readState({ stage: "Closed" })), "");
});

test("the design counter, the priority stepper and the size words", async () => {
    const { designLine, priorityInfo, stepPriority, sizeLine } = await stateModule();
    assert.equal(designLine(1, 4), "1 of 4");
    assert.equal(designLine(0, 4), "");
    assert.equal(designLine(1, 0), "");
    assert.equal(designLine(9, 4), "4 of 4");
    assert.equal(priorityInfo("LowProfile").label, "IA.Low.profile");
    assert.equal(priorityInfo("nonsense").id, "Balanced");
    assert.equal(stepPriority("Balanced", 1), "TrafficFlow");
    assert.equal(stepPriority("Balanced", -1), "Safety");
    assert.equal(stepPriority("Safety", 1), "Balanced");
    assert.equal(stepPriority("nonsense", 1), "TrafficFlow");
    assert.equal(sizeLine(0), "IA.Compact");
    assert.equal(sizeLine(1), "IA.Realistic");
    assert.equal(sizeLine(0.5), "IA.Middle");
    assert.equal(sizeLine(0.3), "IA.Nearer.compact");
    assert.equal(sizeLine(0.8), "IA.Nearer.realistic");
});

test("a moved panel stays fully on screen, and a saved place survives a new resolution", async () => {
    const { placeFromDrag, placeOnScreen, panelPlace } = await stateModule();
    assert.equal(panelPlace({ panelX: -1, panelY: 0.5, panelCollapsed: false }), null);
    assert.deepEqual(placeFromDrag(-50, 900, 360, 400, 1920, 1080), { x: 0, y: 680 / 1080 });
    assert.deepEqual(placeOnScreen({ x: 0.9, y: 0.1 }, 360, 400, 1280, 720), { left: 920, top: 72 });
});

test("the picker's list, advice and editor are read, typed and clamped", async () => {
    const { readState } = await stateModule();
    const good = readState({ picker: {
        pick: "family:Turbine", failed: "A turbine needs two highways crossing.", others: ["Trumpet A", "Trumpet B"], cramped: "", canSave: true,
        custom: false, canEdit: true, collectorsShown: true, collectors: true, levels: 3, mostLevels: 6, longestName: 32,
        options: [
            { name: "Turbine", group: "Two highways crossing", also: "whirlpool", saved: false, applies: false, fits: false, squeezed: false, reason: "Needs two highways crossing" },
            { name: "Mine", group: "Custom", also: "", saved: true, applies: true, fits: true, squeezed: true, reason: "" },
        ],
        turns: [{ label: "From the west to the north", form: "Loop" }, { label: "From the north to the east", form: "Sweep" },
            { label: "From the east to the south", form: "Windmill" }],
        choices: [{ form: "Loop", label: "Loop" }, { form: "Flyover", label: "Flyover" }, { form: "Sweep", label: "Sweeping flyover" },
            { form: "Windmill", label: "Windmill ramp" }],
    } }).picker;
    assert.equal(good.pick, "family:Turbine");
    assert.equal(good.options.length, 2);
    assert.deepEqual(good.options[1], { name: "Mine", group: "Custom", also: "", saved: true, applies: true, fits: true, squeezed: true, reason: "" });
    assert.deepEqual(good.others, ["Trumpet A", "Trumpet B"]);
    assert.deepEqual(good.turns.map(turn => turn.form), ["Loop", "Sweep", "Windmill"]);
    assert.equal(good.choices[3].label, "Windmill ramp");
    assert.equal(good.choices[2].label, "Sweeping flyover");
    assert.equal(good.levels, 3);

    const bad = readState({ picker: {
        pick: 4, failed: null, others: ["a", 2, "b", "c", "d"], canSave: "yes", levels: 99, mostLevels: 5, longestName: -3,
        options: [{ name: "" }, { name: "Stack", fits: "true" }, 7, null],
        turns: [{ label: "x", form: "Spiral" }, { label: 3, form: "Flyover" }, "Loop"],
        choices: [{ form: "Both" }, { form: "Hover", label: "Hover" }],
    } }).picker;
    assert.equal(bad.pick, "");
    assert.equal(bad.failed, "");
    assert.deepEqual(bad.others, ["a", "b", "c"]);
    assert.equal(bad.canSave, false);
    assert.equal(bad.levels, 5);
    assert.equal(bad.longestName, 1);
    assert.deepEqual(bad.options, [{ name: "Stack", group: "", also: "", saved: false, applies: false, fits: false, squeezed: false, reason: "" }]);
    assert.deepEqual(bad.turns, [{ label: "", form: "Flyover" }]);
    assert.deepEqual(bad.choices, [{ form: "Both", label: "Both" }]);
    assert.equal(readState({ picker: "broken" }).picker.options.length, 0);
});
