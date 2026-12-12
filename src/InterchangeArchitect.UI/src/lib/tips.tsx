// Native hover tooltips. Same bubble as the game's tool tooltips (cs2/ui Tooltip) with the vanilla DescriptionTooltip
// title/description styling.
// Adapted from Grid Road Generator (Ti4goc). Note: a plain HTML title attribute shows nothing in
// Gameface, so every hint must go through a Tooltip.
// Adapted from Placemaker (jackwrichards, GPL-3.0). Modified by TevBenji, 2026-11: the toolbar tooltip with a hotkey footer and a description for every row; by way of Footbridge Builder.
import React from "react";
import * as ui from "cs2/ui";
import styles from "../Panel.module.css";
import { useT, useTid } from "./t";

/** What each row does, shown when the pointer rests on it. Keyed by the row's label. */
export const TIPS: Record<string, string> = {
    "Open road ends": "Ends of roads in the area with nothing joined to them: where the interchange will connect. On the map, green ends bring traffic in, orange ends take it out, blue ends do both.",
    "Area": "The size of the area the interchange may use: the one you drew, or the one the tool worked out round the roads you picked.",
    "Clear area": "Removes the area so you can draw a new one. Ctrl+Z brings it back.",
    "Clear roads": "Lets go of every picked road so you can pick again. Ctrl+Z brings them back.",
    "Draw an area instead": "Draw the area yourself: the design must fit inside it, and every open road end in it is joined. Good for grabbing many ends at once.",
    "Pick roads instead": "Click the roads to join instead. The tool works out the area the design needs.",
    "Make it bigger": "Makes the area bigger by that much on every side and designs the interchange again. The roads inside it are rebuilt as part of the interchange. Ctrl+Z goes back.",
    "Ramps": "How many ramps the shown design has: the roads that take traffic from one highway to another.",
    "Bridges": "How many bridges the shown design has. Bridges cost far more to build and keep than roads on the ground.",
    "Levels": "How many road levels stack up where the design crosses itself. Fewer levels means lower, cheaper bridges.",
    "Design": "Which of the designs that fit this site you are looking at. The first is the best for your priority.",
    "Next design": "Shows the next-best design for this site. After the last one it goes back to the first.",
    "Build": "Builds the design on the map in one go: the ground first, then every road. Nothing is built if the game would refuse any piece, unless Anarchy is on.",
    "Remove last interchange": "Takes away what the last build made, opens the road ends again and puts the ground back.",
    "Priority": "What the design should favour when several fit. Changing it designs the interchange again.",
    "Size": "Compact keeps ramps and merges short for cities. Realistic uses full real-world lengths. Changing it designs the interchange again.",
    "Shape the ground": "Cuts and fills the ground so ramps sit on it instead of on tall bridges where they can. The ground goes back if you remove the interchange.",
    "Anarchy": "Builds the closest design even where it breaks the rules or the game objects, then tells you which spots to fix by hand.",
    "Report a bug": "Opens a new issue on GitHub. Add a screenshot and your InterchangeArchitect.log.",
    "Discord": "Questions, ideas and news.",
    "Road end": "The end of a road at the edge of the area: its lanes, left to right as drivers see them.",
};

/** The longer help under each section's and setting's (?) button. */
export const HELP: Record<string, string> = {
    settings: "Each change here designs the interchange again for the same area. They are saved for next time.",
    lanes: "A road end's lanes, left to right as drivers see them. Give a way through its own lanes and the design splits the road there: the wide road ends and narrower roads carry on side by side. Auto leaves it to the planner. Lane balance still comes first, so a ramp may get fewer lanes than you ask for where the road it leaves would keep too few.",
    ends: "The tool reads the road ends you picked, or every open end in the area you drew, and pairs one-way highways into roads. Picking works out the room the design needs by itself; a drawn area is a limit the design must fit inside.",
    design: "The planner tries many layouts and keeps the ones that pass every rule: clearance under bridges, grades, curves and every way through. The label is the nearest named type; the colours on the map show each level.",
    priority: "Every design that fits is scored. The priority decides what counts most in that score, so a different priority can pick a different design.",
    size: "Real interchanges have long ramps and merges. Compact shortens them so the interchange fits a city; Realistic keeps them as engineers would.",
    ground: "With this on, the build raises or lowers the ground under ramps near it, so they sit on banks instead of tall bridges. With it off the ground is left as it is.",
    anarchy: "Off, the planner only shows designs that pass every rule, and Build stops if the game objects to any piece. On, where no design fits the area you drew it makes the area bigger (Ctrl+Z takes it back), where none passes every rule it shows the one that breaks the fewest, and Build goes ahead even if the game objects (too steep, overlapping, too low). It lists the spots that are off, so you can fix them by hand. It never changes a road the design doesn't join, and Remove last interchange still takes it all away.",
    build: "Build makes the whole interchange in one go and checks it afterwards: every way through, and the clearance at each crossing. Remove last interchange takes all of it away again, leaves your own roads as they were with their ends open, and puts the ground back.",
};
/** The row's description from TIPS, or `text` when it depends on the state. */
const TIP_IDS: Record<string, string> = {
    "Open road ends": "IA.Tip.Open.road.ends",
    "Area": "IA.Tip.Area",
    "Clear area": "IA.Tip.Clear.area",
    "Clear roads": "IA.Tip.Clear.roads",
    "Draw an area instead": "IA.Tip.Draw.an.area.instead",
    "Pick roads instead": "IA.Tip.Pick.roads.instead",
    "Make it bigger": "IA.Tip.Make.it.bigger",
    "Ramps": "IA.Tip.Ramps",
    "Bridges": "IA.Tip.Bridges",
    "Levels": "IA.Tip.Levels",
    "Design": "IA.Tip.Design",
    "Next design": "IA.Tip.Next.design",
    "Build": "IA.Tip.Build",
    "Anarchy": "IA.Tip.Anarchy",
    "Remove last interchange": "IA.Tip.Remove.last.interchange",
    "Priority": "IA.Tip.Priority",
    "Size": "IA.Tip.Size",
    "Shape the ground": "IA.Tip.Shape.the.ground",
    "Design type": "IA.Tip.Design.type",
    "Change this design": "IA.Tip.Change.this.design",
    "Save design": "IA.Tip.Save.design",
    "Auto": "IA.Tip.Auto",
    "Road end": "IA.Tip.Road.end",
    "Report a bug": "IA.Tip.Report.a.bug",
    "Discord": "IA.Tip.Discord",
};

export function Tip({ label, tip, text: shown, children }: { label?: string; tip?: string; text?: string; children: React.ReactElement }) {
    const t = useT();
    const tid = useTid();
    const key = tip ?? label ?? "";
    const fallback = (key ? TIPS[key] : "") || "";
    const tipId = TIP_IDS[key];
    const text = shown || (tipId ? tid(tipId, fallback) : fallback);
    if (!text || !ui.Tooltip) return children;
    return <ui.Tooltip direction="right" delayTime={400} hideOnInteraction tooltip={<div className={styles.tip}>
        <strong>{t(label || "")}</strong>
        <div>{text}</div>
    </div>}>{children}</ui.Tooltip>;
}

export function ToolbarTip({ children }: { children: React.ReactElement }) {
    const t = useT();
    if (!ui.Tooltip) return children;
    return <ui.Tooltip direction="up" delayTime={250} tooltip={<div className={styles.tip}>
        <strong>{t("IA.Interchange.Architect")}</strong>
        <div>{t("IA.Click.the.roads.to.join.or.draw.an.area")}</div>
        <div className={styles.hotkey}>Ctrl+Shift+J</div>
    </div>}>{children}</ui.Tooltip>;
}
