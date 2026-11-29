import { Routes } from '@angular/router';
import { AgentsComponent } from './agents.component';

export const AGENTS_ROUTES: Routes = [
  { path: '', component: AgentsComponent },
  { path: ':id', component: AgentsComponent },
];
