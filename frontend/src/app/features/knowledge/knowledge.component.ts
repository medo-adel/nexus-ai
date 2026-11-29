import { Component, inject, signal } from '@angular/core';
import { FormBuilder, ReactiveFormsModule, Validators } from '@angular/forms';
import { MatButtonModule } from '@angular/material/button';
import { MatCardModule } from '@angular/material/card';
import { MatFormFieldModule } from '@angular/material/form-field';
import { MatInputModule } from '@angular/material/input';
import { MatSelectModule } from '@angular/material/select';
import { MatSnackBar, MatSnackBarModule } from '@angular/material/snack-bar';
import { OnDestroy } from '@angular/core';
import { Subscription } from 'rxjs';
import { TranslatePipe } from '../../core/i18n/translate.pipe';
import { TranslateService } from '../../core/i18n/translate.service';
import { AuthService } from '../../core/auth/auth.service';
import { KnowledgeService } from './knowledge.service';
import { SignalRService } from '../../core/signalr/signalr.service';
import { LoadingComponent, EmptyStateComponent, errorKey } from '../../shared/components/shared-ui';
import { KnowledgeChunk, KnowledgeDocument } from '../../core/http/models';

/**
 * Knowledge documents: upload (50 MB / type validated client-side AND server
 * 413/415 surfaced), list, versions, chunks (contract §10).
 * Upload is 202 accepted — status updates live via document.status_changed.
 */
@Component({
  selector: 'app-knowledge',
  standalone: true,
  imports: [ReactiveFormsModule, MatButtonModule, MatCardModule, MatFormFieldModule, MatInputModule, MatSelectModule, MatSnackBarModule, TranslatePipe, LoadingComponent, EmptyStateComponent],
  template: `
    <h1>{{ 'knowledge.title' | t }}</h1>
    @if (loading()) { <app-loading /> }
    @if (error()) { <p class="error">{{ error() | t }}</p> }
    @if (!loading() && !error()) {
      @if (canUpload()) {
        <mat-card>
          <mat-card-header><mat-card-title>{{ 'knowledge.uploadTitle' | t }}</mat-card-title></mat-card-header>
          <mat-card-content>
            <p class="muted">{{ 'knowledge.chooseFile' | t }}</p>
            <input type="file" (change)="onFile($event)" accept=".pdf,.docx,.txt,.md,.markdown,.csv" />
            @if (fileError()) { <p class="error">{{ fileError() }}</p> }
            <div class="row">
              <mat-form-field appearance="outline">
                <mat-label>{{ 'common.language' | t }}</mat-label>
                <mat-select [(value)]="uploadLang">
                  <mat-option value="ar">{{ 'common.arabic' | t }}</mat-option>
                  <mat-option value="en">{{ 'common.english' | t }}</mat-option>
                </mat-select>
              </mat-form-field>
              <button mat-raised-button color="primary" (click)="upload()" [disabled]="!file() || busy()">{{ 'knowledge.upload' | t }}</button>
            </div>
          </mat-card-content>
        </mat-card>
      }
      <h2>{{ 'knowledge.documents' | t }}</h2>
      @if (documents().length === 0) { <app-empty-state messageKey="knowledge.noDocuments" /> }
      @for (d of documents(); track d.id) {
        <mat-card class="row-card">
          <mat-card-content>
            <div><strong>{{ d.title }}</strong><br /><span class="muted">{{ d.originalFileName }} · {{ (d.fileSizeBytes / 1024).toFixed(0) }} KB · v{{ d.version }} · {{ d.chunkCount }} {{ 'knowledge.chunkCount' | t }}</span>
            @if (d.error) { <br /><span class="error">{{ d.error.code }} — {{ d.error.message }}</span> }</div>
            <span class="status">{{ d.status }}</span>
            <button mat-button (click)="toggleVersions(d)">{{ 'knowledge.versions' | t }}</button>
            <button mat-button (click)="toggleChunks(d)">{{ 'knowledge.chunks' | t }}</button>
            @if (canDelete()) { <button mat-button color="warn" (click)="deleteDoc(d)">{{ 'common.delete' | t }}</button> }
          </mat-card-content>
          @if (openDocId() === d.id && versions().length) {
            <mat-card-content>
              @for (v of versions(); track v.version) {
                <p>v{{ v.version }} — {{ v.status }} · {{ v.chunkCount }} {{ 'knowledge.chunkCount' | t }} · {{ v.createdAt }}</p>
              }
            </mat-card-content>
          }
          @if (openDocId() === d.id && chunks().length) {
            <mat-card-content>
              @for (c of chunks(); track c.id) {
                <p><strong>#{{ c.chunkIndex }}</strong> (v{{ c.documentVersion }}, {{ c.tokenCount }} tokens): {{ c.chunkText.slice(0, 200) }}</p>
              }
            </mat-card-content>
          }
        </mat-card>
      }
      <div class="pager">
        <button mat-button (click)="prevPage()" [disabled]="page() <= 1">{{ 'common.previous' | t }}</button>
        <span>{{ 'common.page' | t }} {{ page() }} {{ 'common.of' | t }} {{ totalPages() }}</span>
        <button mat-button (click)="nextPage()" [disabled]="!hasNext()">{{ 'common.next' | t }}</button>
      </div>
    }
  `,
  styles: [`.row-card{margin:8px 0}.row-card mat-card-content{display:flex;gap:16px;align-items:center;flex-wrap:wrap}.muted{color:var(--nexus-muted);font-size:13px}.status{font-weight:600}.error{color:#c62828}.row{display:flex;gap:12px;align-items:flex-start;margin-top:12px}.pager{display:flex;gap:12px;align-items:center;margin-top:12px}`],
})
export class KnowledgeComponent implements OnDestroy {
  private readonly auth = inject(AuthService);
  private readonly knowledge = inject(KnowledgeService);
  private readonly fb = inject(FormBuilder);
  private readonly snack = inject(MatSnackBar);
  private readonly i18n = inject(TranslateService);
  private readonly signalr = inject(SignalRService);
  private sub?: Subscription;

  readonly documents = signal<KnowledgeDocument[]>([]);
  readonly versions = signal<KnowledgeDocument[]>([]);
  readonly chunks = signal<KnowledgeChunk[]>([]);
  readonly openDocId = signal<string | null>(null);
  readonly loading = signal(true);
  readonly error = signal('');
  readonly file = signal<File | null>(null);
  readonly fileError = signal('');
  readonly busy = signal(false);
  readonly page = signal(1);
  readonly totalPages = signal(1);
  uploadLang: 'ar' | 'en' = 'ar';

  constructor() {
    this.uploadLang = this.i18n.currentLang;
    this.load();
    this.sub = this.signalr.documentStatus$.subscribe((ev) => {
      // Live ingestion update: refresh the list (REST stays the source of truth).
      if (ev.documentId) this.load();
    });
  }

  ngOnDestroy(): void {
    this.sub?.unsubscribe();
  }

  canUpload(): boolean { return this.auth.hasPermission('knowledge.upload'); }
  canDelete(): boolean { return this.auth.hasPermission('knowledge.delete'); }
  hasNext(): boolean { return this.page() < this.totalPages(); }

  load(): void {
    const orgId = this.auth.organizationId();
    if (!orgId) { this.loading.set(false); this.error.set('errors.unauthorized'); return; }
    this.knowledge.listDocuments(orgId, { page: this.page(), pageSize: 20, sort: 'createdAt:desc' }).subscribe({
      next: (p) => { this.documents.set(p.items); this.totalPages.set(p.totalPages); this.loading.set(false); },
      error: (err: unknown) => { this.loading.set(false); this.error.set(errorKey(err)); },
    });
  }

  onFile(event: Event): void {
    const input = event.target as HTMLInputElement;
    const f = input.files?.[0] ?? null;
    this.file.set(f);
    this.fileError.set('');
    if (!f) return;
    const verdict = KnowledgeService.validateFile(f);
    if (verdict === 'file_too_large') this.fileError.set(this.i18n.t('knowledge.fileTooLarge'));
    if (verdict === 'unsupported_media_type') this.fileError.set(this.i18n.t('knowledge.unsupportedType'));
    if (verdict !== 'ok') this.file.set(null);
  }

  upload(): void {
    const orgId = this.auth.organizationId();
    const f = this.file();
    if (!orgId || !f) return;
    this.busy.set(true);
    this.knowledge.upload(orgId, f, this.uploadLang).subscribe({
      next: () => {
        this.busy.set(false);
        this.file.set(null);
        this.snack.open(this.i18n.t('knowledge.uploadAccepted'), undefined, { duration: 4000 });
        this.load();
      },
      error: (err: unknown) => {
        this.busy.set(false);
        this.snack.open(this.i18n.t(errorKey(err)), undefined, { duration: 5000 });
      },
    });
  }

  toggleVersions(d: KnowledgeDocument): void {
    const orgId = this.auth.organizationId();
    if (!orgId) return;
    if (this.openDocId() === d.id && this.versions().length) { this.openDocId.set(null); this.versions.set([]); return; }
    this.knowledge.listVersions(orgId, d.id, { page: 1, pageSize: 20 }).subscribe({
      next: (p) => { this.versions.set(p.items); this.chunks.set([]); this.openDocId.set(d.id); },
      error: (err: unknown) => this.snack.open(this.i18n.t(errorKey(err)), undefined, { duration: 4000 }),
    });
  }

  toggleChunks(d: KnowledgeDocument): void {
    const orgId = this.auth.organizationId();
    if (!orgId) return;
    if (this.openDocId() === d.id && this.chunks().length) { this.openDocId.set(null); this.chunks.set([]); return; }
    this.knowledge.listChunks(orgId, d.id, { page: 1, pageSize: 20 }).subscribe({
      next: (p) => { this.chunks.set(p.items); this.versions.set([]); this.openDocId.set(d.id); },
      error: (err: unknown) => this.snack.open(this.i18n.t(errorKey(err)), undefined, { duration: 4000 }),
    });
  }

  deleteDoc(d: KnowledgeDocument): void {
    const orgId = this.auth.organizationId();
    if (!orgId) return;
    if (!window.confirm(this.i18n.t('knowledge.confirmDeleteDocument'))) return;
    this.knowledge.deleteDocument(orgId, d.id).subscribe({
      next: () => { this.snack.open(this.i18n.t('knowledge.documentDeleted'), undefined, { duration: 3000 }); this.load(); },
      error: (err: unknown) => this.snack.open(this.i18n.t(errorKey(err)), undefined, { duration: 4000 }),
    });
  }

  prevPage(): void { if (this.page() > 1) { this.page.update((p) => p - 1); this.load(); } }
  nextPage(): void { if (this.hasNext()) { this.page.update((p) => p + 1); this.load(); } }
}
