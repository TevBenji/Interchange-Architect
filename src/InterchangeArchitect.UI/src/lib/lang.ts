// 界面语言：zh / en。默认中文，面板顶部的小按钮切换，选择随 mod 设置一起保存。
//
// zh() 每次取词时都会读这里，所以切换后只要让 React 重渲染一次，整块界面就换语言。
export type Lang = "zh" | "en";

let current: Lang = "en";
const listeners = new Set<() => void>();

export function getLang(): Lang {
    return current;
}

export function setLang(next: Lang): void {
    if (next === current) return;
    current = next;
    listeners.forEach(listener => listener());
}

export function subscribeLang(listener: () => void): () => void {
    listeners.add(listener);
    return () => { listeners.delete(listener); };
}
