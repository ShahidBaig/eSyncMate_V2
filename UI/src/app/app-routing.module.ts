import { ChangePasswordComponent } from './change-password/change-password.component';
import { NgModule } from '@angular/core';
import { RouterModule, Routes } from '@angular/router';
import { combineLatest } from 'rxjs';
import { AuthorizationGuard } from './authorization.guard';
import { AuthenticationGuard } from './guards/authentication.guard';
import { LoginComponent } from './login/login.component';
import { OrdersComponent } from './orders/orders.component';
import { ProfileComponent } from './profile/profile.component';
import { RegisterComponent } from './register/register.component';
import { UsersListComponent } from './users-list/users-list.component';
import { Process850Component } from './process850/process850.component';
import { CustomersComponent } from './customers/customers.component';
import { MapsComponent } from './maps/maps.component';
import { ConnectorsComponent } from './connectors/connectors.component';
import { PartnerGroupsComponent } from './partnergroups/partnergroups.component';
import { RoutesComponent } from './routes/routes.component';
import { CustomerProductCatalogComponent } from './customer-product-catalog/customer-product-catalog.component';
import { RouteTypesComponent } from './route-types/route-types.component';
import { ShipNodesComponent } from './ship-nodes/ship-nodes.component';
import { ShipCodesComponent } from './ship-codes/ship-codes.component';
import { RouteExceptionComponent } from './route-exception/route-exception.component';
import { CarrierLoadTenderComponent } from './carrier-load-tender/carrier-load-tender.component';
import { ProductUploadPricesComponent } from './product-upload-prices/product-upload-prices.component';
import { UsersComponent } from './users/users.component';
import { EdiFileCounterComponent } from './edi-file-counter/edi-file-counter.component';
import { InventoryComponent } from './inventory/inventory.component';
import { ProductPricesComponent } from './product-prices/product-prices.component';
import { InvFeedFromNDCComponent } from './inv-feed-from-ndc/inv-feed-from-ndc.component';
import { PurchaseOrderComponent } from './purchase-order/purchase-order.component';
import { SipmentFromNdcComponent } from './sipment-from-ndc/sipment-from-ndc.component';
import { SalesInvoiceNdcComponent } from './sales-invoice-ndc/sales-invoice-ndc.component';
import { PurchaseOrdersTrackingComponent } from './purchase-orders-tracking/purchase-orders-tracking.component';
import { AlertConfigurationComponent } from './alert-configuration/alert-configuration.component';
import { FlowsComponent } from './flows/flows.component';
import { OnboardingComponent } from './onboarding/onboarding.component';
import { OnboardingWizardComponent } from './onboarding/onboarding-wizard/onboarding-wizard.component';
import { OnboardingCustomerComponent } from './onboarding/onboarding-customer/onboarding-customer.component';
import { OnboardingAdoptComponent } from './onboarding/onboarding-adopt/onboarding-adopt.component';
import { DeveloperGuard } from './guards/developer.guard';
import { DashboardComponent } from './dashboard/dashboard.component';
import { RoleManagementComponent } from './role-management/role-management.component';
import { TermsOfUseComponent } from './terms-of-use/terms-of-use.component';
import { PrivacyPolicyComponent } from './privacy-policy/privacy-policy.component';

const routes: Routes = [
  {
    path: 'terms-of-use',
    component: TermsOfUseComponent,
  },
  {
    path: 'privacy-policy',
    component: PrivacyPolicyComponent,
  },
  {
    path: 'edi/dashboard',
    component: DashboardComponent,
    canActivate: [AuthenticationGuard],
  },
  {
    path: 'login',
    component: LoginComponent,
  },
  {
    path: 'register',
    component: RegisterComponent,
  },
  {
    path: 'change-password',
    component: ChangePasswordComponent,
    canActivate: [AuthenticationGuard],   // Task 00008: only for a signed-in user
  },
  {
    path: 'edi/process850',
    component: Process850Component,
    canActivate: [AuthenticationGuard],
  },
  //{
  //  path: 'edi/all-orders',
  //  component: OrdersComponent,
  //  canActivate: [AuthorizationGuard],
  //},
  {
    path: 'edi/carrier',
    component: CarrierLoadTenderComponent,
    canActivate: [AuthorizationGuard],
  },
  {
    path: 'edi/all-orders',
    component: OrdersComponent,
    canActivate: [AuthorizationGuard],
  },
  {
    path: 'edi/customers',
    component: CustomersComponent,
    canActivate: [AuthorizationGuard],
  },
  {
    path: 'edi/maps',
    component: MapsComponent,
    canActivate: [AuthorizationGuard],
  },
  {
    path: 'edi/connectors',
    component: ConnectorsComponent,
    canActivate: [AuthorizationGuard],
  },
  {
    path: 'users/list',
    component: UsersListComponent,
    canActivate: [AuthorizationGuard],
  },
  {
    path: 'users/profile',
    component: ProfileComponent,
    canActivate: [AuthenticationGuard],
  },
  {
    path: 'edi/partnergroups',
    component: PartnerGroupsComponent,
    canActivate: [AuthenticationGuard],
  },
  {
    path: 'edi/routes',
    component: RoutesComponent,
    canActivate: [AuthenticationGuard],
  },
  {
    path: 'edi/customerProductCatalog',
    component: CustomerProductCatalogComponent,
    canActivate: [AuthenticationGuard],
  },
  {
    path: 'edi/routeTypes',
    component: RouteTypesComponent,
    canActivate: [AuthorizationGuard],
  },
  {
    path: 'edi/shipNodes',
    component: ShipNodesComponent,
    canActivate: [AuthorizationGuard],
  },
  {
    path: 'edi/shipCodes',
    component: ShipCodesComponent,
    canActivate: [AuthorizationGuard],
  },
  {
    path: 'edi/routeExceptions',
    component: RouteExceptionComponent,
    canActivate: [AuthorizationGuard],
  },
  {
    path: 'edi/productuploadprices',
    component: ProductUploadPricesComponent,
    canActivate: [AuthorizationGuard],
  },
  {
    path: 'edi/users',
    component: UsersComponent,
    canActivate: [AuthorizationGuard],
  },
  {
    path: 'edi/ediFileCounter',
    component: EdiFileCounterComponent,
    canActivate: [AuthorizationGuard],
  },
  {
    path: 'edi/inventory',
    component: InventoryComponent,
    canActivate: [AuthorizationGuard],
  },
  {
    path: 'edi/productPrices',
    component: ProductPricesComponent,
    canActivate: [AuthorizationGuard],
  },
  {
    path: 'edi/invFeedFromNDC',
    component: InvFeedFromNDCComponent,
    canActivate: [AuthorizationGuard],
  },
  {
    path: 'edi/purchaseOrder',
    component: PurchaseOrderComponent,
    canActivate: [AuthorizationGuard],
  },
  {
    path: 'edi/sipmentFromNdc',
    component: SipmentFromNdcComponent,
    canActivate: [AuthorizationGuard],
  },
  {
    path: 'edi/salesInvoiceNdc',
    component: SalesInvoiceNdcComponent,
    canActivate: [AuthorizationGuard],
  },
  {
    path: 'edi/purchaseOrdersTracking',
    component: PurchaseOrdersTrackingComponent,
    //canActivate: [AuthorizationGuard],
  },
  {
    path: 'edi/alertConfiguration',
    component: AlertConfigurationComponent,
    canActivate: [AuthenticationGuard],
  },
  {
    path: 'edi/flows',
    component: FlowsComponent,
    canActivate: [AuthorizationGuard],
  },
  {
    path: 'edi/onboarding',
    component: OnboardingComponent,
    canActivate: [DeveloperGuard],   // Task 00011 [P5-01]: Developer role only
  },
  {
    path: 'edi/onboarding/new',
    component: OnboardingWizardComponent,
    canActivate: [DeveloperGuard],   // Task 00011 [P5-02]: new customer wizard
  },
  {
    path: 'edi/onboarding/customer/:erp',
    component: OnboardingCustomerComponent,
    canActivate: [DeveloperGuard],   // Task 00011 [P5-03]: one customer under onboarding
  },
  {
    path: 'edi/onboarding/adopt',
    component: OnboardingAdoptComponent,
    canActivate: [DeveloperGuard],   // Task 00011 [P5-04]: take an existing customer under onboarding
  },
  {
    path: 'edi/roles',
    component: RoleManagementComponent,
    canActivate: [AuthorizationGuard],
  },
  {
    path: "**",
    component: LoginComponent,
  }

];
@NgModule({
  imports: [RouterModule.forRoot(routes)],
  exports: [RouterModule],
})
export class AppRoutingModule { }
