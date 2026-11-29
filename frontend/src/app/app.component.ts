import { Component, inject, signal } from '@angular/core';
import { Router, RouterLink, RouterOutlet } from '@angular/router';
import { MatButtonModule } from '@angular/material/button';
import { MatSidenavModule } from '@angular/material/sidenav';
import { MatToolbarModule } from '@angular/material/toolbar';
import { MatBadgeModule } from '@angular/material/badge';
import { AuthService } from './core/auth/auth.service';
import { TranslateService } from './core/i18n/translate.service';
import { ThemeService } from './core/theme/theme.service';
import { SignalRService } from './core/signalr/signalr.service';
import { ApprovalsService } from './features/approvals/approvals.service';
import { TranslatePipe } from './core/i18n/translate.pipe';
import { Subscription } from 'rxjs';

/**
 * App shell: toolbar + side nav (only when authenticated), language/theme
 * switches, live pending-approval badge (REST count + SignalR refresh).
 */
@Component({
  selector: 'app-root',
  standalone: true,
  imports: [RouterOutlet, RouterLink, MatButtonModule, MatSidenavModule, MatToolbarModule, MatBadgeModule, TranslatePipe],
  template: `
    @if (auth.isAuthenticated()) {
      <mat-toolbar color="primary">
        <span>{{ 'app.title' | t }}</span>
        <span class="spacer"></span>
        <button mat-button [routerLink]="['/approvals']">
          {{ 'nav.approvals' | t }}
          @if (pendingApprovals() > 0) { <span class="badge">{{ pendingApprovals() }}</span> }
        </button>
        <button mat-button (click)="switchLang()">{{ otherLangLabel() }}</button>
        <button mat-button (click)="theme.toggle()">{{ theme.theme() === 'dark' ? ('common.light' | t) : ('common.dark' | t) }}</button>
        <button mat-button (click)="logout()">{{ 'nav.logout' | t }}</button>
      </mat-toolbar>
      <mat-sidenav-container class="shell">
        <mat-sidenav mode="side" opened>
          <nav>
            <a mat-button routerLink="/dashboard">{{ 'nav.dashboard' | t }}</a>
            <a mat-button routerLink="/organizations">{{ 'nav.organizations' | t }}</a>
            <a mat-button routerLink="/agents">{{ 'nav.agents' | t }}</a>
            <a mat-button routerLink="/workflows">{{ 'nav.workflows' | t }}</a>
            <a mat-button routerLink="/executions">{{ 'nav.executions' | t }}</a>
            <a mat-button routerLink="/knowledge">{{ 'nav.knowledge' | t }}</a>
            <a mat-button routerLink="/knowledge/ask">{{ 'knowledge.ask' | t }}</a>
            <a mat-button routerLink="/approvals">{{ 'nav.approvals' | t }}</a>
            <a mat-button routerLink="/tasks">{{ 'nav.tasks' | t }}</a>
            <a mat-button routerLink="/monitoring">{{ 'nav.monitoring' | t }}</a>
            <a mat-button routerLink="/settings">{{ 'nav.settings' | t }}</a>
          </nav>
        </mat-sidenav>
        <mat-sidenav-content>
          <main><router-outlet /></main>
        </mat-sidenav-content>
      </mat-sidenav-container>
    } @else {
      <router-outlet />
    }
  `,
  styles: [`.spacer{flex:1}.shell{height:calc(100vh - 64px)}mat-sidenav{width:220px;padding:12px}nav{display:flex;flex-direction:column;gap:4px}nav a{justify-content:flex-start;text-align:start}main{padding:16px;max-width:1100px;margin:0 auto}.badge{display:inline-block;min-width:20px;padding:0 6px;border-radius:10px;background:#c62828;color:#fff;font-size:12px;line-height:20px;text-align:center;margin-inline-start:4px}`],
})
export class AppComponent {
  readonly auth = inject(AuthService);
  readonly i18n = inject(TranslateService);
  readonly theme = inject(ThemeService);
  private readonly signalr = inject(SignalRService);
  private readonly approvals = inject(ApprovalsService);
  private readonly router = inject(Router);

  readonly pendingApprovals = signal(0);
  private subs: Subscription[] = [];

  constructor() {
    if (this.auth.isAuthenticated()) {
      void this.signalr.start();
      this.refreshBadge();
      this.subs.push(
        this.signalr.approvalRequested$.subscribe(() => this.refreshBadge()),
        this.signalr.approvalDecided$.subscribe(() => this.refreshBadge()),
        this.signalr.approvalExpired$.subscribe(() => this.refreshBadge()),
      );
    }
  }

  otherLangLabel(): string {
    return this.i18n.currentLang === 'ar' ? 'English' : 'العربية';
  }

  switchLang(): void {
    void this.i18n.setLang(this.i18n.currentLang === 'ar' ? 'en' : 'ar');
  }

  logout(): void {
    void this.signalr.stop();
    this.auth.logout();
  }

  private refreshBadge(): void {
    const orgId = this.auth.organizationId();
    if (!orgId) return;
    this.approvals.list(orgId, { page: 1, pageSize: 1, filter: 'status:pending' }).subscribe({
      next: (p) => this.pendingApprovals.set(p.totalItems),
      error: () => undefined,
    });
  }
}
