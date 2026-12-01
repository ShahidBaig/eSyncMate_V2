import { Component, OnInit, ViewChild } from '@angular/core';
import { CommonModule, DatePipe } from '@angular/common';
import { MatCardModule } from '@angular/material/card';
import { MatIconModule } from '@angular/material/icon';
import { MatButtonModule } from '@angular/material/button';
import { MatTableDataSource, MatTableModule } from '@angular/material/table';
import { MatPaginator, MatPaginatorModule } from '@angular/material/paginator';
import { MatTooltipModule } from '@angular/material/tooltip';
import { MatProgressBarModule } from '@angular/material/progress-bar';
import { TranslateModule } from '@ngx-translate/core';
import { NgToastService } from 'ng-angular-popup';
import { Router } from '@angular/router';
import { OnboardingService } from '../services/onboarding.service';
import { MatDialog, MatDialogModule } from '@angular/material/dialog';
import { OnboardingHelpDialogComponent } from './onboarding-help-dialog/onboarding-help-dialog.component';

/**
 * Task 00011 [P5-01]: Setup > Onboarding - the customers under onboarding (provisioned and adopted) and the marketplace
 * templates. Developer only (DeveloperGuard; the API refuses everyone else).
 */
@Component({
  selector: 'app-onboarding',
  templateUrl: './onboarding.component.html',
  styleUrls: ['./onboarding.component.scss'],
  standalone: true,
  imports: [CommonModule, DatePipe, MatCardModule, MatIconModule, MatButtonModule, MatTableModule, MatTooltipModule, MatProgressBarModule, MatDialogModule, MatPaginatorModule, TranslateModule],
})
export class OnboardingComponent implements OnInit {
  customers: any[] = [];
  customersDS = new MatTableDataSource<any>([]);
  @ViewChild('custPager') set custPager(p: MatPaginator) { if (p) this.customersDS.paginator = p; }
  templates: any[] = [];
  isLoading = false;
  readonly columns = ['erpCustomerId', 'template', 'mode', 'flows', 'objects', 'lastAction', 'lastRunDate', 'open'];

  constructor(private onboarding: OnboardingService, private toast: NgToastService, private router: Router, private dialog: MatDialog) {}

  ngOnInit(): void {
    this.load();
  }

  load(): void {
    this.isLoading = true;

    this.onboarding.templates().subscribe({
      next: (res) => { this.templates = res?.data || []; this.markUpdates(); },
      error: (err) => this.showError(err, 'templates'),
    });

    this.onboarding.customers().subscribe({
      next: (res) => {
        this.customers = res?.data || [];
        this.markUpdates();
        this.customersDS.data = this.customers;
        this.isLoading = false;
      },
      error: (err) => {
        this.isLoading = false;
        this.showError(err, 'customers');
      },
    });
  }

  newCustomer(template?: any): void {
    this.router.navigate(['edi/onboarding/new'], { queryParams: template ? { template: template.key } : {} });
  }

  // a customer on an older template version than the current one: show "x.y.z available" (re-apply from its page)
  private markUpdates(): void {
    const latest = new Map<string, string>(this.templates.map((t: any) => [t.key, t.version]));
    const newer = (a: string, b: string) => {
      const x = (a || '').split('.').map(Number), y = (b || '').split('.').map(Number);
      for (let i = 0; i < 3; i++) { if ((x[i] || 0) !== (y[i] || 0)) return (x[i] || 0) > (y[i] || 0); }
      return false;
    };
    this.customers.forEach(c => {
      const v = latest.get(c.TemplateKey);
      c.UpdateTo = v && newer(v, c.TemplateVersion) ? v : null;
    });
  }

  adoptCustomer(): void {
    this.router.navigate(['edi/onboarding/adopt']);
  }

  openHelp(): void {
    this.dialog.open(OnboardingHelpDialogComponent, { width: '90%', maxWidth: '1200px', maxHeight: '90vh' });
  }

  openCustomer(row: any): void {
    this.router.navigate(['edi/onboarding/customer', row.ERPCustomerID]);
  }

  trackByKey = (_: number, t: any) => t?.key;

  private showError(err: any, what: string): void {
    const message = err?.status === 403 ? 'Onboarding is for developers only.' : err?.error?.message || err?.message || `The ${what} could not be loaded.`;
    this.toast.error({ detail: 'ERROR', summary: message, duration: 5000, position: 'topRight' });
  }
}
