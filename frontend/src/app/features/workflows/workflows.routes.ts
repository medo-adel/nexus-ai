import { Routes } from '@angular/router';
import { WorkflowsComponent } from './workflows.component';

export const WORKFLOWS_ROUTES: Routes = [
  { path: '', component: WorkflowsComponent },
  { path: ':id', component: WorkflowsComponent },
];
