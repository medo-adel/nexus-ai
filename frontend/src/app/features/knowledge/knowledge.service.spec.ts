import { KnowledgeService } from './knowledge.service';

describe('KnowledgeService.validateFile (contract §10: 50 MB, PDF/DOCX/TXT/MD/CSV)', () => {
  const file = (name: string, size: number, type: string) =>
    new File([new ArrayBuffer(size)], name, { type });

  it('accepts a small PDF', () => {
    expect(KnowledgeService.validateFile(file('handbook.pdf', 1024, 'application/pdf'))).toBe('ok');
  });

  it('accepts a 50 MB file exactly', () => {
    expect(KnowledgeService.validateFile(file('big.csv', 50 * 1024 * 1024, 'text/csv'))).toBe('ok');
  });

  it('rejects a file over 50 MB', () => {
    expect(KnowledgeService.validateFile(file('huge.pdf', 50 * 1024 * 1024 + 1, 'application/pdf'))).toBe('file_too_large');
  });

  it('rejects an unsupported type', () => {
    expect(KnowledgeService.validateFile(file('photo.png', 1024, 'image/png'))).toBe('unsupported_media_type');
  });

  it('accepts markdown and docx', () => {
    expect(KnowledgeService.validateFile(file('notes.md', 10, 'text/markdown'))).toBe('ok');
    expect(
      KnowledgeService.validateFile(
        file('doc.docx', 10, 'application/vnd.openxmlformats-officedocument.wordprocessingml.document'),
      ),
    ).toBe('ok');
  });
});
