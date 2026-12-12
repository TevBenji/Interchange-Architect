// Interchange Architect. Original work by TevBenji, 2026-11. GPL-3.0.
// Planner sentences are still English, but a design family name inside one can be shown in the game language: the same
// closed catalogue as the picker, replaced on display only. The rest of the sentence is left as the planner wrote it.
import { DESIGN_NAME_IDS } from "./designNames";

const NAMES = Object.keys(DESIGN_NAME_IDS).sort((a, b) => b.length - a.length);

/** Replace known design family names in a planner sentence with their translated names. */
export function localizeCoreText(text: string, t: (id: string) => string): string {
    if (!text) return text;
    let shown = text;
    for (const name of NAMES) {
        if (!shown.includes(name)) continue;
        shown = shown.split(name).join(t(DESIGN_NAME_IDS[name]));
    }
    return shown;
}