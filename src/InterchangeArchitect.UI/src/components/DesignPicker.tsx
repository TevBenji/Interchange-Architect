// Interchange Architect. Original work by TevBenji, 2026-11. GPL-3.0.
// The design picker: Auto or one named design from a searchable list (the pattern of Stepped Streets' layout picker: an
// inline list under a button, a search box at its top, group headings), the planner's advice on the pick, and the editor
// that changes the design on show and saves it. Self-contained: the panel places DesignPicker and DesignChanges.
import React, { useEffect, useLayoutEffect, useRef, useState } from "react";
import { act } from "../lib/bindings";
import { DesignOption, PickerState } from "../lib/state";
import {
    autoMatches, bands, canPick, collectorsChange, levelChoices, levelsChange, nextDesignName, noteOf, optionId, pickLabel,
    step, tipOf, turnChange,
} from "../lib/picker";
import { Tip } from "../lib/tips";
import { vanilla } from "../lib/vanilla";
import { Button } from "../Panel";
import chevronIcon from "../assets/chevron.svg";
import closeIcon from "../assets/close.svg";
import checkIcon from "../assets/check.svg";
import panel from "../Panel.module.css";
import { useFormat, useT, useTid } from "../lib/t";
import { designNameId } from "../lib/designNames";
import { localizeCoreText } from "../lib/coreText";
import styles from "./DesignPicker.module.css";

const classes = (...names: (string | false | undefined)[]) => names.filter(Boolean).join(" ");

const TIPS = {
    picker: "Auto lets the planner pick the best design for this site. Or choose one: designs that fit come first; greyed ones say why they don't.",
    auto: "The planner picks the best design for this site and your priority.",
    turn: "How this turn is made. A loop turns three quarters of a circle; a flyover crosses over the middle; a sweeping flyover swings wide round it. On a road, a diagonal ramp meets it at a junction.",
    change: "Set each turn to a loop or a flyover, collector roads and the most levels, then save it to use on other sites.",
    levels: "The most road levels the design may stack where it crosses itself. Any lets the planner choose.",
    collectors: "Roads beside the highway that take the loops' traffic off it, so it doesn't weave across the through lanes.",
    save: "Saves this design's parts under a name. It fits itself to any site of the same kind, in every city.",
    delete: "Deletes this saved design.",
};

/**
 * A scrolling box: the game's own scroll area, whose bar can be dragged, or a plain box where the registry lacks it. It keeps
 * the wheel to itself: the game's scroll area doesn't stop it, so the panel behind would scroll too (Stepped Streets).
 */
function Scroll({ children }: React.PropsWithChildren<unknown>) {
    const scroller = useRef<HTMLDivElement>(null);
    useEffect(() => {
        const element = scroller.current;
        if (!element) return;
        const keep = (event: WheelEvent) => event.stopPropagation();
        element.addEventListener("wheel", keep);
        return () => element.removeEventListener("wheel", keep);
    }, []);
    const Scrollable = vanilla.Scrollable;
    const inner = <div className={styles.listInner}>{children}</div>;
    return Scrollable
        ? <Scrollable ref={scroller} className={classes(styles.scroll, styles.gameScroll)} vertical trackVisibility="scrollable">{inner}</Scrollable>
        : <div ref={scroller} className={classes(styles.scroll, styles.plainScroll)}>{inner}</div>;
}

function Entry({ name, note, selected, short, disabled, tip, onSelect }: {
    name: string; note: string; selected: boolean; short: boolean; disabled: boolean; tip: string; onSelect: () => void;
}) {
    return <Tip label={name} text={tip}><div className={styles.entryCell}>
        <Button className={classes(styles.entry, selected && styles.entrySelected, short && styles.entryShort)} disabled={disabled} onSelect={onSelect}>
            <div className={styles.entryText}>
                <div className={styles.entryName}>{name}</div>
                {note ? <div className={styles.entryNote}>{note}</div> : null}
            </div>
            {selected ? <img className={styles.entryTick} src={checkIcon} /> : null}
        </Button>
    </div></Tip>;
}

/** The pick's button, its list, and what the planner says about the pick. */
export function DesignPicker({ picker, disabled }: { picker: PickerState; disabled: boolean }) {
    const t = useT();
    const tid = useTid();
    const format = useFormat();
    // A pick label: an id from the picker itself, a named family, or a saved design as written.
    const showName = (name: string) => name.startsWith("IA.") ? t(name) : designNameId(name) ? t(designNameId(name)!) : name;
    const core = (text: string) => localizeCoreText(text, t);
    const tipText = (option: DesignOption) => {
        const raw = tipOf(option);
        if (raw.startsWith("Plans a ") && raw.endsWith(" here.")) return format("IA.Tip.PlansHere", [showName(option.name)], raw);
        return core(raw);
    };
    const [open, setOpen] = useState(false);
    const [query, setQuery] = useState("");
    const search = useRef<HTMLInputElement>(null);
    // The search box lets go of the keyboard before the list closes, so the game's shortcuts work again at once.
    const close = () => { search.current?.blur(); setOpen(false); };
    useEffect(() => { if (disabled) close(); }, [disabled]);
    // Typing goes into the search box as soon as the list opens (without focus, keys reach the game's shortcuts).
    useEffect(() => { if (open) search.current?.focus(); else setQuery(""); }, [open]);
    useLayoutEffect(() => () => search.current?.blur(), []);
    const choose = (id: string) => { close(); if (id !== picker.pick) act("pickDesign", id); };
    const groups = bands(picker.options, query);
    const TextInput = vanilla.TextInput;

    return <>
        <Tip label="IA.Design.type" tip="Design type" text={tid("IA.Tip.Design.type", TIPS.picker)}><div className={panel.row}>
            <Button className={styles.picker} disabled={disabled} label={t("IA.Design.type")} onSelect={() => open ? close() : setOpen(true)}>
                <div className={styles.pickerLabel}>{showName(pickLabel(picker))}</div>
                <img className={classes(styles.chevron, open && panel.chevronOpen)} src={chevronIcon} />
            </Button>
        </div></Tip>
        {/* An inline list rather than a popup: the panel scrolls, and a popup would be clipped by it. */}
        {open && !disabled ? <div className={styles.list}>
            {TextInput ? <div className={styles.searchRow}><TextInput ref={search} className={styles.search} value={query}
                placeholder={t("IA.Search.designs")} onChange={event => setQuery(event.target.value)} /></div> : null}
            <Scroll>
                {autoMatches(query) ? <Entry name={t("IA.Auto")} note={t("IA.Picker.AutoNote")} selected={picker.pick === ""} short={false} disabled={false}
                    tip={tid("IA.Tip.Auto", TIPS.auto)} onSelect={() => choose("")} /> : null}
                {groups.map(group => <React.Fragment key={group.band}>
                    <div className={styles.groupTitle}>{t(group.title)}</div>
                    {group.options.map(option => {
                        const entry = <Entry name={showName(option.name)} note={core(t(noteOf(option)))} selected={picker.pick === optionId(option)}
                            short={!option.fits} disabled={!canPick(option)} tip={option.squeezed ? tid("IA.Picker.FitsSqueezedTip", tipOf(option)) : tipText(option)} onSelect={() => choose(optionId(option))} />;
                        return option.saved ? <div key={optionId(option)} className={styles.entryRow}>
                            <div className={styles.entryRowMain}>{entry}</div>
                            <Tip label={`Delete ${option.name}`} text={tid("IA.Tip.Delete.saved.design", TIPS.delete)}><div>
                                <Button className={styles.remove} label={`Delete ${option.name}`} onSelect={() => act("deleteDesign", option.name)}>
                                    <img className={panel.closeIcon} src={closeIcon} />
                                </Button>
                            </div></Tip>
                        </div> : <React.Fragment key={optionId(option)}>{entry}</React.Fragment>;
                    })}
                </React.Fragment>)}
                {groups.length === 0 && !autoMatches(query) ? <div className={styles.noMatch}>{format("IA.Picker.NoMatch", [query.trim()], `Nothing matches "${query.trim()}"`)}</div> : null}
            </Scroll>
        </div> : null}
        {picker.failed ? <Advice text={picker.failed} others={picker.others} auto disabled={disabled} /> : null}
        {!picker.failed && picker.cramped ? <Advice text={picker.cramped} others={picker.others} auto={false} disabled={disabled} /> : null}
    </>;
}

/** What the planner says about the pick, with one-click designs to try instead. */
function Advice({ text, others, auto, disabled }: { text: string; others: string[]; auto: boolean; disabled: boolean }) {
    const t = useT();
    const tid = useTid();
    const format = useFormat();
    const showName = (name: string) => designNameId(name) ? t(designNameId(name)!) : name;
    const core = (text: string) => localizeCoreText(text, t);
    return <div className={panel.warning}>
        <div className={panel.warningMark}>!</div>
        <div className={styles.adviceBody}>
            <div className={panel.warningText}>{core(text)}</div>
            {others.length > 0 ? <div className={styles.adviceTitle}>{t(auto ? "IA.Picker.TheseFit" : "IA.Picker.TryInstead")}</div> : null}
            {others.map(name => <Tip key={name} label={name} text={format("IA.Tip.PlansHere", [showName(name)], `Plans a ${name.toLowerCase()} here.`)}><div className={styles.adviceAction}>
                <Button className={classes(panel.pill, styles.advicePill)} disabled={disabled} onSelect={() => act("pickDesign", `family:${name}`)}>{showName(name)}</Button>
            </div></Tip>)}
            {auto ? <Tip label="IA.Auto" tip="Auto" text={tid("IA.Tip.Auto", TIPS.auto)}><div className={styles.adviceAction}>
                <Button className={classes(panel.pill, styles.advicePill)} disabled={disabled} onSelect={() => act("pickDesign", "")}>{t("IA.Auto")}</Button>
            </div></Tip> : null}
        </div>
    </div>;
}

/** A setting of the editor: its name, then its control beside it or, for a turn's long name, under it. */
function EditRow({ label, tip, stacked = false, children }: React.PropsWithChildren<{ label: string; tip: string; stacked?: boolean }>) {
    const t = useT();
    return <Tip label={label} text={tip}><div className={stacked ? styles.turn : panel.row}>
        <div className={stacked ? styles.turnLabel : panel.label}>{t(label)}</div>
        <div className={classes(panel.editor, stacked && styles.turnControl)}>{children}</div>
    </div></Tip>;
}

/** A row's stepper: the previous and next choice round a value. */
function Stepper({ label, value, disabled, onStep }: { label: string; value: string; disabled: boolean; onStep: (by: number) => void }) {
    return <>
        <Button className={panel.stepButton} label={`Previous: ${label}`} disabled={disabled} onSelect={() => onStep(-1)}>
            <img className={classes(panel.stepIcon, panel.chevronLeft)} src={chevronIcon} />
        </Button>
        <div className={panel.stepValue}>{value}</div>
        <Button className={panel.stepButton} label={`Next: ${label}`} disabled={disabled} onSelect={() => onStep(1)}>
            <img className={classes(panel.stepIcon, panel.chevronRight)} src={chevronIcon} />
        </Button>
    </>;
}

/** Change the design on show (each turn, collector roads, the most levels) and save it under a name. */
export function DesignChanges({ picker, disabled }: { picker: PickerState; disabled: boolean }) {
    const t = useT();
    const tid = useTid();
    const format = useFormat();
    // A pick label: an id from the picker itself, a named family, or a saved design as written.
    const showName = (name: string) => name.startsWith("IA.") ? t(name) : designNameId(name) ? t(designNameId(name)!) : name;
    const core = (text: string) => localizeCoreText(text, t);
    const [open, setOpen] = useState(false);
    const [name, setName] = useState("");
    const box = useRef<HTMLInputElement>(null);
    useLayoutEffect(() => () => box.current?.blur(), []);
    const editing = open || picker.pick === "edit";
    const formWords = (form: string) => picker.choices.find(choice => choice.form === form)?.label ?? form;
    const TextInput = vanilla.TextInput;
    const placeholder = nextDesignName(picker.options);
    const save = () => {
        box.current?.blur();
        act("saveDesign", name.trim() || placeholder);
        setName("");
    };
    if (!picker.canEdit && !picker.canSave) return null;
    return <>
        {picker.custom && picker.pick === "" ? <div className={styles.hint}>{t("IA.Picker.NotNamed")}</div> : null}
        {picker.canEdit && !editing ? <Tip label="IA.Change.this.design" tip="Change this design" text={tid("IA.Tip.Change.this.design", TIPS.change)}><div className={panel.actions}>
            <Button className={classes(panel.pill, panel.wide)} disabled={disabled} onSelect={() => setOpen(true)}>{t("IA.Change.this.design")}</Button>
        </div></Tip> : null}
        {editing && picker.canEdit ? <div className={styles.editorBox}>
            {picker.turns.map((turn, index) => <EditRow key={index} label={turn.label} stacked tip={tid("IA.Tip.Turn", TIPS.turn)}>
                <Stepper label={turn.label} value={formWords(turn.form)} disabled={disabled}
                    onStep={by => act("editDesign", turnChange(index, step(picker.choices.map(choice => choice.form), turn.form, by)))} />
            </EditRow>)}
            {picker.collectorsShown ? <EditRow label="IA.Collector.roads" tip={tid("IA.Tip.Collector.roads", TIPS.collectors)}>
                <Button className={panel.toggle} label="Collector roads" disabled={disabled} sound={picker.collectors ? "toggle-off" : "toggle-on"}
                    onSelect={() => act("editDesign", collectorsChange(!picker.collectors))}>
                    <div className={classes(panel.toggleTrack, picker.collectors && panel.toggleOn)}>
                        {picker.collectors ? <img className={panel.toggleTick} src={checkIcon} /> : null}
                    </div>
                </Button>
            </EditRow> : null}
            <EditRow label="IA.Levels" tip={tid("IA.Tip.Levels", TIPS.levels)}>
                <Stepper label="Levels" value={picker.levels <= 0 ? t("IA.Levels.Any") : format("IA.Levels.UpTo", [picker.levels], `Up to ${picker.levels}`)} disabled={disabled}
                    onStep={by => act("editDesign", levelsChange(step(levelChoices(picker.mostLevels), picker.levels, by)))} />
            </EditRow>
        </div> : null}
        {picker.canSave && (editing || picker.custom) ? <Tip label="IA.Save.design" tip="Save design" text={tid("IA.Tip.Save.design", TIPS.save)}><div className={panel.row}>
            {TextInput ? <div className={styles.nameCell}><TextInput ref={box} className={styles.name} value={name} placeholder={placeholder}
                onChange={event => setName(event.target.value.slice(0, picker.longestName))} /></div> : null}
            <Button className={classes(panel.pill, styles.save)} disabled={disabled} onSelect={save}>{t("IA.Save")}</Button>
        </div></Tip> : null}
    </>;
}