// Interchange Architect. Original work by TevBenji, 2026-11. GPL-3.0.
// The design picker's list and editor, as plain functions of the state (the panel draws them; the tests check them).
import type { DesignOption, PickerState, TurnForm } from "./state";

/** The pick id an entry sends with pickDesign. */
export const optionId = (option: DesignOption) => (option.saved ? "saved:" : "family:") + option.name;

/** What the picker's button says for the pick. */
export function pickLabel(picker: PickerState): string {
    if (picker.pick === "") return "IA.Picker.Auto";
    if (picker.pick === "edit") return "IA.Picker.Changed";
    const colon = picker.pick.indexOf(":");
    return colon >= 0 ? picker.pick.slice(colon + 1) : picker.pick;
}

export type Band = "fits" | "custom" | "short" | "other";

const BANDS: { band: Band; title: string }[] = [
    { band: "fits", title: "IA.Picker.Fits" },
    { band: "custom", title: "IA.Picker.Custom" },
    { band: "short", title: "IA.Picker.DoesntFit" },
    { band: "other", title: "IA.Picker.OtherSites" },
];

export function bandOf(option: DesignOption): Band {
    if (option.saved) return "custom";
    if (!option.applies) return "other";
    return option.fits ? "fits" : "short";
}

/** An entry that can't apply to this kind of site can't be picked; one that doesn't fit can, to see why and what fits instead. */
export const canPick = (option: DesignOption) => option.applies;

/** The small line under an entry: why it doesn't fit, or that it fits only squeezed. */
export function noteOf(option: DesignOption): string {
    if (option.fits) return option.squeezed ? "IA.Picker.FitsSqueezed" : "";
    return option.reason;
}

/** An entry's hover text: why it doesn't fit and that picking it still tries the planner's harder options, or what it plans. */
export function tipOf(option: DesignOption): string {
    if (!option.applies) return option.reason;
    if (!option.fits) return `${option.reason}. Pick it to try anyway: the planner then also tries rebuilding the roads' last stretches and the tightest ramps the rules allow.`;
    if (option.squeezed) return "Fits only squeezed: it would look cramped. Draw a bigger area for a roomier one.";
    return option.saved ? "Your saved design. It fits itself to this site." : `Plans a ${option.name.toLowerCase()} here.`;
}

/**
 * Whether the editor shows: with a design on show, or after a change that leaves none (a turn or a level limit that doesn't
 * fit), so the player can change it back without starting again from another design.
 */
export const changesShown = (planned: boolean, picker: PickerState) => planned || (picker.pick === "edit" && picker.canEdit);

/** Whether "Auto" is listed for this search. */
export const autoMatches = (query: string) => "auto best".includes(query.trim().toLowerCase());

/**
 * The list as the picker shows it, in bands: what fits here (roomy before squeezed), the saved designs, what doesn't fit, and
 * designs for other kinds of site. Each band keeps the planner's order; a search keeps entries whose name, other words or
 * group hold it.
 */
export function bands(options: DesignOption[], query: string): { band: Band; title: string; options: DesignOption[] }[] {
    const needle = query.trim().toLowerCase();
    const shown = needle ? options.filter(option => `${option.name} ${option.also} ${option.group}`.toLowerCase().includes(needle)) : options;
    return BANDS.map(({ band, title }) => {
        const inBand = shown.filter(option => bandOf(option) === band);
        const rank = (option: DesignOption) => (option.fits ? 0 : 2) + (option.squeezed ? 1 : 0) + (option.applies ? 0 : 4);
        // A stable sort by rank: fitting first, then squeezed, keeping the planner's order within each.
        const order = inBand.map((option, index) => ({ option, index })).sort((a, b) => rank(a.option) - rank(b.option) || a.index - b.index);
        return { band, title, options: order.map(entry => entry.option) };
    }).filter(group => group.options.length > 0);
}

/** The level choices: any, or 2 up to the most (one level is a crossroads, not an interchange). */
export function levelChoices(most: number): number[] {
    const choices = [0];
    for (let level = 2; level <= most; level++) choices.push(level);
    return choices;
}


/** One step along a list of choices, wrapping round; the first when the current one isn't listed. */
export function step<T>(choices: readonly T[], current: T, by: number): T {
    if (choices.length === 0) return current;
    const index = choices.indexOf(current);
    if (index < 0) return choices[0];
    const count = choices.length;
    return choices[((index + by) % count + count) % count];
}

/** The editor's changes, as editDesign takes them. */
export const turnChange = (turn: number, form: TurnForm) => `turn ${turn} ${form}`;
export const collectorsChange = (on: boolean) => `collectors ${on ? "on" : "off"}`;
export const levelsChange = (levels: number) => `levels ${levels}`;

/** The name Save uses when the box is empty: the first free "My design N", as the tool picks it. */
export function nextDesignName(options: DesignOption[]): string {
    const taken = new Set(options.filter(option => option.saved).map(option => option.name.toLowerCase()));
    let number = taken.size + 1;
    while (taken.has(`my design ${number}`)) number++;
    return `My design ${number}`;
}
