import { Routes } from '@angular/router';
import { authGuard, permissionGuard } from './core/auth/guards';

/** Mobile scope only (Phase 7B): auth, Knowledge Q&A, approvals, execution status. */
export const routes: Routes = [
  { path: '', redirectTo: 'knowledge/ask', pathMatch: 'full' },
  {
    path: 'login',
    loadChildren: () => import('./features/auth/auth.routes').then((m) => m.AUTH_ROUTES),
  },
  {
    path: 'knowledge/ask',
    canActivate: [authGuard, permissionGuard('knowledge.ask', 'knowledge.read')],
    loadChildren: () => import('./features/knowledge/knowledge.routes').then((m) => m.KNOWLEDGE_ROUTES),
  },
  {
    path: 'approvals',
    canActivate: [authGuard, permissionGuard('approvals.read')],
    loadChildren: () => import('./features/approvals/approvals.routes').then((m) => m.APPROVALS_ROUTES),
  },
  {
    path: 'executions',
    canActivate: [authGuard, permissionGuard('executions.read')],
    loadChildren: () => import('./features/executions/executions.routes').then((m) => m.EXECUTIONS_ROUTES),
  },
  { path: '**', redirectTo: 'knowledge/ask' },
];
