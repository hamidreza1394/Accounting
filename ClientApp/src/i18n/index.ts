import i18n from 'i18next';
import { initReactI18next } from 'react-i18next';

import fa from './locales/fa.json';
import en from './locales/en.json';

const STORAGE_KEY = 'faranou.locale';

function detectInitialLocale(): string {
  if (typeof window !== 'undefined') {
    const stored = window.localStorage.getItem(STORAGE_KEY);
    if (stored === 'fa' || stored === 'en') return stored;
  }
  return 'fa';
}

void i18n.use(initReactI18next).init({
  resources: {
    fa: { translation: fa },
    en: { translation: en },
  },
  lng: detectInitialLocale(),
  fallbackLng: 'fa',
  supportedLngs: ['fa', 'en'],
  interpolation: { escapeValue: false },
  react: { useSuspense: false },
});

export function setLocale(locale: 'fa' | 'en'): void {
  void i18n.changeLanguage(locale);
  if (typeof window !== 'undefined') {
    window.localStorage.setItem(STORAGE_KEY, locale);
    document.documentElement.lang = locale;
    document.documentElement.dir = locale === 'fa' ? 'rtl' : 'ltr';
  }
}

export function isRtl(locale: string): boolean {
  return locale === 'fa';
}

export default i18n;
