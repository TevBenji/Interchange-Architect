// Interchange Architect. Original work by TevBenji, 2026-11. GPL-3.0.
const assert = require("node:assert/strict");
const { test } = require("node:test");
const fs = require("node:fs");
const path = require("node:path");

async function pickerModule() {
    const source = fs.readFileSync(path.join(__dirname, "../src/lib/picker.ts"), "utf8");
    const { transpileModule, ModuleKind } = require("typescript");
    const { outputText } = transpileModule(source, { compilerOptions: { module: ModuleKind.ESNext } });
    return import(`data:text/javascript;base64,${Buffer.from(outputText).toString("base64")}`);
}

const option = (name, extra) => ({ name, group: "Two highways crossing", also: "", saved: false, applies: true, fits: true, squeezed: false, reason: "", ...extra });
const OPTIONS = [
    option("Cloverleaf"),
    option("Turbine", { squeezed: true }),
    option("Stack", { fits: false, reason: "Here its ramps come out as a turbine instead" }),
    option("Pretzel"),
    option("Trumpet A", { group: "Three roads meeting", applies: false, fits: false, reason: "Needs three roads meeting, two of them highways" }),
    option("Single-point", { group: "A highway crossing a road", also: "SPUI", applies: false, fits: false, reason: "Needs a highway crossing a two-way road" }),
    option("Mine", { group: "Custom", saved: true }),
    option("Old T", { group: "Custom", saved: true, applies: false, fits: false, reason: "Made for three roads meeting" }),
];

const names = groups => groups.map(group => group.options.map(entry => entry.name));

test("the list comes in bands: what fits (roomy first), saved designs, what doesn't fit, other kinds of site", async () => {
    const { bands } = await pickerModule();
    const shown = bands(OPTIONS, "");
    assert.deepEqual(shown.map(group => group.title), ["IA.Picker.Fits", "IA.Picker.Custom", "IA.Picker.DoesntFit", "IA.Picker.OtherSites"]);
    assert.deepEqual(names(shown), [["Cloverleaf", "Pretzel", "Turbine"], ["Mine", "Old T"], ["Stack"], ["Trumpet A", "Single-point"]]);
});

test("search finds names, other words and groups, and empty bands go", async () => {
    const { bands, autoMatches } = await pickerModule();
    assert.deepEqual(names(bands(OPTIONS, "spui")), [["Single-point"]]);
    assert.deepEqual(names(bands(OPTIONS, "  CLOVER ")), [["Cloverleaf"]]);
    assert.deepEqual(bands(OPTIONS, "custom").map(group => group.title), ["IA.Picker.Custom"]);
    assert.deepEqual(bands(OPTIONS, "zzz"), []);
    assert.equal(autoMatches(""), true);
    assert.equal(autoMatches("Aut"), true);
    assert.equal(autoMatches("stack"), false);
});

test("entries: ids, which can be picked, and the note under each", async () => {
    const { optionId, canPick, noteOf, pickLabel } = await pickerModule();
    assert.equal(optionId(OPTIONS[0]), "family:Cloverleaf");
    assert.equal(optionId(OPTIONS[6]), "saved:Mine");
    assert.equal(canPick(OPTIONS[2]), true);
    assert.equal(canPick(OPTIONS[4]), false);
    assert.equal(noteOf(OPTIONS[0]), "");
    assert.equal(noteOf(OPTIONS[1]), "IA.Picker.FitsSqueezed");
    assert.equal(noteOf(OPTIONS[2]), "Here its ramps come out as a turbine instead");
    assert.equal(pickLabel({ pick: "" }), "IA.Picker.Auto");
    assert.equal(pickLabel({ pick: "family:Parclo A2" }), "Parclo A2");
    assert.equal(pickLabel({ pick: "saved:My: odd name" }), "My: odd name");
    assert.equal(pickLabel({ pick: "edit" }), "IA.Picker.Changed");
});

test("an entry's hover text says why, and that a pick that doesn't fit is still tried", async () => {
    const { tipOf } = await pickerModule();
    assert.equal(tipOf(OPTIONS[0]), "Plans a cloverleaf here.");
    assert.equal(tipOf(OPTIONS[1]), "Fits only squeezed: it would look cramped. Draw a bigger area for a roomier one.");
    assert.match(tipOf(OPTIONS[2]), /^Here its ramps come out as a turbine instead\. Pick it to try anyway/);
    assert.equal(tipOf(OPTIONS[4]), "Needs three roads meeting, two of them highways");
    assert.equal(tipOf(OPTIONS[6]), "Your saved design. It fits itself to this site.");
});

test("the editor stays after a change that leaves no design, so it can be changed back", async () => {
    const { changesShown } = await pickerModule();
    assert.equal(changesShown(true, { pick: "", canEdit: true }), true);
    assert.equal(changesShown(false, { pick: "edit", canEdit: true }), true);
    assert.equal(changesShown(false, { pick: "edit", canEdit: false }), false);
    assert.equal(changesShown(false, { pick: "family:Stack", canEdit: true }), false);
    assert.equal(changesShown(false, { pick: "", canEdit: false }), false);
});

test("the editor steps round its choices and says each change as the tool takes it", async () => {
    const { step, levelChoices, turnChange, collectorsChange, levelsChange } = await pickerModule();
    const forms = ["Loop", "Flyover", "Sweep"];
    assert.equal(step(forms, "Loop", 1), "Flyover");
    assert.equal(step(forms, "Loop", -1), "Sweep");
    assert.equal(step(forms, "Sweep", 1), "Loop");
    assert.equal(step(forms, "Diagonal", 1), "Loop");
    assert.equal(step([], "Loop", 1), "Loop");
    assert.deepEqual(levelChoices(5), [0, 2, 3, 4, 5]);
    assert.equal(step(levelChoices(5), 0, -1), 5);
    assert.equal(turnChange(2, "Sweep"), "turn 2 Sweep");
    assert.equal(collectorsChange(true), "collectors on");
    assert.equal(levelsChange(4), "levels 4");
});

test("Save's name for an empty box is the first free one, as the tool picks it", async () => {
    const { nextDesignName } = await pickerModule();
    assert.equal(nextDesignName([]), "My design 1");
    assert.equal(nextDesignName(OPTIONS), "My design 3");
    assert.equal(nextDesignName([...OPTIONS, option("my design 3", { saved: true })]), "My design 4");
});
