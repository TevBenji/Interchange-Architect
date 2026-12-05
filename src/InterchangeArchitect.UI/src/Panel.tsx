// Interchange Architect. Original work by TevBenji, 2026-11 (from Footbridge Builder's panel). GPL-3.0.
// The layout follows Placemaker's panel (jackwrichards, GPL-3.0): docked on the right. The look is the game's own: its panel
// colours and font, and pill buttons. Plain elements rather than cs2/ui components, so nothing depends on the vanilla themes;
// the size slider is the game's own Slider when the registry has it (as in Stepped Streets' panel).
import React, { useEffect, useLayoutEffect, useRef, useState } from "react";
import { act, actTuning, playSound, useToolState } from "./lib/bindings";
import { ErrorBoundary } from "./lib/errorBoundary";
import {
    designLine, hectares, hintLine, laneStrips, PanelPlace, panelPlace, placeFromDrag, placeOnScreen, priorityInfo, sizeLine, statusLine,
    stepPriority, ToolState, Tuning,
} from "./lib/state";
import { HELP, Tip } from "./lib/tips";
import { vanilla } from "./lib/vanilla";
import { zh } from "./lib/zh";
import { getLang, setLang, subscribeLang } from "./lib/lang";
import { DesignChanges, DesignPicker } from "./components/DesignPicker";
import { changesShown } from "./lib/picker";
import icon from "./assets/interchange-architect.svg";
import closeIcon from "./assets/close.svg";
import chevronIcon from "./assets/chevron.svg";
import checkIcon from "./assets/check.svg";
import circleGoIcon from "./assets/circle-go.svg";
import bugIcon from "./assets/bug.svg";
import chatIcon from "./assets/chat.svg";
import styles from "./Panel.module.css";

const classes = (...names: (string | false | undefined)[]) => names.filter(Boolean).join(" ");

const stopEvent = (event: React.SyntheticEvent) => event.stopPropagation();

const LINKS = [
    { key: "bug", label: "Report a bug", icon: bugIcon },
    { key: "discord", label: "Discord", icon: chatIcon },
];

type Sound = "select-item" | "toggle-on" | "toggle-off";

export function Button({ children, onSelect, disabled = false, className, label, sound = "select-item" }: React.PropsWithChildren<{
    onSelect: () => void; disabled?: boolean; className?: string; label?: string; sound?: Sound;
}>) {
    return <button type="button" aria-label={label}
        className={classes(styles.button, className, disabled && styles.disabled)}
        onMouseEnter={() => { if (!disabled) playSound("hover-item"); }}
        onClick={event => {
            event.stopPropagation();
            if (disabled) return;
            playSound(sound);
            onSelect();
        }}>{children}</button>;
}

function Stat({ label, value }: { label: string; value: string }) {
    return <Tip label={label}><div className={styles.stat}>
        <div className={styles.statLabel}>{label}</div>
        <div className={styles.statValue}>{value}</div>
    </div></Tip>;
}

/** A section's title with a rule, and a (?) that folds out its help text underneath. */
function Section({ title, help, children }: React.PropsWithChildren<{ title: string; help: string }>) {
    const [open, setOpen] = useState(false);
    return <div className={styles.section}>
        <div className={styles.sectionHead}>
            <div className={styles.sectionTitle}>{zh(title)}</div>
            <div className={styles.sectionRule} />
            <Button className={classes(styles.help, open && styles.helpOpen)} label={`Help: ${title}`} onSelect={() => setOpen(!open)}>?</Button>
        </div>
        {open ? <div className={styles.helpText}>{zh(HELP[help] ?? "")}</div> : null}
        {children}
    </div>;
}

/** A setting's row: its name, its control, and a (?) for its own help when it has one. */
function Row({ label, help, children }: React.PropsWithChildren<{ label: string; help?: string }>) {
    const [open, setOpen] = useState(false);
    return <>
        <Tip label={label}><div className={styles.row}>
            <div className={styles.label}>{zh(label)}</div>
            <div className={styles.editor}>{children}</div>
            {help ? <Button className={classes(styles.help, open && styles.helpOpen)} label={`Help: ${label}`} onSelect={() => setOpen(!open)}>?</Button> : null}
        </div></Tip>
        {help && open ? <div className={styles.helpText}>{HELP[help]}</div> : null}
    </>;
}

function PriorityRow({ value, disabled }: { value: string; disabled: boolean }) {
    const info = priorityInfo(value);
    return <>
        <Row label="Priority" help="priority">
            <Button className={styles.stepButton} label="Previous priority" disabled={disabled}
                onSelect={() => act("setPriority", stepPriority(info.id, -1))}>
                <img className={classes(styles.stepIcon, styles.chevronLeft)} src={chevronIcon} />
            </Button>
            <div className={styles.stepValue}>{info.label}</div>
            <Button className={styles.stepButton} label="Next priority" disabled={disabled}
                onSelect={() => act("setPriority", stepPriority(info.id, 1))}>
                <img className={classes(styles.stepIcon, styles.chevronRight)} src={chevronIcon} />
            </Button>
        </Row>
        <div className={styles.meaning}>{info.meaning}</div>
    </>;
}

const SIZE_STEP = 0.1;

/** The size slider: the game's own when it is there, otherwise two step buttons round a track. One value per release. */
function SizeRow({ value, disabled }: { value: number; disabled: boolean }) {
    const [drag, setDrag] = useState<number | null>(null);
    const dragging = useRef(false);
    const pending = useRef(value);
    // A released drag keeps its value until the tool sends it back, so the thumb doesn't jump to the old one first.
    useEffect(() => { if (!dragging.current) setDrag(null); }, [value]);
    const snap = (raw: number) => Number(Math.max(0, Math.min(1, Math.round(raw / SIZE_STEP) * SIZE_STEP)).toFixed(2));
    // A new size designs the interchange again, so a drag sends one value when it ends rather than one per frame.
    const commit = (raw: number) => {
        const next = snap(raw);
        if (!disabled && Number.isFinite(next) && next !== snap(value)) { act("setSize", next); return true; }
        return false;
    };
    const shown = drag ?? value;
    const Slider = vanilla.Slider;
    return <>
        <Row label="Size" help="size">
            <div className={styles.slider}>
                {Slider ? <Slider focusKey={vanilla.focusDisabled} value={shown} start={0} end={1} gamepadStep={SIZE_STEP} disabled={disabled}
                    valueTransformer={(start, end, ratio) => snap(start + ratio * (end - start))}
                    onDragStart={() => { dragging.current = true; pending.current = value; }}
                    onChange={next => {
                        if (!Number.isFinite(next)) return;
                        if (dragging.current) { pending.current = snap(next); setDrag(pending.current); }
                        else commit(next);
                    }}
                    onDragEnd={() => { dragging.current = false; if (!commit(pending.current)) setDrag(null); }}
                /> : <div className={styles.stepper}>
                    <Button className={styles.stepButton} label="Smaller" disabled={disabled || shown <= 0} onSelect={() => commit(shown - SIZE_STEP)}>-</Button>
                    <div className={styles.track}><div className={styles.trackFill} style={{ width: `${Math.round(shown * 100)}%` }} /></div>
                    <Button className={styles.stepButton} label="Larger" disabled={disabled || shown >= 1} onSelect={() => commit(shown + SIZE_STEP)}>+</Button>
                </div>}
            </div>
        </Row>
        <div className={styles.sizeEnds}>
            <div className={styles.sizeEnd}>Compact</div>
            <div className={styles.sizeValue}>{sizeLine(shown)}</div>
            <div className={classes(styles.sizeEnd, styles.sizeEndRight)}>Realistic</div>
        </div>
    </>;
}

function ToggleRow({ label, help, value, disabled, onChange }: {
    label: string; help?: string; value: boolean; disabled: boolean; onChange: (value: boolean) => void;
}) {
    return <Row label={label} help={help}>
        <Button className={styles.toggle} label={label} disabled={disabled} sound={value ? "toggle-off" : "toggle-on"} onSelect={() => onChange(!value)}>
            <div className={classes(styles.toggleTrack, value && styles.toggleOn)}>
                {value ? <img className={styles.toggleTick} src={checkIcon} /> : null}
            </div>
        </Button>
    </Row>;
}

/** One planner number: the value in the middle, a step either side. A release plans again; the mod clamps and saves it. */
function TuningStepper({ label, current, step, min, max, digits, suffix, disabled, onChange }: {
    label: string; current: number; step: number; min: number; max: number; digits: number; suffix: string; disabled: boolean;
    onChange: (next: number) => void;
}) {
    const snap = (raw: number) => Number(Math.max(min, Math.min(max, raw)).toFixed(digits));
    return <Row label={label}>
        <Button className={styles.stepButton} label={`Less ${label}`} disabled={disabled || current <= min} onSelect={() => onChange(snap(current - step))}>
            <img className={classes(styles.stepIcon, styles.chevronLeft)} src={chevronIcon} />
        </Button>
        <div className={styles.stepValue}>{`${current}${suffix}`}</div>
        <Button className={styles.stepButton} label={`More ${label}`} disabled={disabled || current >= max} onSelect={() => onChange(snap(current + step))}>
            <img className={classes(styles.stepIcon, styles.chevronRight)} src={chevronIcon} />
        </Button>
    </Row>;
}

/** The rules a build may pass, as bits of the planner's ignore mask (see the mod's tuning file for the rest). */
const TUNING_FLAGS: readonly { bit: number; label: string }[] = [
    { bit: 1, label: "Pillars on roads" },
    { bit: 2, label: "Height gaps" },
    { bit: 4, label: "Splits" },
    { bit: 256, label: "Ramp noses" },
];

/** The planner's own numbers, folded shut until asked for: four steppers and the rules an anarchy build may pass. */
function TuningSection({ value, disabled }: { value: Tuning; disabled: boolean }) {
    const [open, setOpen] = useState(false);
    const has = (bit: number) => (value.ignore & bit) !== 0;
    const setBit = (bit: number, on: boolean) => actTuning("ignore", on ? value.ignore | bit : value.ignore & ~bit);
    return <div className={styles.section}>
        <Button className={styles.sectionHead} label={open ? "Fold tuning" : "Unfold tuning"} onSelect={() => setOpen(!open)}>
            <div className={styles.sectionTitle}>{zh("Tuning")}</div>
            <div className={styles.sectionRule} />
            <img className={classes(styles.stepIcon, open && styles.chevronOpen)} src={chevronIcon} />
        </Button>
        {open ? <>
            <div className={styles.actions}>
                <Button className={classes(styles.pill, styles.wide)} label="Reload tuning file" disabled={disabled} onSelect={() => act("reloadTuning")}>
                    <div>{zh("Reload tuning file")}</div>
                </Button>
                <Button className={styles.pill} label="Export diagnostics" disabled={disabled} onSelect={() => act("exportDiagnostics")}>
                    <div>{zh("Export diagnostics")}</div>
                </Button>
            </div>
            <TuningStepper label="Split angle" current={value.split} step={1} min={8} max={30} digits={0} suffix="°" disabled={disabled}
                onChange={next => actTuning("split", next)} />
            <TuningStepper label="Ramp leave angle" current={value.departure} step={1} min={8} max={30} digits={0} suffix="°" disabled={disabled}
                onChange={next => actTuning("departure", next)} />
            <TuningStepper label="Shared joint band" current={value.band} step={0.5} min={3.5} max={8} digits={1} suffix=" m" disabled={disabled}
                onChange={next => actTuning("band", next)} />
            <TuningStepper label="Grade boost" current={value.grade} step={0.1} min={1} max={1.8} digits={1} suffix="×" disabled={disabled}
                onChange={next => actTuning("grade", next)} />
            {TUNING_FLAGS.map(entry => <ToggleRow key={entry.bit} label={entry.label} value={has(entry.bit)} disabled={disabled}
                onChange={on => setBit(entry.bit, on)} />)}
        </> : null}
    </div>;
}
/** Lanes by hand: one road end at a time, its lanes as strips coloured by the way that takes them, and a stepper per way. */
function LanesSection({ state, disabled }: { state: ToolState; disabled: boolean }) {
    const strips = laneStrips(state.laneEndLanes, state.laneWays);
    return <Section title="Lanes" help="lanes">
        <Row label="Road end">
            <Button className={styles.stepButton} label="Previous road end" disabled={disabled} onSelect={() => act("stepLaneEnd", -1)}>
                <img className={classes(styles.stepIcon, styles.chevronLeft)} src={chevronIcon} />
            </Button>
            <div className={styles.stepValue}>{`${state.laneEnd} · ${state.laneEndLanes}`}</div>
            <Button className={styles.stepButton} label="Next road end" disabled={disabled} onSelect={() => act("stepLaneEnd", 1)}>
                <img className={classes(styles.stepIcon, styles.chevronRight)} src={chevronIcon} />
            </Button>
        </Row>
        <div className={styles.laneStrips}>
            {strips.map((way, index) => <div key={index} className={classes(styles.laneStrip, way >= 0 && styles[`laneWay${way % 4}`])} />)}
        </div>
        {state.laneWays.map((way, index) => <Row key={index} label={way.words}>
            <div className={classes(styles.laneKey, styles[`laneWay${index % 4}`])} />
            <Button className={styles.stepButton} label="Fewer lanes" disabled={disabled || way.lanes <= 0} onSelect={() => act("setWayLanes", index, way.lanes - 1)}>-</Button>
            <div className={styles.stepValue}>{way.lanes > 0 ? `${way.lanes}` : "Auto"}</div>
            <Button className={styles.stepButton} label="More lanes" disabled={disabled || way.lanes >= state.laneEndLanes} onSelect={() => act("setWayLanes", index, way.lanes + 1)}>+</Button>
        </Row>)}
    </Section>;
}

function statusTone(state: ToolState) {
    if (state.stage === "Failed") return styles.toneBad;
    if (state.stage === "Planning" || state.stage === "Building") return styles.toneBusy;
    if (state.stage === "Planned" || state.stage === "Built") return styles.toneGood;
    return styles.toneIdle;
}

/**
 * Where the panel sits. The docked place comes from the CSS; a drag only offsets the panel from it, so the docked height
 * limit still applies and the body still scrolls. Checked after every render, because the panel's height changes.
 */
function usePanelPlace(saved: PanelPlace | null, closed: boolean) {
    const dock = useRef<HTMLDivElement>(null);
    const panel = useRef<HTMLDivElement>(null);
    const stopDragging = useRef<(() => void) | null>(null);
    const [place, setPlace] = useState(saved);
    useEffect(() => setPlace(saved), [saved?.x, saved?.y]);
    useEffect(() => () => stopDragging.current?.(), [closed]);
    // A new resolution: render again, so the check below keeps the panel on the new screen.
    const [, setResized] = useState(0);
    useEffect(() => {
        const resized = () => setResized(count => count + 1);
        window.addEventListener("resize", resized);
        return () => window.removeEventListener("resize", resized);
    }, []);
    useLayoutEffect(() => {
        if (!panel.current || !dock.current) return;
        const home = dock.current.getBoundingClientRect();
        const box = panel.current.getBoundingClientRect();
        const at = place ? placeOnScreen(place, box.width, box.height, window.innerWidth, window.innerHeight) : home;
        panel.current.style.left = `${at.left - home.left}px`;
        panel.current.style.top = `${at.top - home.top}px`;
    });

    // Gameface has no HTML drag and drop. A press with no real movement stays a click, so a double-click moves nothing.
    const startDrag = (event: React.MouseEvent) => {
        if (event.button !== 0 || !panel.current) return;
        const box = panel.current.getBoundingClientRect();
        const fromX = event.clientX, fromY = event.clientY;
        let dropped: PanelPlace | null = null;
        const move = (moved: MouseEvent) => {
            const x = moved.clientX - fromX, y = moved.clientY - fromY;
            if (!dropped && Math.abs(x) + Math.abs(y) < 3) return;
            dropped = placeFromDrag(box.left + x, box.top + y, box.width, box.height, window.innerWidth, window.innerHeight);
            setPlace(dropped);
        };
        const stop = () => {
            document.removeEventListener("mousemove", move);
            document.removeEventListener("mouseup", release);
            stopDragging.current = null;
        };
        const release = () => {
            stop();
            if (dropped) act("setPanelPlace", dropped.x, dropped.y);
        };
        stopDragging.current?.();
        stopDragging.current = stop;
        document.addEventListener("mousemove", move);
        document.addEventListener("mouseup", release);
    };
    const putBack = () => { setPlace(null); act("setPanelPlace", -1, -1); };
    return { dock, panel, startDrag, putBack };
}

function InterchangePanel() {
    const state = useToolState();
    const place = usePanelPlace(panelPlace(state.settings), state.stage === "Closed");
    // 语言：跟着存档里的选择，按钮切换时让整块面板重渲染一次。
    const [, bumpLanguage] = useState(0);
    useEffect(() => subscribeLang(() => bumpLanguage(count => count + 1)), []);
    useEffect(() => {
        const wanted = state.settings.language === "en" ? "en" : "zh";
        if (wanted !== getLang()) setLang(wanted);
    }, [state.settings.language]);
    if (state.stage === "Closed") return null;
    const collapsed = state.settings.panelCollapsed;
    const links = LINKS.filter(link => link.key !== "discord" || state.discord);
    const building = state.stage === "Building";
    const planned = state.stage === "Planned" && state.label.length > 0;
    // The tool lists its summary among the messages too; showing it twice reads as noise.
    const messages = state.messages.filter(message => message !== state.summary && message !== statusLine(state) && message !== state.warning
        && message !== state.picker.failed);
    // The picker stays while the area is planned again (a pick or a change starts a new plan) and when a pick can't be built;
    // once built, its ends are joined and the list is spent.
    const picking = state.areaClosed && state.picker.options.length > 0 && state.stage !== "Built";

    return <div className={styles.dock}>
        <div className={styles.wrap} ref={place.dock}>
            <div className={styles.panel} ref={place.panel} onMouseDown={stopEvent}>
                <div className={styles.header} onMouseDown={place.startDrag} onDoubleClick={place.putBack}>
                    <div className={styles.accentBar} />
                    <img className={styles.headerIcon} src={icon} />
                    <div className={styles.title}>Interchange Architect</div>
                    <div className={styles.headerButtons} onMouseDown={stopEvent} onDoubleClick={stopEvent}>
                        <Button className={styles.lang} label="Switch language" onSelect={() => {
                            const next = getLang() === "zh" ? "en" : "zh";
                            setLang(next);
                            act("setLanguage", next);
                        }}>
                            <div className={styles.langText}>{getLang() === "zh" ? "EN" : "中"}</div>
                        </Button>
                        <Button className={styles.close} label={collapsed ? "Expand" : "Collapse"} onSelect={() => act("setPanelCollapsed", !collapsed)}>
                            <img className={classes(styles.closeIcon, !collapsed && styles.chevronOpen)} src={chevronIcon} />
                        </Button>
                        {links.map(link => <Tip key={link.key} label={link.label}><div>
                            <Button className={styles.close} label={link.label} onSelect={() => act("openLink", link.key)}>
                                <img className={styles.closeIcon} src={link.icon} />
                            </Button>
                        </div></Tip>)}
                        <Button className={styles.close} label="Close" onSelect={() => act("close")}>
                            <img className={styles.closeIcon} src={closeIcon} />
                        </Button>
                    </div>
                </div>

                {collapsed ? null : <>
                    <div className={styles.content}>
                        <div className={classes(styles.status, statusTone(state))} aria-live="polite">
                            <div className={styles.statusText}>{statusLine(state)}</div>
                            {building ? <div className={styles.progressTrack}>
                                <div className={styles.progressFill} style={{ width: `${Math.round(state.progress * 100)}%` }} />
                            </div> : null}
                            <div className={styles.hints}>{hintLine(state)}</div>
                        </div>
                        {state.warning ? <div className={styles.warning}>
                            <div className={styles.warningMark}>!</div>
                            <div className={styles.warningText}>{state.warning}</div>
                        </div> : null}
                        {messages.map((message, index) => <div key={index} className={styles.message}>
                            <div className={styles.messageDot} />
                            <div className={styles.messageText}>{message}</div>
                        </div>)}
                        {state.roomMetres > 0 && state.roomLine && !building ? <>
                            <div className={styles.message}>
                                <div className={styles.messageDot} />
                                <div className={styles.messageText}>{state.roomLine}</div>
                            </div>
                            <Tip label="Make it bigger"><div className={styles.actions}>
                                <Button className={classes(styles.pill, styles.wide)} onSelect={() => act("growArea")}>{`Make it bigger (${Math.round(state.roomMetres)} m)`}</Button>
                            </div></Tip>
                        </> : null}

                        {state.areaClosed ? <Section title="Open ends" help="ends">
                            {state.endsLine ? <div className={styles.endsLine}>{state.endsLine}</div> : null}
                            <div className={styles.card}>
                                <Stat label="Open road ends" value={state.stage === "Planning" && state.openEnds === 0 ? "Reading..." : `${state.openEnds}`} />
                                <Stat label="Area" value={hectares(state.areaSquareMetres)} />
                            </div>
                        </Section> : null}

                        {planned || picking ? <Section title="Design" help="design">
                            {picking ? <DesignPicker picker={state.picker} disabled={building} /> : null}
                            {planned ? <>
                            <div className={styles.designLabel}>{state.label}</div>
                            {state.reason ? <div className={styles.reason}>{state.reason}</div> : null}
                            {state.description ? <div className={styles.description}>{state.description}</div> : null}
                            <div className={styles.card}>
                                <Stat label="Ramps" value={`${state.ramps}`} />
                                <Stat label="Bridges" value={`${state.bridges}`} />
                                <Stat label="Levels" value={`${state.levels}`} />
                                <Stat label="Design" value={designLine(state.design, state.designs)} />
                            </div>
                            <Tip label="Next design"><div className={styles.actions}>
                                <Button className={classes(styles.pill, styles.wide)} disabled={state.designs < 2} onSelect={() => act("nextDesign")}>Next design</Button>
                            </div></Tip>
                            </> : null}
                            {changesShown(planned, state.picker) ? <DesignChanges picker={state.picker} disabled={building} /> : null}
                        </Section> : null}

                        {planned && state.laneEnd ? <LanesSection state={state} disabled={building} /> : null}

                        {state.report.length > 0 ? <div className={styles.report}>
                            {state.report.map((line, index) => <div key={index} className={styles.reportLine}>{line}</div>)}
                        </div> : null}

                        {state.areaClosed ? <Section title="Settings" help="settings">
                            <PriorityRow value={state.settings.priority} disabled={building} />
                            <SizeRow value={state.settings.size} disabled={building} />
                            <ToggleRow label="Shape the ground" help="ground" value={state.settings.shapeGround} disabled={building}
                                onChange={value => act("setShapeGround", value)} />
                        </Section> : null}

                        {state.areaClosed ? <TuningSection value={state.settings.tuning} disabled={building} /> : null}

                        {state.areaClosed || state.canRemove ? <Section title="Build" help="build">
                            {state.areaClosed ? <Tip label="Build"><div className={styles.actions}>
                                <Button className={styles.primary} disabled={!state.canBuild || building}
                                    onSelect={() => act("build")}>
                                    <div>{zh("Build")}</div>
                                    {state.canBuild && !building ? <img className={styles.pillIcon} src={circleGoIcon} /> : null}
                                </Button>
                            </div></Tip> : null}
                            {state.canRemove ? <Tip label="Remove last interchange" text={state.removeSummary ? `Takes away ${state.removeSummary}.` : undefined}>
                                <div className={styles.actions}>
                                    <Button className={classes(styles.pill, styles.wide)} disabled={building} onSelect={() => act("removeLast")}>Remove last interchange</Button>
                                </div>
                            </Tip> : null}
                        </Section> : null}

                        {state.corners > 0 || state.picked > 0 ? <Tip label={state.picking ? "Clear roads" : "Clear area"}><div className={styles.actions}>
                            <Button className={classes(styles.pill, styles.wide)} disabled={building} onSelect={() => act("clearArea")}>{state.picking ? "Clear roads" : "Clear area"}</Button>
                        </div></Tip> : null}
                        <Tip label={state.picking ? "Draw an area instead" : "Pick roads instead"}><div className={styles.actions}>
                            <Button className={classes(styles.pill, styles.wide)} disabled={building} onSelect={() => act("setPicking", !state.picking)}>
                                {state.picking ? "Draw an area instead" : "Pick roads instead"}
                            </Button>
                        </div></Tip>
                    </div>

                    <div className={styles.footer}>
                        <div className={styles.links}>
                            {links.map((link, index) => <Tip key={link.key} label={link.label}>
                                <div className={classes(styles.linkCell, index + 1 < links.length && styles.linkGap)}>
                                    <Button className={styles.link} onSelect={() => act("openLink", link.key)}>
                                        <img className={styles.linkIcon} src={link.icon} />
                                        <div>{link.label}</div>
                                    </Button>
                                </div>
                            </Tip>)}
                        </div>
                    </div>
                </>}
            </div>
        </div>
    </div>;
}

export function PanelRoot() {
    return <ErrorBoundary name="panel"><InterchangePanel /></ErrorBoundary>;
}
