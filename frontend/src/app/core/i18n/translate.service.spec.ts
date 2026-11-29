import { TestBed } from '@angular/core/testing';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { provideHttpClient } from '@angular/common/http';
import { TranslateService } from './translate.service';

describe('TranslateService (JSON dictionaries, ar default)', () => {
  let service: TranslateService;
  let httpMock: HttpTestingController;

  beforeEach(() => {
    TestBed.configureTestingModule({
      providers: [provideHttpClient(), provideHttpClientTesting(), TranslateService],
    });
    service = TestBed.inject(TranslateService);
    httpMock = TestBed.inject(HttpTestingController);
  });

  afterEach(() => httpMock.verify());

  it('loads ar.json, resolves nested keys, and sets RTL', async () => {
    const p = service.load('ar');
    const req = httpMock.expectOne('assets/i18n/ar.json');
    req.flush({ nav: { dashboard: 'لوحة التحكم' }, greeting: 'مرحبًا {{name}}' });
    await p;
    expect(service.currentLang).toBe('ar');
    expect(document.documentElement.dir).toBe('rtl');
    expect(service.t('nav.dashboard')).toBe('لوحة التحكم');
    expect(service.t('greeting', { name: 'محمد' })).toBe('مرحبًا محمد');
  });

  it('falls back to the key itself when a translation is missing', async () => {
    const p = service.load('en');
    const req = httpMock.expectOne('assets/i18n/en.json');
    req.flush({ nav: { dashboard: 'Dashboard' } });
    await p;
    expect(service.t('nav.missing_key')).toBe('nav.missing_key');
    expect(document.documentElement.dir).toBe('ltr');
  });
});
