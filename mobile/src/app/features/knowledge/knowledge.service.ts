/* COPIED from frontend/src/app/features (same path) — see mobile/src/app/core note. */
import { Injectable, inject } from '@angular/core';
import { Observable } from 'rxjs';
import { ApiClient } from '../../core/http/api-client';
import { AskAccepted, Conversation, KnowledgeChunk, KnowledgeDocument, KnowledgeUploadAccepted, ListParams, MemoryEntry, Page } from '../../core/http/models';

/** Knowledge + conversations + memory entries (contract §§10–11). */
@Injectable({ providedIn: 'root' })
export class KnowledgeService {
  private readonly api = inject(ApiClient);

  static readonly MAX_FILE_BYTES = 50 * 1024 * 1024;
  static readonly ALLOWED_EXTENSIONS = ['pdf', 'docx', 'txt', 'md', 'markdown', 'csv'];
  static readonly ALLOWED_MIME = new Set([
    'application/pdf',
    'application/vnd.openxmlformats-officedocument.wordprocessingml.document',
    'text/plain',
    'text/markdown',
    'text/csv',
  ]);

  static validateFile(file: File): 'ok' | 'file_too_large' | 'unsupported_media_type' {
    if (file.size > KnowledgeService.MAX_FILE_BYTES) return 'file_too_large';
    const ext = file.name.split('.').pop()?.toLowerCase() ?? '';
    if (!KnowledgeService.ALLOWED_EXTENSIONS.includes(ext)) return 'unsupported_media_type';
    return 'ok';
  }

  listDocuments(orgId: string, params: ListParams): Observable<Page<KnowledgeDocument>> {
    return this.api.get<Page<KnowledgeDocument>>(this.api.org(orgId) + '/knowledge/documents', params);
  }

  upload(orgId: string, file: File, language?: string, title?: string): Observable<KnowledgeUploadAccepted> {
    const form = new FormData();
    form.append('file', file);
    if (language) form.append('language', language);
    if (title) form.append('title', title);
    return this.api.upload<KnowledgeUploadAccepted>(
      this.api.org(orgId) + '/knowledge/documents',
      form,
      ApiClient.newIdempotencyKey(),
    );
  }

  getDocument(orgId: string, documentId: string, version?: number): Observable<KnowledgeDocument> {
    const suffix = version !== undefined ? `?version=${version}` : '';
    return this.api.get<KnowledgeDocument>(`${this.api.org(orgId)}/knowledge/documents/${documentId}${suffix}`);
  }

  deleteDocument(orgId: string, documentId: string): Observable<void> {
    return this.api.delete(`${this.api.org(orgId)}/knowledge/documents/${documentId}`);
  }

  listVersions(orgId: string, documentId: string, params: ListParams): Observable<Page<KnowledgeDocument>> {
    return this.api.get<Page<KnowledgeDocument>>(
      `${this.api.org(orgId)}/knowledge/documents/${documentId}/versions`,
      params,
    );
  }

  listChunks(orgId: string, documentId: string, params: ListParams): Observable<Page<KnowledgeChunk>> {
    return this.api.get<Page<KnowledgeChunk>>(
      `${this.api.org(orgId)}/knowledge/documents/${documentId}/chunks`,
      params,
    );
  }

  ask(orgId: string, body: { question: string; language?: string; documentIds?: string[]; topK?: number; conversationId?: string }): Observable<AskAccepted> {
    return this.api.post<AskAccepted>(this.api.org(orgId) + '/knowledge/ask', body, ApiClient.newIdempotencyKey());
  }

  listConversations(orgId: string, params: ListParams): Observable<Page<Conversation>> {
    return this.api.get<Page<Conversation>>(this.api.org(orgId) + '/conversations', params);
  }

  getConversation(orgId: string, conversationId: string): Observable<Conversation> {
    return this.api.get<Conversation>(`${this.api.org(orgId)}/conversations/${conversationId}`);
  }

  deleteConversation(orgId: string, conversationId: string): Observable<void> {
    return this.api.delete(`${this.api.org(orgId)}/conversations/${conversationId}`);
  }

  listMemoryEntries(orgId: string, params: ListParams): Observable<Page<MemoryEntry>> {
    return this.api.get<Page<MemoryEntry>>(this.api.org(orgId) + '/memory/entries', params);
  }

  deleteMemoryEntry(orgId: string, entryId: string): Observable<void> {
    return this.api.delete(`${this.api.org(orgId)}/memory/entries/${entryId}`);
  }
}
