import { Routes } from '@angular/router';
import { ExecutionsComponent } from './executions.component';

export const EXECUTIONS_ROUTES: Routes = [
  { path: '', component: ExecutionsComponent },
  { path: ':id', component: ExecutionsComponent },
];
