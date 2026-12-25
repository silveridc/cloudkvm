import { createContext, useCallback, useContext, useEffect, useMemo, useState, type ReactNode } from 'react';
import { messages, type Locale, type MessageKey } from './messages';

export type { Locale, MessageKey } from './messages';
export { translateApiMessage } from './api-messages';

const storageKey = 'kvmcontrol.locale';
let activeLocale: Locale = 'zh-CN';

export function readStoredLocale(): Locale {
    try {
        const stored = localStorage.getItem(storageKey);
        if (stored === 'zh-CN' || stored === 'en-US') return stored;
    } catch { /* Storage may be restricted. */ }
    return 'zh-CN';
}

export function getActiveLocale(): Locale {
    return activeLocale;
}

export function translate(locale: Locale, key: MessageKey, params?: Record<string, string | number>): string {
    const template = messages[locale][key] ?? messages['zh-CN'][key];
    if (!params) return template;
    return template.replace(/\{(\w+)\}/g, (_match, name: string) => String(params[name] ?? ''));
}

interface I18nContextValue {
    locale: Locale;
    setLocale: (locale: Locale) => void;
    toggleLocale: () => void;
    t: (key: MessageKey, params?: Record<string, string | number>) => string;
}

const I18nContext = createContext<I18nContextValue>({
    locale: 'zh-CN',
    setLocale: () => {},
    toggleLocale: () => {},
    t: (key, params) => translate('zh-CN', key, params),
});

export function I18nProvider({ children }: { children: ReactNode }) {
    const [locale, setLocaleState] = useState<Locale>(() => {
        const initial = readStoredLocale();
        activeLocale = initial;
        return initial;
    });

    const setLocale = useCallback((next: Locale) => {
        activeLocale = next;
        setLocaleState(next);
        try { localStorage.setItem(storageKey, next); } catch { /* Ignore storage errors. */ }
    }, []);

    const toggleLocale = useCallback(() => {
        setLocale(activeLocale === 'zh-CN' ? 'en-US' : 'zh-CN');
    }, [setLocale]);

    useEffect(() => {
        activeLocale = locale;
        document.documentElement.lang = locale;
    }, [locale]);

    const t = useCallback((key: MessageKey, params?: Record<string, string | number>) => translate(locale, key, params), [locale]);
    const value = useMemo<I18nContextValue>(() => ({ locale, setLocale, toggleLocale, t }), [locale, setLocale, toggleLocale, t]);

    return <I18nContext.Provider value={value}>{children}</I18nContext.Provider>;
}

export function useI18n(): I18nContextValue {
    return useContext(I18nContext);
}
