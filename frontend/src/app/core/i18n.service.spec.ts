import { TestBed } from '@angular/core/testing';
import { beforeEach, describe, expect, it } from 'vitest';
import { I18nService } from './i18n.service';

describe('I18nService', () => {
  beforeEach(() => {
    localStorage.clear();
    TestBed.configureTestingModule({});
  });

  it('is English only', () => {
    const i18n = TestBed.inject(I18nService);

    expect(i18n.lang()).toBe('en');
    expect(i18n.t('notif.empty')).toBe('You have no notifications yet.');
    expect(document.documentElement.lang).toBe('en');
  });
});
