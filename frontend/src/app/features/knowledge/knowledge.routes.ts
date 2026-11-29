import { Routes } from '@angular/router';
import { KnowledgeComponent } from './knowledge.component';
import { KnowledgeQaComponent } from './qa.component';

export const KNOWLEDGE_ROUTES: Routes = [
  { path: '', component: KnowledgeComponent },
  { path: 'ask', component: KnowledgeQaComponent },
];
