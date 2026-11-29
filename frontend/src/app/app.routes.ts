import { Routes } from '@angular/router';
import { authGuard, permissionGuard } from './core/auth/guards';

/** Lazy-loaded feature routes (one route per feature, folder-structure §2). */
export const routes: Routes = [
  { path: '', redirectTo: 'dashboard', pathMatch: 'full' },
  {
    path: 'login',
    loadChildren: () => import('./features/auth/auth.routes').then((m) => m.AUTH_ROUTES),
  },
  {
    path: 'dashboard',
    canActivate: [authGuard],
    loadChildren: () => import('./features/dashboard/dashboard.routes').then((m) => m.DASHBOARD_ROUTES),
  },
  {
    path: 'organizations',
    canActivate: [authGuard, permissionGuard('organizations.read')],
    loadChildren: () => import('./features/organizations/organizations.routes').then((m) => m.ORGANIZATIONS_ROUTES),
  },
  {
    path: 'agents',
    canActivate: [authGuard, permissionGuard('agents.read')],
    loadChildren: () => import('./features/agents/agents.routes').then((m) => m.AGENTS_ROUTES),
  },
  {
    path: 'workflows',
    canActivate: [authGuard, permissionGuard('workflows.read')],
    loadChildren: () => import('./features/workflows/workflows.routes').then((m) => m.WORKFLOWS_ROUTES),
  },
  {
    path: 'executions',
    canActivate: [authGuard, permissionGuard('executions.read')],
    loadChildren: () => import('./features/executions/executions.routes').then((m) => m.EXECUTIONS_ROUTES),
  },
  {
    path: 'knowledge',
    canActivate: [authGuard, permissionGuard('knowledge.read')],
    loadChildren: () => import('./features/knowledge/knowledge.routes').then((m) => m.KNOWLEDGE_ROUTES),
  },
  {
    path: 'approvals',
    canActivate: [authGuard, permissionGuard('approvals.read')],
    loadChildren: () => import('./features/approvals/approvals.routes').then((m) => m.APPROVALS_ROUTES),
  },
  {
    path: 'tasks',
    canActivate: [authGuard, permissionGuard('tasks.read')],
    loadChildren: () => import('./features/tasks/tasks.routes').then((m) => m.TASKS_ROUTES),
  },
  {
    path: 'monitoring',
    canActivate: [authGuard, permissionGuard('monitoring.read')],
    loadChildren: () => import('./features/monitoring/monitoring.routes').then((m) => m.MONITORING_ROUTES),
  },
  {
    path: 'settings',
    canActivate: [authGuard],
    loadChildren: () => import('./features/settings/settings.routes').then((m) => m.SETTINGS_ROUTES),
  },
  { path: '**', redirectTo: 'dashboard' },
];
