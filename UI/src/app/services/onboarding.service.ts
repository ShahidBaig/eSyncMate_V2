import { HttpClient } from '@angular/common/http';
import { Injectable } from '@angular/core';
import { Observable } from 'rxjs';
import { environment } from 'src/environments/environment';

/** Task 00011 [P5-01]: the onboarding API (api/onboarding). Every call is POST; only developers get answers (others 403). */
export interface OnboardingAnswer<T = any> {
  code: number;
  message: string;
  data: T;
}

export interface OnboardingRequest {
  templateKey: string;
  erpCustomerId: string;
  marketplaceLabel: string;
  customerName?: string;
  prefix?: string;
  marketplaceText?: string;
  values: { [key: string]: string };
  warehouses: { whsid: string; target: string }[];
  optionalRoutes: string[];
  restoreChangedOutside?: boolean;
  startDate?: string;
  endDate?: string;
}

@Injectable({
  providedIn: 'root',
})
export class OnboardingService {
  apiUrl = environment.apiUrl;

  constructor(private http: HttpClient) {}

  private post<T = any>(action: string, body: any = {}): Observable<OnboardingAnswer<T>> {
    return this.http.post<OnboardingAnswer<T>>(`${this.apiUrl}api/onboarding/${action}`, body);
  }

  templates() { return this.post<any[]>('templates'); }
  plan(request: OnboardingRequest, adopt = false) { return this.post('plan', { request, adopt }); }
  apply(request: OnboardingRequest) { return this.post('apply', request); }
  reapply(request: OnboardingRequest) { return this.post('reapply', request); }
  adopt(request: OnboardingRequest) { return this.post('adopt', request); }
  check(erpCustomerId: string) { return this.post<any[]>('check', { erpCustomerId }); }
  testRun(erpCustomerId: string, routeItemKey: string) { return this.post('testRun', { erpCustomerId, routeItemKey }); }
  activate(erpCustomerId: string, flowItemKey: string | null, force = false) { return this.post<string[]>('activate', { erpCustomerId, flowItemKey, force }); }
  deactivate(erpCustomerId: string, flowItemKey: string | null) { return this.post<string[]>('deactivate', { erpCustomerId, flowItemKey }); }
  // Task 00011: one route of a flow; the other routes keep their status
  activateRoute(erpCustomerId: string, routeItemKey: string, force = false) { return this.post<string[]>('activateRoute', { erpCustomerId, routeItemKey, force }); }
  deactivateRoute(erpCustomerId: string, routeItemKey: string) { return this.post<string[]>('deactivateRoute', { erpCustomerId, routeItemKey }); }
  customers() { return this.post<any[]>('customers'); }
  adoptCandidates() { return this.post<any[]>('adoptCandidates'); }
  customer(erpCustomerId: string) { return this.post<{ objects: any[]; runs: any[] }>('customer', { erpCustomerId }); }
  runs(erpCustomerId: string) { return this.post<any[]>('runs', { erpCustomerId }); }
}
