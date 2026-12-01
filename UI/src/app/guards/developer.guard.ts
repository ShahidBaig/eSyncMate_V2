import { Injectable } from '@angular/core';
import { ActivatedRouteSnapshot, Router, RouterStateSnapshot, UrlTree } from '@angular/router';
import { ApiService } from '../services/api.service';

/**
 * Task 00011 [P5-01]: Onboarding pages - only for a user with the Developer role (token claim isDeveloper).
 * The Developer role is not a menu permission, so AuthorizationGuard does not apply; the API checks the role itself
 * on every call ([DeveloperOnly]), this guard only keeps the page from opening for others.
 */
@Injectable({
  providedIn: 'root',
})
export class DeveloperGuard {
  constructor(private api: ApiService, private router: Router) {}

  canActivate(route: ActivatedRouteSnapshot, state: RouterStateSnapshot): boolean | UrlTree {
    if (!this.api.isLoggedIn()) {
      return this.router.parseUrl('/login');
    }

    if (this.api.mustChangePassword()) {
      return this.router.parseUrl('/change-password');
    }

    return this.api.isDeveloper() ? true : this.router.parseUrl('/edi/dashboard');
  }
}
