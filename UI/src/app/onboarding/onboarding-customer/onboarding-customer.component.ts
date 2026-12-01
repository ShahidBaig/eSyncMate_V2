import { Component, OnInit, ViewChild } from '@angular/core';
import { CommonModule, DatePipe } from '@angular/common';
import { ActivatedRoute, Router } from '@angular/router';
import { MatCardModule } from '@angular/material/card';
import { MatIconModule } from '@angular/material/icon';
import { MatButtonModule } from '@angular/material/button';
import { MatTableDataSource, MatTableModule } from '@angular/material/table';
import { MatPaginator, MatPaginatorModule } from '@angular/material/paginator';
import { MatTooltipModule } from '@angular/material/tooltip';
import { MatProgressBarModule } from '@angular/material/progress-bar';
import { MatProgressSpinnerModule } from '@angular/material/progress-spinner';
import { MatCheckboxModule } from '@angular/material/checkbox';
import { MatExpansionModule } from '@angular/material/expansion';
import { MatFormFieldModule } from '@angular/material/form-field';
import { MatInputModule } from '@angular/material/input';
import { MatSelectModule } from '@angular/material/select';
import { FormsModule } from '@angular/forms';
import { TranslateModule } from '@ngx-translate/core';
import { NgToastService } from 'ng-angular-popup';
import { OnboardingService } from '../../services/onboarding.service';
import { MatDialog, MatDialogModule } from '@angular/material/dialog';
import { OnboardingHelpDialogComponent } from '../onboarding-help-dialog/onboarding-help-dialog.component';

/**
 * Task 00011 [P5-03]: one customer under onboarding - what onboarding owns (objects with their rows), connection checks,
 * a test run per route, activate / deactivate per flow (Flows code; activation needs a passed check unless forced),
 * re-apply (plan first, then apply) and the run history. Developer only.
 */
@Component({
  selector: 'app-onboarding-customer',
  templateUrl: './onboarding-customer.component.html',
  styleUrls: ['./onboarding-customer.component.scss'],
  standalone: true,
  imports: [CommonModule, DatePipe, FormsModule, MatCardModule, MatIconModule, MatButtonModule, MatTableModule, MatTooltipModule,
            MatProgressBarModule, MatProgressSpinnerModule, MatCheckboxModule, MatExpansionModule, MatDialogModule, MatFormFieldModule, MatInputModule, MatSelectModule, MatPaginatorModule, TranslateModule],
})
export class OnboardingCustomerComponent implements OnInit {
  erp = '';
  header: any = null;
  objects: any[] = [];
  runs: any[] = [];
  flows: { key: string; id: number; name: string; status: string; routes: any[]; activeRoutes: number }[] = [];
  routes: any[] = [];
  objectsDS = new MatTableDataSource<any>([]);
  runsDS = new MatTableDataSource<any>([]);
  @ViewChild('objPager') set objPager(p: MatPaginator) { if (p) this.objectsDS.paginator = p; }
  @ViewChild('runPager') set runPager(p: MatPaginator) { if (p) this.runsDS.paginator = p; }

  loading = false;
  busy = '';                     // what is running now (check / test run / activate ...)
  checks: any[] | null = null;
  lastCheckPassed = false;
  reapplyPlan: any = null;
  forceOffer: { flowKey: string | null; routeKey?: string; message: string } | null = null;   // activation refused for a failed check

  // Task 00011 [P7]: change keys / values = a re-apply with the values typed here (blank secret = keep the stored one)
  fields: any[] = [];
  valuesOpen = false;
  values: { [key: string]: string } = {};
  shown: { [key: string]: boolean } = {};
  restoreChanged = false;

  readonly objectColumns = ['objectType', 'name', 'status', 'origin', 'version', 'row'];

  // objects: icon / label per type and a filter by type; history: icon / label per action (lookups, not template functions)
  readonly typeIcon: { [type: string]: string } = { Customer: 'person', PartnerGroup: 'groups', Connector: 'cable', Route: 'alt_route',
    Flow: 'account_tree', FlowDetail: 'subdirectory_arrow_right', ShipNode: 'warehouse', Setting: 'tune' };
  readonly typeLabel: { [type: string]: string } = { PartnerGroup: 'Partner group', FlowDetail: 'Flow row', ShipNode: 'Ship node' };
  readonly actionIcon: { [action: string]: string } = { Plan: 'fact_check', Apply: 'add_task', ReApply: 'sync', Adopt: 'how_to_reg',
    Check: 'network_check', TestRun: 'play_circle', Activate: 'play_arrow', Deactivate: 'stop' };
  readonly actionLabel: { [action: string]: string } = { ReApply: 'Re-apply' };
  private readonly typeOrder = ['Customer', 'PartnerGroup', 'Connector', 'Route', 'Flow', 'FlowDetail', 'ShipNode', 'Setting'];
  typeFilter = '';
  typeCounts: { type: string; count: number }[] = [];
  readonly runColumns = ['startedDate', 'action', 'result', 'summary'];

  constructor(private onboarding: OnboardingService, private toast: NgToastService, private route: ActivatedRoute, private router: Router, private dialog: MatDialog) {}

  ngOnInit(): void {
    this.erp = this.route.snapshot.paramMap.get('erp') || '';
    this.load();
  }

  load(): void {
    this.loading = true;
    this.onboarding.customer(this.erp).subscribe({
      next: (res) => {
        this.loading = false;
        const data: any = res?.data || {};
        this.header = data.customer || data.Customer || null;
        this.objects = data.objects || data.Objects || [];
        this.runs = data.runs || data.Runs || [];
        this.objectsDS.data = this.objects;
        this.objectsDS.filterPredicate = (o: any, type: string) => !type || o.ObjectType === type;
        const counts = new Map<string, number>();
        this.objects.forEach(o => counts.set(o.ObjectType, (counts.get(o.ObjectType) || 0) + 1));
        this.typeCounts = [...counts.entries()].map(([type, count]) => ({ type, count }))
          .sort((a, b) => this.rank(a.type) - this.rank(b.type));
        if (this.typeFilter && !counts.has(this.typeFilter)) this.typeFilter = '';
        this.objectsDS.filter = this.typeFilter;
        this.runsDS.data = this.runs;
        if (!this.header) { this.error(null, `${this.erp} is not under onboarding.`); return; }
        this.lastCheckPassed = (this.runs.find(r => r.Action === 'Check' && r.Result !== 'Running')?.Result) === 'Success';
        this.build();
        if (this.fields.length === 0) this.loadFields();
      },
      error: (err) => { this.loading = false; this.error(err, 'The customer could not be loaded.'); },
    });
  }

  private loadFields(): void {
    this.onboarding.templates().subscribe({
      next: (res) => { this.fields = ((res?.data || []).find((t: any) => t.key === this.header?.TemplateKey)?.fields) || []; },
      error: () => (this.fields = []),
    });
  }

  // the panel: secrets empty (blank keeps them), other values as stored
  openValues(): void {
    let stored: { [key: string]: string } = {};
    try { stored = JSON.parse(this.header?.FieldValues || '{}'); } catch { stored = {}; }
    this.values = {};
    this.fields.forEach(f => (this.values[f.key] = f.type === 'secret' ? '' : (stored[f.key] ?? f.default ?? '')));
    this.shown = {};
    this.reapplyPlan = null;
    this.valuesOpen = true;
  }

  closeValues(): void {
    this.valuesOpen = false;
    this.values = {};
    this.shown = {};
  }

  // flows with their routes (registry objects: Flow, FlowDetail -> Route)
  private build(): void {
    const routesById = new Map<number, any>();
    this.routes = this.objects.filter(o => o.ObjectType === 'Route');
    this.routes.forEach(r => routesById.set(r.ObjectId, r));

    this.flows = this.objects.filter(o => o.ObjectType === 'Flow').map(f => ({
      key: f.ItemKey, id: f.ObjectId, name: f.Name, status: f.Status,
      routes: this.objects.filter(d => d.ObjectType === 'FlowDetail' && d.DetailFlowId === f.ObjectId).map(d => routesById.get(d.DetailRouteId)).filter(r => !!r),
    })).map(f => ({ ...f, activeRoutes: f.routes.filter((r: any) => r.Status === 'Active').length }));
  }

  // ---------------------------------------------------------------- checks

  check(): void {
    this.busy = 'check';
    this.checks = null;
    this.onboarding.check(this.erp).subscribe({
      next: (res) => {
        this.busy = '';
        this.checks = res?.data || [];
        this.lastCheckPassed = res?.code === 200;
        (res?.code === 200 ? this.ok(res.message) : this.warn(res?.message));
        this.load();
      },
      error: (err) => { this.busy = ''; this.error(err, 'The checks could not run.'); },
    });
  }

  // ---------------------------------------------------------------- test run

  testRun(route: any): void {
    this.busy = 'test:' + route.ItemKey;
    this.onboarding.testRun(this.erp, route.ItemKey).subscribe({
      next: (res) => { this.busy = ''; res?.code === 200 ? this.ok(res.message) : this.warn(res?.message); this.load(); },
      error: (err) => { this.busy = ''; this.error(err, 'The test run could not be started.'); },
    });
  }

  // ---------------------------------------------------------------- flows

  // the API refuses activation without a passed check; the page then offers a forced activation (the developer's choice, logged)
  setFlow(flowKey: string | null, active: boolean, force = false): void {
    this.forceOffer = null;
    this.busy = (active ? 'activate:' : 'deactivate:') + (flowKey || 'all');
    const call = active ? this.onboarding.activate(this.erp, flowKey, force) : this.onboarding.deactivate(this.erp, flowKey);
    call.subscribe({
      next: (res) => {
        this.busy = '';
        if (res?.code === 200) this.ok(res.message);
        else if (active && !force && /check/i.test(res?.message || '')) this.forceOffer = { flowKey, message: res.message };
        else this.warn(res?.message);
        this.load();
      },
      error: (err) => { this.busy = ''; this.error(err, 'The flows could not be changed.'); },
    });
  }

  // one route of a flow (the other routes keep their status); same check rule and force offer as for flows
  setRoute(routeKey: string, active: boolean, force = false): void {
    this.forceOffer = null;
    this.busy = (active ? 'activate:' : 'deactivate:') + routeKey;
    const call = active ? this.onboarding.activateRoute(this.erp, routeKey, force) : this.onboarding.deactivateRoute(this.erp, routeKey);
    call.subscribe({
      next: (res) => {
        this.busy = '';
        if (res?.code === 200) this.ok(res.message);
        else if (active && !force && /check/i.test(res?.message || '')) this.forceOffer = { flowKey: null, routeKey, message: res.message };
        else this.warn(res?.message);
        this.load();
      },
      error: (err) => { this.busy = ''; this.error(err, 'The route could not be changed.'); },
    });
  }

  forceActivate(): void {
    if (!this.forceOffer) return;
    if (this.forceOffer.routeKey) this.setRoute(this.forceOffer.routeKey, true, true);
    else this.setFlow(this.forceOffer.flowKey, true, true);
  }

  // ---------------------------------------------------------------- re-apply (plan first)

  private reapplyRequest() {
    return {
      templateKey: this.header?.TemplateKey, erpCustomerId: this.erp, marketplaceLabel: this.header?.MarketplaceLabel || '',
      values: this.givenValues(), warehouses: [], optionalRoutes: [],   // the API keeps the customer's own warehouses and optional routes
      restoreChangedOutside: this.restoreChanged,
    };
  }

  planReapply(): void {
    this.busy = 'plan';
    this.reapplyPlan = null;
    this.onboarding.plan(this.reapplyRequest() as any).subscribe({
      next: (res) => { this.busy = ''; this.reapplyPlan = res?.data; },
      error: (err) => { this.busy = ''; this.error(err, 'The re-apply plan could not be made.'); },
    });
  }

  applyReapply(): void {
    if (!this.reapplyPlan?.canApply) return;
    this.busy = 'reapply';
    this.onboarding.reapply(this.reapplyRequest() as any).subscribe({
      next: (res) => { this.busy = ''; this.reapplyPlan = null; this.closeValues(); res?.code === 200 ? this.ok(res.message) : this.warn(res?.message); this.load(); },
      error: (err) => { this.busy = ''; this.error(err, 'The re-apply failed.'); },
    });
  }

  // only a Create / Update changes anything; changed-outside fields on a No change row are just shown
  // only what was typed in the panel; a blank secret is not sent (the stored one stays)
  private givenValues(): { [key: string]: string } {
    if (!this.valuesOpen) return {};
    const given: { [key: string]: string } = {};
    Object.keys(this.values).forEach(k => { if ((this.values[k] || '').trim()) given[k] = this.values[k].trim(); });
    return given;
  }

  get reapplyHasWork(): boolean {
    return (this.reapplyPlan?.items || []).some((i: any) => i.action === 'Create' || i.action === 'Update');
  }

  get reapplyChanges(): any[] {
    return (this.reapplyPlan?.items || []).filter((i: any) => i.action !== 'No change' || (i.changedOutside || []).length > 0);
  }

  // ---------------------------------------------------------------- helpers

  scheduleText(r: any): string {
    if (r.FrequencyType === 'Minutely') return `every ${r.RepeatCount} min`;
    if (r.FrequencyType === 'Hourly') return `every ${r.RepeatCount} h`;
    if (r.FrequencyType === 'Daily') return `daily at ${r.ExecutionTime}`;
    return `${r.FrequencyType || ''} ${r.ExecutionTime || ''}`.trim();
  }

  setTypeFilter(type: string): void {
    this.typeFilter = type;
    this.objectsDS.filter = type;
    this.objectsDS.paginator?.firstPage();
  }

  private rank(type: string): number {
    const i = this.typeOrder.indexOf(type);
    return i < 0 ? this.typeOrder.length : i;
  }

  trackByType = (_: number, c: { type: string }) => c.type;

  isBusy(what: string): boolean {
    return this.busy === what;
  }

  openHelp(): void {
    this.dialog.open(OnboardingHelpDialogComponent, { width: '90%', maxWidth: '1200px', maxHeight: '90vh' });
  }

  back(): void {
    this.router.navigate(['edi/onboarding']);
  }

  trackByKey = (_: number, item: any) => item?.ItemKey ?? item?.key ?? item?.Id ?? item?.itemKey ?? _;

  private ok(message: string): void {
    this.toast.success({ detail: 'SUCCESS', summary: message, duration: 5000, position: 'topRight' });
  }

  private warn(message: string): void {
    this.toast.warning({ detail: 'NOTE', summary: message || 'Not done.', duration: 8000, position: 'topRight' });
  }

  private error(err: any, fallback: string): void {
    const message = err?.status === 403 ? 'Onboarding is for developers only.' : err?.error?.message || fallback;
    this.toast.error({ detail: 'ERROR', summary: message, duration: 6000, position: 'topRight' });
  }
}
