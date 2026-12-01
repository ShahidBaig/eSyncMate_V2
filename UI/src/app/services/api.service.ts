import { HttpClient, HttpHeaders, HttpParams } from '@angular/common/http';
import { Injectable } from '@angular/core';
import { JwtHelperService } from '@auth0/angular-jwt';
import { map } from 'rxjs/operators';
import { Order, RouteLog, User, UserType, UserMenuResponse, UserMenuModule, Role, RoleMenu, MenuDef, ModuleDef } from '../models/models';
import { Observable } from 'rxjs';
import { environment } from 'src/environments/environment';
import { TokenStoreService } from './token-store.service';

@Injectable({
  providedIn: 'root',
})
export class ApiService {
  apiUrl = environment.apiUrl;
  constructor(private http: HttpClient, private jwt: JwtHelperService, private tokenStore: TokenStoreService) { }

  createAccount(user: any) {
    return this.http.post(this.apiUrl + 'RegisterUser', user)
  }

  login(loginInfo: any) {
    return this.http.post(this.apiUrl + 'Login', {
      userID: loginInfo.userID,
      password: loginInfo.password
    }, { withCredentials: true });
  }

  refreshToken() {
    return this.http.post(this.apiUrl + 'RefreshToken', {}, { withCredentials: true });
  }

  updatePassword(userID: any, oldPassword: string, newPassword: string) {
    return this.http.post(this.apiUrl + 'UpdatePassword', {
      userID: userID,
      oldPassword: oldPassword,
      password: newPassword
    });
  }

  saveToken(token: string) {
    this.tokenStore.set(token);

    const tokenData = this.jwt.decodeToken(token);
    if (tokenData?.exp) {
      const expiryDate = new Date(tokenData.exp * 1000);
      sessionStorage.setItem('tokenExpiry', expiryDate.toISOString());
    }
    // Remove old client-side expiry check — server 401 handles it now
    sessionStorage.removeItem('tokenExpiry');
  }

  isLoggedIn(): boolean {
    return this.tokenStore.has();
  }

  getToken(): string {
    return this.tokenStore.get();
  }

  deleteToken() {
    // Call logout API first (token still in memory so header gets attached)
    this.http.post(this.apiUrl + 'Logout', {}).subscribe({ error: () => {} });
    // Then clear local state
    this.tokenStore.clear();
    sessionStorage.removeItem('tokenExpiry');
    sessionStorage.removeItem('sessionExpiryMessage');
    localStorage.removeItem('user_menus');
  }

  saveUserMenus(menus: UserMenuResponse) {
    localStorage.setItem('user_menus', JSON.stringify(menus));
  }

  getUserMenus(): UserMenuResponse | null {
    const data = localStorage.getItem('user_menus');
    if (!data) return null;
    try {
      return this.withOnboardingMenu(JSON.parse(data) as UserMenuResponse);
    } catch {
      return null;
    }
  }

  // Task 00011 [P5-01]: Setup > Onboarding for a developer only. It is not a row of Menus / RoleMenus (the Developer role is
  // outside the role system, granted by script), so it is added here - every menu (header, side menu, search) reads this.
  private withOnboardingMenu(menus: UserMenuResponse): UserMenuResponse {
    if (!menus?.modules || !this.isDeveloper()) return menus;

    const item = {
      menuId: -1101, menuName: 'Onboarding', menuTranslationKey: 'nav.onboarding', route: 'edi/onboarding', menuIcon: 'person_add',
      isExternalLink: false, externalUrl: '', menuSortOrder: 999, canView: true, canAdd: true, canEdit: true, canDelete: false,
      canResubmit: false, canReTransmit: false, canRemapItemIds: false
    };

    const setup = menus.modules.find(m => m.moduleTranslationKey === 'module.setup');
    if (setup) {
      if (!(setup.menuItems || []).some(m => m.route === item.route)) setup.menuItems = [...(setup.menuItems || []), item];
    } else {
      menus.modules = [...menus.modules, { moduleId: -1100, moduleName: 'Onboarding', moduleTranslationKey: 'module.onboarding', moduleIcon: 'person_add', moduleSortOrder: 999, menuItems: [item] }];
    }
    return menus;
  }

  clearUserMenus() {
    localStorage.removeItem('user_menus');
  }

  isRouteAllowed(route: string): boolean {
    const menus = this.getUserMenus();
    if (!menus || !menus.modules) return false;
    const normalizedRoute = route.replace(/^\//, '').split('?')[0].split('#')[0];
    for (const mod of menus.modules) {
      if (!mod.menuItems) continue;
      for (const item of mod.menuItems) {
        if (item.route === normalizedRoute && item.canView) return true;
      }
    }
    return false;
  }

  getMenuPermissions(route: string): { canView: boolean, canAdd: boolean, canEdit: boolean, canDelete: boolean, canResubmit: boolean, canReTransmit: boolean, canRemapItemIds: boolean } | null {
    const menus = this.getUserMenus();
    if (!menus || !menus.modules) return null;
    for (const mod of menus.modules) {
      for (const item of mod.menuItems) {
        if (item.route === route) {
          return { canView: item.canView, canAdd: item.canAdd, canEdit: item.canEdit, canDelete: item.canDelete, canResubmit: item.canResubmit, canReTransmit: item.canReTransmit, canRemapItemIds: item.canRemapItemIds };
        }
      }
    }
    return null;
  }

  fetchUserMenusFromApi(userId: number): Observable<any> {
    return this.http.get(`${this.apiUrl}api/Role/getUserMenus?userId=${userId}`);
  }

  // Role Management APIs
  getRoles(): Observable<any> {
    return this.http.get(`${this.apiUrl}api/Role/getRoles`);
  }

  saveRole(role: any): Observable<any> {
    return this.http.post(`${this.apiUrl}api/Role/saveRole`, role);
  }

  deleteRole(role: any): Observable<any> {
    return this.http.post(`${this.apiUrl}api/Role/deleteRole`, role);
  }

  getModules(): Observable<any> {
    return this.http.get(`${this.apiUrl}api/Role/getModules`);
  }

  getMenusDef(): Observable<any> {
    return this.http.get(`${this.apiUrl}api/Role/getMenus`);
  }

  getRoleMenus(roleId: number): Observable<any> {
    return this.http.get(`${this.apiUrl}api/Role/getRoleMenus?roleId=${roleId}`);
  }

  // Live config: whether the Resubmit / Re-Transmit permission columns show in the Role grid
  getActionColumnVisibility(): Observable<any> {
    return this.http.get(`${this.apiUrl}api/Role/getActionColumnVisibility`);
  }

  saveRoleMenus(data: any): Observable<any> {
    return this.http.post(`${this.apiUrl}api/Role/saveRoleMenus`, data);
  }

  getUserRole(userId: number): Observable<any> {
    return this.http.get(`${this.apiUrl}api/Role/getUserRole?userId=${userId}`);
  }

  saveUserRole(data: any): Observable<any> {
    return this.http.post(`${this.apiUrl}api/Role/saveUserRole`, data);
  }

  // Direct user-menu assignments (for hidden menus)
  getHiddenMenus(): Observable<any> {
    return this.http.get(`${this.apiUrl}api/Role/getHiddenMenus`);
  }

  getUserMenusDirect(userId: number): Observable<any> {
    return this.http.get(`${this.apiUrl}api/Role/getUserMenusDirect?userId=${userId}`);
  }

  saveUserMenusDirect(data: any): Observable<any> {
    return this.http.post(`${this.apiUrl}api/Role/saveUserMenusDirect`, data);
  }

  // Target Plus OAuth 2.0
  buildTargetAuthUrl(customerId: number): Observable<any> {
    return this.http.get(`${this.apiUrl}api/Customers/buildTargetAuthUrl/${customerId}`);
  }

  getTargetOAuthStatus(customerId: number): Observable<any> {
    return this.http.get(`${this.apiUrl}api/Customers/getTargetOAuthStatus/${customerId}`);
  }

  setUseNewAuthentication(customerId: number, enabled: boolean): Observable<any> {
    return this.http.post(`${this.apiUrl}api/Customers/setUseNewAuthentication?customerId=${customerId}&enabled=${enabled}`, {});
  }

  saveTargetOAuthCredentials(customerId: number, body: any): Observable<any> {
    return this.http.post(`${this.apiUrl}api/Customers/saveTargetOAuthCredentials/${customerId}`, body);
  }

  getTokenUserInfo(): User | null {
    if (!this.isLoggedIn()) return null;
    let token = this.jwt.decodeToken(this.tokenStore.get());

    let user: User = {
      id: token.id,
      firstName: token.firstName,
      lastName: token.lastName,
      email: token.email,
      mobile: token.mobile,
      password: '',
      status: token.status,
      customerName: token.customerName,
      createdDate: token.createdDate,
      userType: token.userType,
      company: token.company,
      isSetupMenu: token.isSetupAllowed,
      userID: token.userID,
      roleName: token.roleName || '',
      mfaEnabled: token.mfaEnabled || false,
      mustChangePassword: token.mustChangePassword === 'true' || token.mustChangePassword === true,   // Task 00008
    };
    return user;
  }

  // Task 00011 [P5-01]: the Developer role (token claim isDeveloper, from table DeveloperUsers) - shows the Onboarding menu.
  // The API decides on its own for every onboarding call; this only hides the menu / page for others.
  isDeveloper(): boolean {
    if (!this.isLoggedIn()) return false;
    const token = this.jwt.decodeToken(this.tokenStore.get());
    return token?.isDeveloper === 'true' || token?.isDeveloper === true;
  }

  // Task 00008: the user has to choose a new password before using any other page
  mustChangePassword(): boolean {
    return this.getTokenUserInfo()?.mustChangePassword === true;
  }

  // Task 00008: first page the user may open (the same choice the login makes)
  firstAllowedRoute(): string {
    const menus = this.getUserMenus();
    for (const mod of menus?.modules || []) {
      const first = (mod.menuItems || []).find((m: any) => m.canView && m.route);
      if (first) return '/' + first.route;
    }
    return '/edi/dashboard';
  }

  getAllUsers() {
    return this.http.get<User[]>(this.apiUrl + 'GetAllUsers').pipe(
      map((users) =>
        users.map((user) => {
          let temp: User = user;
          temp.userType = user.userType;
          return temp;
        })
      )
    );
  }

  blockUser(id: number) {
    return this.http.post(this.apiUrl + 'ChangeBlockStatus', { id, status: 1 }, { responseType: 'text' });
  }

  unblockUser(id: number) {
    return this.http.post(this.apiUrl + 'ChangeBlockStatus', { id, status: 0 }, { responseType: 'text' });
  }

  enableUser(id: number) {
    return this.http.post(this.apiUrl + 'ChangeEnableStatus', { id, status: 1 }, { responseType: 'text' });
  }

  disableUser(id: number) {
    return this.http.post(this.apiUrl + 'ChangeEnableStatus', { id, status: 0 }, { responseType: 'text' });
  }

  getOrders(orderId: number, fromDate: string, toDate: string, orderNumber: string, status: string, ExternalId: string, CustomerId: string, pageNumber: number = 1, pageSize: number = 10) {
    const params = new HttpParams()
      .set('pageNumber', pageNumber.toString())
      .set('pageSize', pageSize.toString());
    return this.http.get<any>(this.apiUrl + 'EDIProcessor/api/v1/orders/getOrders/' + orderId + '/' + fromDate + '/' + toDate + '/' + orderNumber + '/' + status + '/' + ExternalId + '/' + CustomerId, { params });
  }

  // Task 00008 - withCredentials: the API is on another origin (port 8085); without it the browser drops the session cookie
  // this call sets, and a 2FA user is signed out on the next page refresh.
  verifyMFADirect(data: any): Observable<any> {
    return this.http.post(this.apiUrl + 'VerifyMFA', data, { withCredentials: true });
  }

  getDashboardStats(fromDate: string = '', toDate: string = '', erpCustomerID: string = '') {
    let params = new HttpParams();
    if (fromDate) params = params.append('fromDate', fromDate);
    if (toDate) params = params.append('toDate', toDate);
    if (erpCustomerID) params = params.append('erpCustomerID', erpCustomerID);
    return this.http.get<any>(this.apiUrl + 'EDIProcessor/api/v1/orders/getDashboardStats', { params });
  }

  getDashboardOrders(status: string = '', customerID: string = '', fromDate: string = '', toDate: string = '', pageNumber: number = 1, pageSize: number = 10) {
    let params = new HttpParams()
      .set('pageNumber', pageNumber.toString())
      .set('pageSize', pageSize.toString());
    if (status && status !== 'EMPTY') params = params.set('status', status);
    if (customerID && customerID !== 'EMPTY') params = params.set('erpCustomerID', customerID);
    if (fromDate) params = params.set('fromDate', fromDate);
    if (toDate) params = params.set('toDate', toDate);
    return this.http.get<any>(this.apiUrl + 'EDIProcessor/api/v1/orders/getDashboardOrders', { params });
  }

  getRouteExceptions(name: string, message: string, fromDate: string, toDate: string, status: string, pageNumber: number = 1, pageSize: number = 10) {
    const params = new HttpParams()
      .set('pageNumber', pageNumber.toString())
      .set('pageSize', pageSize.toString());
    return this.http.get<any>(this.apiUrl + 'api/v1/routeExceptions/getRouteExceptions/' + name + '/' + message + '/' + fromDate + '/' + toDate + '/' + status, { params });
  }

  uploadFile(file: File) {
    const formData = new FormData();
    formData.append('file', file, file.name);

    return this.http.post(this.apiUrl + 'EDIProcessor/api/v1/orders/process850', formData);
  }

  getOrderFiles(orderId: Number) {
    return this.http.get<Order[]>(this.apiUrl + 'EDIProcessor/api/v1/orders/getOrderFiles/' + orderId);
  }

  getStoresOrder(orderId: number) {
    return this.http.get<Order[]>(
      `${this.apiUrl}EDIProcessor/api/v1/orders/getOrderStores?orderId=${orderId}`,
      //`${this.apiurl}api/Users/getTopUsers?userNo=${userNo}`,
      {}
    );
  }

  async syncOrderStore(orderId: number) {
    return this.http.post(
      `${this.apiUrl}EDIProcessor/api/v1/orders/syncOrderStore?orderStoreId=${orderId}`,
      {}
    );
  }

  generateASN(orderId: number) {
    return this.http.post(
      `${this.apiUrl}EDIProcessor/api/v1/orders/process856?orderId=${orderId}`,
      {}
    );
  }

  markForASN(orderId: number) {
    return this.http.post(
      `${this.apiUrl}EDIProcessor/api/v1/orders/markFor856?orderId=${orderId}`,
      {}
    );
  }

  createInvoice(orderId: number) {
    return this.http.post(
      `${this.apiUrl}createInvoice?orderId=${orderId}`,
      {}
    );
  }

  process810(orderId: number) {
    return this.http.post(
      `${this.apiUrl}EDIProcessor/api/v1/orders/process810?orderId=${orderId}`,
      {}
    );
  }

  generate855EDI(orderId: number) {
    return this.http.post(
      `${this.apiUrl}EDIProcessor/api/v1/orders/process855?orderId=${orderId}`,
      {}
    );
  }

  syncOrder(orderId: number) {
    return this.http.post(
      `${this.apiUrl}EDIProcessor/api/v1/orders/syncOrder?orderId=${orderId}`,
      {}
    );
  }

  generateASNForStoreOrders(file: File, orderId: number): Observable<any> {
    const formData = new FormData();
    formData.append('file', file, file.name);

    const url = `${this.apiUrl}EDIProcessor/api/v1/orders/process856Store?orderId=${orderId}`;
    return this.http.post(url, formData);
  }

  generate810ForStoreOrders(file: File, orderId: number): Observable<any> {
    const formData = new FormData();
    formData.append('file', file, file.name);

    const url = `${this.apiUrl}EDIProcessor/api/v1/orders/process810Store?orderId=${orderId}`;
    return this.http.post(url, formData);
  }

  markForASNForStoreOrders(orderStoreId: number) {
    return this.http.post(
      `${this.apiUrl}EDIProcessor/api/v1/orders/markSendOrderStore?orderStoreId=${orderStoreId}`,
      {}
    );
  }

  createInvoiceForStoreOrders(orderStoreId: number) {
    return this.http.post(
      `${this.apiUrl}EDIProcessor/api/v1/orders/createInvoiceOrderStore?orderStoreId=${orderStoreId}`,
      {}
    );
  }

  getMaps(searchOption: string, searchValue: string, pageNumber: number = 1, pageSize: number = 10): Observable<any> {
    const params = new HttpParams()
      .set('searchOption', searchOption)
      .set('searchValue', searchValue)
      .set('pageNumber', pageNumber.toString())
      .set('pageSize', pageSize.toString());

    return this.http.get(`${this.apiUrl}api/Maps/getMaps`, { params });
  }

  getPartnerGroups(searchOption: string, searchValue: string, pageNumber: number = 1, pageSize: number = 10): Observable<any> {
    const params = new HttpParams()
      .set('searchOption', searchOption)
      .set('searchValue', searchValue)
      .set('pageNumber', pageNumber.toString())
      .set('pageSize', pageSize.toString());

    return this.http.get(`${this.apiUrl}api/PartnerGroups/getPartnerGroups`, { params });
  }

    updateStatus(status:any,orderId: any) {
      const url = `${this.apiUrl}EDIProcessor/api/v1/orders/setOrderStatus?OrderId=${orderId}&Status=${status}`;
      return this.http.post(url,"");
  }

  processForShipment(orderNumber: string) {
    return this.http.post(
      `${this.apiUrl}EDIProcessor/api/v1/orders/processOrderForShipment?OrderNumber=${orderNumber}`,
      {}
    );
  }

  ReProccess(orderNumber: string, customerName: string, status: any, customerOrderNumber: string, isASNError: number) {
    return this.http.post(
      `${this.apiUrl}EDIProcessor/api/v1/orders/reprocessOrder?OrderId=${orderNumber}&CustomerName=${customerName}&Status=${status}&OrderNumber=${customerOrderNumber}&isASNError=${isASNError}`,
      {}
    );
  }

  // Force-resubmit an already-SYNCED order to the ERP (no SPARS check; may duplicate).
  ResubmitOrder(orderId: string, customerName: string) {
    return this.http.post(
      `${this.apiUrl}EDIProcessor/api/v1/orders/resubmitOrder?OrderId=${orderId}&CustomerName=${customerName}`,
      {}
    );
  }

  // Re-Transmit the ASN for a SHIPPED order: get ASN from ERP again, then re-send to the marketplace.
  ReTransmitASN(orderId: string, customerName: string) {
    return this.http.post(
      `${this.apiUrl}EDIProcessor/api/v1/orders/reTransmitASN?OrderId=${orderId}&CustomerName=${customerName}`,
      {}
    );
  }

  // Re-Map Item IDs (Amazon only): look each line's Seller SKU up in the inventory feed again
  // and write the resolved ItemID back into the order's API-JSON.
  RemapItemIds(orderId: string, customerName: string) {
    return this.http.post(
      `${this.apiUrl}EDIProcessor/api/v1/orders/remapItemIds?OrderId=${orderId}&CustomerName=${customerName}`,
      {}
    );
  }

  updateCLTStatus(status: any, cltId: any, completionDate:any) {
    const url = `${this.apiUrl}EDIProcessor/api/v1/CarrierLoadTender/setCLTStatus?CLTId=${cltId}&Status=${status}&CompletionDate=${completionDate}`;
    return this.http.post(url, "");
  }

  getSalesOrderDetail(Id:any): Observable<any> {
    return this.http.get(`${this.apiUrl}EDIProcessor/api/v1/orders/getOrderDetail?OrderID=${Id}`);
  }

  updateSalesOrder(orderModel: any): Observable<any> {
    return this.http.post<any>(this.apiUrl + 'EDIProcessor/api/v1/orders/updateSalesOrder', orderModel);
  }
}
