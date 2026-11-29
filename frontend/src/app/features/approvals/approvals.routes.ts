import { Routes } from '@angular/router';
import { ApprovalsComponent } from './approvals.component';

export const APPROVALS_ROUTES: Routes = [
  { path: '', component: ApprovalsComponent },
  { path: ':id', component: ApprovalsComponent },
];
