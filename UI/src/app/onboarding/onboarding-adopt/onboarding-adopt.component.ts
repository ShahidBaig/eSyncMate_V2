import { Component, ElementRef, OnInit, ViewChild } from '@angular/core';
import { CommonModule } from '@angular/common';
import { ActivatedRoute, Router } from '@angular/router';
import { FormsModule } from '@angular/forms';
import { MatCardModule } from '@angular/material/card';
import { MatIconModule } from '@angular/material/icon';
import { MatButtonModule } from '@angular/material/button';
import { MatTableDataSource, MatTableModule } from '@angular/material/table';
import { MatPaginator, MatPaginatorModule } from '@angular/material/paginator';
import { MatTooltipModule } from '@angular/material/tooltip';
import { MatProgressBarModule } from '@angular/material/progress-bar';
import { MatCheckboxModule } from '@angular/material/checkbox';
import { MatSelectModule } from '@angular/material/select';
import { MatInputModule } from '@angular/material/input';
import { MatFormFieldModule } from '@angular/material/form-field';
import { MatDialog, MatDialogModule } from '@angular/material/dialog';
import { TranslateModule } from '@ngx-translate/core';
import { NgToastService } from 'ng-angular-popup';
import { OnboardingService, OnboardingRequest } from '../../services/onboarding.service';
import { OnboardingHelpDialogComponent } from '../onboarding-help-dialog/onboarding-help-dialog.component';

/**
 * Task 00011 [P5-04]: take an EXISTING customer under onboarding. Pick the customer (template and label suggested), make the
 * adopt plan (Matched = recorded unchanged, Create = missing, made In-Active, Conflict = unclear, Extra = rows the template
 * does not have, left alone), then Adopt. Nothing that exists is changed and nothing is activated. Developer only.
 */
@Component({
  selector: 'app-onboarding-adopt',
  templateUrl: './onboarding-adopt.component.html',
  styleUrls: ['./onboarding-adopt.component.scss'],
  standalone: true,
  imports: [CommonModule, FormsModule, MatCardModule, MatIconModule, MatButtonModule, MatTableModule, MatTooltipModule, MatProgressBarModule,
            MatCheckboxModule, MatSelectModule, MatInputModule, MatFormFieldModule, MatDialogModule, MatPaginatorModule, TranslateModule],
})
export class OnboardingAdoptComponent implements OnInit {
  candidates: any[] = [];
  templates: any[] = [];
  selected: any = null;
  templateKey = '';
  label = '';

  loading = false;
  busy = '';
  plan: any = null;
  counts: { action: string; count: number }[] = [];
  reviewed = false;

  // pages of 10 (as the other screens); the plan table only exists once a plan is made
  candidatesDS = new MatTableDataSource<any>([]);
  planDS = new MatTableDataSource<any>([]);
  @ViewChild('candPager') set candPager(p: MatPaginator) { if (p) this.candidatesDS.paginator = p; }
  @ViewChild('planPager') set planPager(p: MatPaginator) { if (p) this.planDS.paginator = p; }

  readonly candidateColumns = ['erp', 'marketplace', 'routes', 'flows', 'template', 'open'];
  @ViewChild('formCard', { read: ElementRef }) formCard?: ElementRef;
  readonly planColumns = ['action', 'objectType', 'name', 'existingId', 'reason'];
  private readonly actionOrder = ['Conflict', 'Create', 'Matched'];

  constructor(private onboarding: OnboardingService, private toast: NgToastService, private route: ActivatedRoute,
              private router: Router, private dialog: MatDialog) {}

  ngOnInit(): void {
    this.loading = true;
    this.onboarding.templates().subscribe({ next: (res) => (this.templates = res?.data || []), error: (err) => this.error(err, 'The templates could not be loaded.') });
    this.onboarding.adoptCandidates().subscribe({
      next: (res) => {
        this.loading = false;
        this.candidates = res?.data || [];
        this.candidatesDS.data = this.candidates;
        const erp = this.route.snapshot.queryParamMap.get('erp');
        const preset = erp ? this.candidates.find(c => c.ERPCustomerID === erp) : null;
        if (preset) this.select(preset);
      },
      error: (err) => { this.loading = false; this.error(err, 'The customers could not be loaded.'); },
    });
  }

  select(candidate: any): void {
    this.selected = candidate;
    this.templateKey = candidate.TemplateKey || '';
    this.label = candidate.Label || candidate.ERPCustomerID;
    this.closePlan();
    // the form is below the list: bring it into view
    setTimeout(() => this.formCard?.nativeElement?.scrollIntoView({ behavior: 'smooth', block: 'start' }), 50);
  }

  private request(): OnboardingRequest {
    return { templateKey: this.templateKey, erpCustomerId: this.selected?.ERPCustomerID, marketplaceLabel: this.label.trim(), values: {}, warehouses: [], optionalRoutes: [] };
  }

  makePlan(): void {
    if (!this.selected || !this.templateKey || !this.label.trim()) return;
    this.busy = 'plan';
    this.plan = null;
    this.reviewed = false;
    this.onboarding.plan(this.request(), true).subscribe({
      next: (res) => {
        this.busy = '';
        this.plan = res?.data || null;
        const items: any[] = this.plan?.items || [];
        items.sort((a, b) => this.rank(a.action) - this.rank(b.action));
        this.planDS.data = items;
        this.counts = this.actionOrder.map(action => ({ action, count: items.filter(i => i.action === action).length })).filter(c => c.count > 0);
      },
      error: (err) => { this.busy = ''; this.error(err, 'The adopt plan could not be made.'); },
    });
  }

  // a plan only reads (one "Plan" line in the History); closing it changes nothing
  closePlan(): void {
    this.plan = null;
    this.reviewed = false;
    this.counts = [];
    this.planDS.data = [];
  }

  adopt(): void {
    if (!this.plan?.canApply || !this.reviewed) return;
    this.busy = 'adopt';
    this.onboarding.adopt(this.request()).subscribe({
      next: (res) => {
        this.busy = '';
        if (res?.code === 200) {
          this.toast.success({ detail: 'SUCCESS', summary: res.message, duration: 6000, position: 'topRight' });
          this.router.navigate(['edi/onboarding/customer', this.selected.ERPCustomerID]);
        } else {
          this.toast.warning({ detail: 'NOTE', summary: res?.message || 'Not adopted.', duration: 8000, position: 'topRight' });
        }
      },
      error: (err) => { this.busy = ''; this.error(err, 'The adoption failed.'); },
    });
  }

  private rank(action: string): number {
    const i = this.actionOrder.indexOf(action);
    return i < 0 ? this.actionOrder.length : i;
  }

  openHelp(): void {
    this.dialog.open(OnboardingHelpDialogComponent, { width: '90%', maxWidth: '1200px', maxHeight: '90vh' });
  }

  back(): void {
    this.router.navigate(['edi/onboarding']);
  }

  trackByErp = (_: number, c: any) => c?.ERPCustomerID ?? _;

  private error(err: any, fallback: string): void {
    const message = err?.status === 403 ? 'Onboarding is for developers only.' : err?.error?.message || fallback;
    this.toast.error({ detail: 'ERROR', summary: message, duration: 6000, position: 'topRight' });
  }
}
