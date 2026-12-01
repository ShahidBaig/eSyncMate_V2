import { Component, OnDestroy, OnInit, ViewChild } from '@angular/core';
import { CommonModule } from '@angular/common';
import { ActivatedRoute, Router } from '@angular/router';
import { FormBuilder, FormControl, FormGroup, ReactiveFormsModule, FormsModule, ValidatorFn, Validators } from '@angular/forms';
import { MatStepper, MatStepperModule } from '@angular/material/stepper';
import { StepperSelectionEvent } from '@angular/cdk/stepper';
import { MatCardModule } from '@angular/material/card';
import { MatIconModule } from '@angular/material/icon';
import { MatButtonModule } from '@angular/material/button';
import { MatInputModule } from '@angular/material/input';
import { MatFormFieldModule } from '@angular/material/form-field';
import { MatSelectModule } from '@angular/material/select';
import { MatCheckboxModule } from '@angular/material/checkbox';
import { MatTooltipModule } from '@angular/material/tooltip';
import { MatProgressBarModule } from '@angular/material/progress-bar';
import { MatTableDataSource, MatTableModule } from '@angular/material/table';
import { MatPaginator, MatPaginatorModule } from '@angular/material/paginator';
import { TranslateModule } from '@ngx-translate/core';
import { NgToastService } from 'ng-angular-popup';
import { OnboardingRequest, OnboardingService } from '../../services/onboarding.service';

/**
 * Task 00011 [P5-02]: new customer from a marketplace template, in 7 steps:
 * marketplace, customer, credentials (the template's fields), warehouses, modules, review (= the plan; conflicts and errors
 * block), create (= apply: everything In-Active). Secrets live only in this form: never stored in the browser, cleared after
 * the create and when the page closes; the plan the API returns has them masked.
 */
@Component({
  selector: 'app-onboarding-wizard',
  templateUrl: './onboarding-wizard.component.html',
  styleUrls: ['./onboarding-wizard.component.scss'],
  standalone: true,
  imports: [CommonModule, ReactiveFormsModule, FormsModule, MatStepperModule, MatCardModule, MatIconModule, MatButtonModule, MatInputModule,
            MatFormFieldModule, MatSelectModule, MatCheckboxModule, MatTooltipModule, MatProgressBarModule, MatTableModule, MatPaginatorModule, TranslateModule],
})
export class OnboardingWizardComponent implements OnInit, OnDestroy {
  @ViewChild('stepper') stepper!: MatStepper;

  static readonly ReviewStep = 5;
  static readonly CreateStep = 6;

  templates: any[] = [];
  template: any = null;
  loadingTemplates = false;

  customerForm: FormGroup = this.fb.group({
    erpCustomerId: ['', [Validators.required, Validators.pattern(/^[A-Z][A-Z0-9]{2,19}$/)]],
    marketplaceLabel: ['', [Validators.required, Validators.maxLength(60)]],
    customerName: [''],
    marketplaceText: [''],
  });

  valuesForm: FormGroup = this.fb.group({});
  shown: { [key: string]: boolean } = {};

  warehouses: { whsid: string; target: string }[] = [];
  optionalRoutes = new Set<string>();
  modules: { name: string; routes: any[] }[] = [];

  plan: any = null;
  planning = false;
  creating = false;
  result: any = null;
  readonly planColumns = ['objectType', 'name', 'action', 'reason'];

  constructor(private fb: FormBuilder, private onboarding: OnboardingService, private toast: NgToastService,
              private route: ActivatedRoute, private router: Router) {}

  ngOnInit(): void {
    this.loadingTemplates = true;
    this.onboarding.templates().subscribe({
      next: (res) => {
        this.loadingTemplates = false;
        this.templates = res?.data || [];
        const wanted = this.route.snapshot.queryParamMap.get('template');
        const preset = this.templates.find(t => t.key === wanted);
        if (preset) this.selectTemplate(preset);   // straight to step 2
      },
      error: (err) => { this.loadingTemplates = false; this.error(err, 'The templates could not be loaded.'); },
    });
  }

  ngOnDestroy(): void {
    this.clearSecrets();
  }

  // ---------------------------------------------------------------- step 1: marketplace

  selectTemplate(template: any, next = true): void {
    this.template = template;
    this.plan = null;
    this.result = null;
    this.shown = {};
    this.optionalRoutes.clear();

    const controls: { [key: string]: FormControl } = {};
    for (const field of template.fields || []) {
      const validators: ValidatorFn[] = [];
      if (field.required && field.type !== 'bool') validators.push(Validators.required);
      if (field.pattern) validators.push(Validators.pattern(field.pattern));
      if (field.type === 'url') validators.push(Validators.pattern(/^https?:\/\/\S+$/i));
      if (field.type === 'number') validators.push(Validators.pattern(/^-?\d+(\.\d+)?$/));
      const initial = field.type === 'bool' ? field.default === 'true' : (field.type === 'secret' ? '' : field.default ?? '');
      controls[field.key] = new FormControl(initial, validators);
    }
    this.valuesForm = this.fb.group(controls);

    this.warehouses = template.warehouses ? [{ whsid: '', target: '' }] : [];

    const byModule = new Map<string, any[]>();
    for (const route of template.routes || []) {
      if (!byModule.has(route.module)) byModule.set(route.module, []);
      byModule.get(route.module)!.push(route);
    }
    this.modules = Array.from(byModule.entries()).map(([name, routes]) => ({ name, routes }));

    if (next) setTimeout(() => this.stepper?.next());
  }

  // ---------------------------------------------------------------- step 2: customer

  upperCaseId(): void {
    const control = this.customerForm.controls['erpCustomerId'];
    const value = (control.value || '').toUpperCase().replace(/\s/g, '');
    if (value !== control.value) control.setValue(value);
  }

  // ---------------------------------------------------------------- step 3: credentials

  toggleShown(key: string): void {
    this.shown[key] = !this.shown[key];
  }

  // ---------------------------------------------------------------- step 4: warehouses

  addWarehouse(): void {
    this.warehouses.push({ whsid: '', target: '' });
  }

  removeWarehouse(index: number): void {
    this.warehouses.splice(index, 1);
  }

  get warehousesValid(): boolean {
    if (!this.template?.warehouses) return true;
    const filled = this.warehouses.filter(w => w.whsid.trim() && w.target.trim());
    const ids = filled.map(w => w.whsid.trim().toUpperCase());
    return filled.length >= (this.template.warehouses.min || 0) && filled.length === this.warehouses.length && new Set(ids).size === ids.length;
  }

  // ---------------------------------------------------------------- step 5: modules

  toggleOptional(routeId: string, on: boolean): void {
    on ? this.optionalRoutes.add(routeId) : this.optionalRoutes.delete(routeId);
    this.plan = null;
  }

  private static readonly ModuleNames: { [key: string]: string } = {
    inventory: 'Inventory', orders: 'Orders', asn: 'ASN', cancellations: 'Cancellations', prices: 'Prices', products: 'Products'
  };

  moduleName(name: string): string {
    return OnboardingWizardComponent.ModuleNames[name] || (name ? name.charAt(0).toUpperCase() + name.slice(1) : '');
  }

  routeName(route: any): string {
    return (route.name || '').replace(/\{\{\s*marketplaceLabel\s*\}\}/g, this.customerForm.value.marketplaceLabel || '...');
  }

  schedule(route: any): string {
    const s = route.schedule || {};
    if (s.frequency === 'Minutely') return `every ${s.repeat} min`;
    if (s.frequency === 'Hourly') return `every ${s.repeat} h`;
    if (s.frequency === 'Daily') return `daily at ${(s.executionTime || '').includes('{{') ? this.valuesForm.value.erpFullFeedTime || '?' : s.executionTime || '?'}`;
    return `${s.frequency || ''} ${s.executionTime || ''} ${s.weekDays || ''}`.trim();
  }

  // ---------------------------------------------------------------- step 6: review (plan) and 7: create (apply)

  onStepChange(event: StepperSelectionEvent): void {
    if (event.selectedIndex === OnboardingWizardComponent.ReviewStep && !this.result) this.runPlan();
  }

  request(): OnboardingRequest {
    const values: { [key: string]: string } = {};
    for (const field of this.template?.fields || []) {
      const value = this.valuesForm.value[field.key];
      values[field.key] = field.type === 'bool' ? (value ? 'true' : 'false') : (value ?? '').toString().trim();
    }

    return {
      templateKey: this.template?.key,
      erpCustomerId: this.customerForm.value.erpCustomerId,
      marketplaceLabel: (this.customerForm.value.marketplaceLabel || '').trim(),
      customerName: (this.customerForm.value.customerName || '').trim() || undefined,
      marketplaceText: (this.customerForm.value.marketplaceText || '').trim() || undefined,
      values,
      warehouses: this.warehouses.map(w => ({ whsid: w.whsid.trim().toUpperCase(), target: w.target.trim() })),
      optionalRoutes: Array.from(this.optionalRoutes),
    };
  }

  runPlan(): void {
    this.planning = true;
    this.plan = null;
    this.onboarding.plan(this.request()).subscribe({
      next: (res) => { this.planning = false; this.plan = res?.data; this.planDS.data = this.planItems; },
      error: (err) => { this.planning = false; this.error(err, 'The plan could not be made.'); },
    });
  }

  count(action: string): number {
    return (this.plan?.items || []).filter((i: any) => i.action === action).length;
  }

  planDS = new MatTableDataSource<any>([]);
  @ViewChild('planPager') set planPager(p: MatPaginator) { if (p) this.planDS.paginator = p; }

  get planItems(): any[] {
    // conflicts first, then by type
    return [...(this.plan?.items || [])].sort((a: any, b: any) => (a.action === 'Conflict' ? 0 : 1) - (b.action === 'Conflict' ? 0 : 1));
  }

  create(): void {
    if (!this.plan?.canApply || this.creating) return;
    this.creating = true;
    this.onboarding.apply(this.request()).subscribe({
      next: (res) => {
        this.creating = false;
        this.result = res?.data;
        if (res?.code === 200) {
          this.clearSecrets();
          this.toast.success({ detail: 'SUCCESS', summary: res.message, duration: 5000, position: 'topRight' });
        } else {
          this.toast.error({ detail: 'NOT CREATED', summary: res?.message || 'Not created.', duration: 8000, position: 'topRight' });
        }
      },
      error: (err) => { this.creating = false; this.error(err, 'The customer could not be created.'); },
    });
  }

  get created(): boolean {
    return this.result?.success === true;
  }

  back(): void {
    this.router.navigate(['edi/onboarding']);
  }

  trackByKey = (_: number, item: any) => item?.key ?? item?.id ?? item?.itemKey ?? _;
  trackByIndex = (index: number) => index;

  private clearSecrets(): void {
    for (const field of this.template?.fields || []) {
      if (field.type === 'secret') this.valuesForm.controls[field.key]?.setValue('');
    }
  }

  private error(err: any, fallback: string): void {
    const message = err?.status === 403 ? 'Onboarding is for developers only.' : err?.error?.message || fallback;
    this.toast.error({ detail: 'ERROR', summary: message, duration: 6000, position: 'topRight' });
  }
}
