// Interchange Architect. Original work by TevBenji, 2026-11. GPL-3.0.
// Panel words: semantic ids (IA.*) asked of the game's own table (cs2/l10n).
// 1.7.0f1 exports useLocalization() (returning { translate }); useCachedLocalization is the older name.
// When neither is present the English from FALLBACKS is shown, then the id itself.
import { useMemo } from "react";
import { FALLBACKS } from "./fallbacks";

type Translate = (id: string, fallback?: string | null) => string | null;

const module_ = ((window as unknown as Record<string, unknown>)["cs2/l10n"] ?? {}) as Record<string, unknown>;

const hookName = typeof module_.useLocalization === "function" ? "useLocalization"
    : typeof module_.useCachedLocalization === "function" ? "useCachedLocalization"
        : "";
const hook = hookName ? module_[hookName] as (...args: unknown[]) => unknown : null;

function english(id: string): string {
    return FALLBACKS[id] ?? id;
}

function translateText(translate: Translate | undefined, id: string): string {
    const fallback = english(id);
    if (!id || typeof translate !== "function") return fallback;
    try { return translate(id, fallback) || fallback; } catch { return fallback; }
}

function useTWithGame(): (id: string) => string {
    // eslint-disable-next-line react-hooks/rules-of-hooks
    const returned = (hook as (...args: unknown[]) => unknown)() as { translate?: Translate };
    const translate = returned?.translate;
    return useMemo(() => (id: string) => translateText(translate, id), [translate]);
}

function useTPlain(): (id: string) => string {
    return useMemo(() => (id: string) => english(id), []);
}

/** An explicit id with an English fallback, for long help texts. */
export function useTid(): (id: string, fallback: string) => string {
    // eslint-disable-next-line react-hooks/rules-of-hooks
    const returned = hook ? (hook as (...args: unknown[]) => unknown)() as { translate?: Translate } : {};
    const translate = returned?.translate;
    return useMemo(() => (id: string, fallback: string) => {
        if (typeof translate !== "function") return fallback;
        try { return translate(id, fallback) || fallback; } catch { return fallback; }
    }, [translate]);
}

export const useT: () => (id: string) => string = hook ? useTWithGame : useTPlain;

/** A translated template with {0}/{1} arguments: the English fallback is used when the id has no text. */
export function useFormat(): (id: string, args: (string | number)[], fallback: string) => string {
    const t = useT();
    return useMemo(() => (id: string, args: (string | number)[], fallback: string) => {
        const translated = t(id);
        const template = translated === id ? fallback : translated;
        return template.replace(/\{(\d+)\}/g, (match, index) => String(args[Number(index)] ?? match));
    }, [t]);
}
