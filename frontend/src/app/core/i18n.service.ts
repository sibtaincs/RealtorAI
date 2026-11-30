import { Injectable, signal } from '@angular/core';
import { en, TranslationKey } from './i18n.en';

@Injectable({ providedIn: 'root' })
export class I18nService {
  lang = signal<'en'>('en');

  constructor() {
    if (typeof document !== 'undefined') {
      document.documentElement.lang = 'en';
    }
  }

  t(key: TranslationKey): string {
    return en[key];
  }
}
