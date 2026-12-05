// Native hover tooltips. Same bubble as the game's tool tooltips (cs2/ui Tooltip) with the vanilla DescriptionTooltip
// title/description styling.
// Adapted from Grid Road Generator (Ti4goc). Note: a plain HTML title attribute shows nothing in
// Gameface, so every hint must go through a Tooltip.
// Adapted from Placemaker (jackwrichards, GPL-3.0). Modified by TevBenji, 2026-11: the toolbar tooltip with a hotkey footer and a description for every row; by way of Footbridge Builder.
import React from "react";
import * as ui from "cs2/ui";
import styles from "../Panel.module.css";
import { zh } from "./zh";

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
    "Build": "Builds the design on the map in one go: the ground first, then every road. Nothing is built if the game would refuse any piece.",
    "Remove last interchange": "Takes away what the last build made, opens the road ends again and puts the ground back.",
    "Priority": "What the design should favour when several fit. Changing it designs the interchange again.",
    "Size": "Compact keeps ramps and merges short for cities. Realistic uses full real-world lengths. Changing it designs the interchange again.",
    "Shape the ground": "Cuts and fills the ground so ramps sit on it instead of on tall bridges where they can. The ground goes back if you remove the interchange.",
    "Report a bug": "Opens a new issue on GitHub. Add a screenshot and your InterchangeArchitect.log.",
    "Discord": "Questions, ideas and news.",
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
    build: "Build makes the whole interchange in one go and checks it afterwards: every way through, and the clearance at each crossing. Remove last interchange takes all of it away again, leaves your own roads as they were with their ends open, and puts the ground back.",
};
/** The row's description from TIPS, or `text` when it depends on the state. */
export function Tip({ label, text: shown, children }: { label?: string; text?: string; children: React.ReactElement }) {
    const text = zh(shown || (label ? TIPS[label] : undefined) || "");
    if (!text || !ui.Tooltip) return children;
    return <ui.Tooltip direction="right" delayTime={400} hideOnInteraction tooltip={<div className={styles.tip}>
        <strong>{zh(label || "")}</strong>
        <div>{text}</div>
    </div>}>{children}</ui.Tooltip>;
}

export function ToolbarTip({ children }: { children: React.ReactElement }) {
    if (!ui.Tooltip) return children;
    return <ui.Tooltip direction="up" delayTime={250} tooltip={<div className={styles.tip}>
        <strong>{zh("Interchange Architect")}</strong>
        <div>{zh("Click the roads to join, or draw an area over their open ends. The tool designs the interchange and shows it before building.")}</div>
        <div className={styles.hotkey}>Ctrl+Shift+J</div>
    </div>}>{children}</ui.Tooltip>;
}
