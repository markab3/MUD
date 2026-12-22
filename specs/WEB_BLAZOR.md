# Website: Blazor Server with Fluent UI (design spec)

Status: **built; cutover done** (card t_2375c78f). The Razor Pages are removed and the components own the real URLs (`WebRoutes.Prefix` is empty).
Sections 1-13 are the original design text and still describe intent; Appendices B-D describe what was built; Appendix E records the cutover verification.
Items marked **[verify]** in the design were exercised only where Appendix E says so.

Replaces the Razor Pages UI of `MUD.Web` described in [WEB.md](WEB.md). The behaviour in WEB.md and
[WEB_EDITING.md](WEB_EDITING.md) stays the requirement; this file changes the delivery mechanism only.

Owner decisions (fixed; they supersede earlier WASM / JSON API / DTO-project text):

1. Blazor **Server** (.NET 8 Blazor Web App, interactive server rendering) with `Microsoft.FluentUI.AspNetCore.Components`.
   Not WebAssembly. No JSON API, no client project, no shared DTO project, no wasm-tools.
2. Components run in the `MUD.Web` host and inject the per-area client interfaces they use (`IAreaClient`, `IRoomClient`, ...; gRPC to core, see 4.1b). The browser never touches core.
   `NoDatabaseAccessTests` still holds.
3. Login and logout stay plain HTTP (cookies cannot be set from a circuit). `SessionAuthenticationHandler` stays; components read
   the user through `AuthenticationState`; the session token is re-checked on circuit start and periodically (D31).
4. Phone is first class: mobile-first, touch targets >= 44px, no horizontal page scroll at 360px, one top bar with a pull-out menu from the left at every width (no bottom bar, no left rail),
   forms and tables reflow to stacked cards, one-handed use, map with touch pan and pinch zoom.
5. Dropped connections must not silently lose input: reconnect UI, state kept in components, clear lost-circuit message,
   optional local draft (section 8).
6. Preserve behaviour, policies (creator/admin), antiforgery on plain-HTTP posts, audit-first admin calls, every user-visible
   message, same URLs. Localhost bind and `scripts/deploy.sh` unchanged; one project, one release. Razor Pages and Blazor run side
   by side until the cutover card. No deploy, no restarts.

## 1. Facts about the current site (inventory)

From the repo at `d5ed91a` (`hermes`).

### 1.1 Pages (the Razor Pages before the port; now `MUD.Web/Components/Pages`)

| Route | Page model (lines) | Auth | Handlers / purpose |
|---|---|---|---|
| `/` | `Index` (10) | none | redirect to `/character` or `/login` |
| `/login` | `Login` (62) | anonymous | POST `WebAuthenticate`, sets cookie; generic / retired / unavailable errors; 500 ms delay on failure |
| `/logout` | `Logout` (26) | none | GET redirects `/`; POST (antiforgery) `Logout` + delete cookie |
| `/access-denied` | `AccessDenied` (15) | anonymous | 403 page |
| `/character` | `Character` (16) | signed in | `Hello (<PlayerName>)!` |
| `/account/password` | `Password` (85) | signed in | `ChangePassword`; per-IP `LoginThrottle` (5 / 5 min) + 500 ms delay |
| `/creator` | `Creator` (98) | CreatorOrAdmin | create-room form (Key, Short, Long, Area, X/Y/Z, 4 exits, dangling checkbox); `ListRooms` for area suggestions; `CreateRoom` via `RoomCreationService` |
| `/creator/world` (was `/creator/map`) | `CreatorMap` (79) | CreatorOrAdmin | `ListRooms` (+ `ListTerrainColors` when a generated room is on the level); `RoomMapLayout` SVG; `?area=&z=`; Export YAML link to `/creator/world/export` (below); `?export=&errors=&e=` show why an export did not download |
| `/creator/world/export` | `MapExportEndpoint` (minimal API GET, not a component) | CreatorOrAdmin | `ExportAreaAsync`; file `<area>.yaml`, `text/yaml; charset=utf-8`, attachment, `Cache-Control: no-store`; anonymous -> challenge, player -> 403, invalid prefix / errors / core down -> redirect to the map with a notice. Mapped beside `LogoutEndpoint` in `Program.cs`; read-only, no antiforgery |
| `/creator/rooms/{key}` | `RoomEdit` (463) | CreatorOrAdmin | `GetRoom`; Save `UpdateRoom`, Move `MoveRoom`, Delete `DeleteRoom`, Regen `RegenerateRooms`, Update `UpdateRooms`; Add/Remove exit, Add/Remove/MoveUp/MoveDown feature are no-write round trips |
| `/creator/players` | `PlayerList` (71) | AdminOnly | `ListPlayers` (`q`, `sort`, `page`, 50 per page) |
| `/creator/players/{nameKey}` | `PlayerEdit` (184) | AdminOnly | `GetPlayer`, `UpdatePlayer`; `PlayerRules` hides controls; only an admin can edit players, and an admin can edit any player, admins and themselves included |
| `/creator/behaviors` | `Behaviors` | CreatorOrAdmin | `ListBehaviors` (read-only catalogue; see BEHAVIOR_CATALOGUE.md and WEB.md "Behaviors page") |
| `/creator/commands` | `Commands` | CreatorOrAdmin | `ListCommands` (read-only catalogue; see COMMAND_CATALOGUE.md and WEB.md "Commands page") |
| `/creator/modules` | `Modules` (108) | CreatorOrAdmin (buttons admin only) | `ListModules`; `GetModuleLog`; `Start/Stop/RestartModule`; `TempData["Notice"]` |
| `/creator/terrain` | `TerrainList` (145) | CreatorOrAdmin | tabs + filters over fragments / features / phrases; Delete per row |
| `/creator/terrain/edit?kind=&id=` | `TerrainEdit` (194) + `TerrainLibrary.cs` (56) | CreatorOrAdmin | Get / Create / Update one library entity; `TempData["Notice"]` |
| `/creator/areas` | `AreaList` | CreatorOrAdmin | `ListAreas`, `DeleteArea`, counts; New and Edit are links; `ConfirmDialog` on delete |
| `/creator/areas/new`, `/creator/areas/edit?id=` | `AreaNew`, `AreaEdit` (`AreaFormPresenter`) | CreatorOrAdmin | `CreateArea`; `GetArea`, `UpdateArea`; pinned Save bar, `AreaNavService.Invalidate()` after a save |
| `/creator/terrain-types?area=` | `TerrainTypeList` (`TerrainTypeListPresenter`) | CreatorOrAdmin | `ListAreas`, `ListTerrainTypes`, `ListFragments/FeatureTemplates/NeighborPhrases` (counts); read-only list, New and Open links |
| `/creator/seed-maps?area=` | `SeedMapList` | CreatorOrAdmin | `ListAreas`, `ListSeedMaps`, `ValidateSeedMap` and `CreateSeedMap` for the Upload button (`InputFile`, 200 KB) (specs/WEB.md "Seed maps pages") |
| `/creator/wound-types` | `WoundTypeList` | CreatorOrAdmin | `ListWoundTypes` (specs/WEB.md "Wound types pages") |
| `/creator/wound-types/edit` | `WoundTypeEdit` (new) | CreatorOrAdmin | `ListWoundTypes`, `GetWoundType`, `CreateWoundType`, `UpdateWoundType`, `DeleteWoundType`; one page for new and existing, `PinnedSave` (`wt-form`) |
| `/creator/seed-maps/download?name=` | `SeedMapDownloadEndpoint` (`MUD.Web/Services`, mapped in `Program.cs` like `MapExportEndpoint`) | CreatorOrAdmin | `GetSeedMap`; the YAML as `<name>.map.yaml`; the edit page's `#sm-download` link (full width, not in the pinned bar) |
| `/creator/seed-maps/edit` | `SeedMapEdit` (new) | CreatorOrAdmin | `ListAreas`, `GetSeedMap`, `ValidateSeedMap`, `CreateSeedMap`, `UpdateSeedMap`, `DeleteSeedMap`, `RegenerateMap`; one page for new and existing, `PinnedSave` (`sm-form`) |
| `/creator/map`, `/creator/map/export` | `LegacyRedirects` (minimal API GET) | none | 308 to `/creator/world`, `/creator/world/export`, query string kept |
| `/creator/items` | `ItemTemplateList` (new) | CreatorOrAdmin | `ListAreas`, `ListItemTemplates`, `DeleteItemTemplate`; one `<details>` per area, text filter, `ConfirmDialog` on delete |
| `/creator/npcs` | `NpcTemplateList` | CreatorOrAdmin | `ListAreas`, `ListNpcTemplates`; one `<details>` per area, Edit and New links (`specs/WEB.md` "NPC templates page") |
| `/creator/npcs/edit` | `NpcTemplateEdit` (new, card t_81fa50ab) | CreatorOrAdmin | `ListAreas`, `GetNpcTemplate`, `CreateNpcTemplate`, `UpdateNpcTemplate`, `ListWoundTypes`; `?id=` or `?area=` (`specs/WEB.md` "NPC template edit page") |
| `/creator/items/edit` | `ItemTemplateEdit` (new) | CreatorOrAdmin | `ListAreas`, `GetItemTemplate`, `CreateItemTemplate`, `UpdateItemTemplate`; query `id` (edit) or `area` (new, preselects the dropdown) |

Plus `Pages/Shared/_Layout.cshtml`: a bare `<nav>`; **no CSS, no stylesheet, no responsive layout exists today.** 14 pages.

### 1.2 Services (`MUD.Web/Services`)

the per-area clients (`SessionClient.cs`, `RoomClient.cs`, ... each an `I<Area>Client` and its `Grpc<Area>Client`; see 4.1b) and `CoreClient.cs` (`GrpcCoreClient`, `CoreRefusedException`, `CoreUnavailableException`, `CoreSocket`), `SessionAuthentication.cs`
(cookie `mud.session`, `SessionAuthenticationHandler`, `SessionAccountService`), `LoginThrottle.cs`, `RoomCreation.cs`
(`RoomCreationService`, uses `MUD.Data.RoomRules`), `RoomMapLayout.cs`, `RoomRecord.cs`, `PlayerEditing.cs` (`PlayerRules`), `Account.cs`.
All of these stay as they are (they are not page-technology specific). `MUD.Web` keeps its `MUD.Data` reference (for `RoomRules`)
and `MUD.Contracts`; both are fine because everything runs on the server.

### 1.3 Tests (`MUD.Web.Tests`, 253 `[Fact]`/`[Theory]` methods, xunit 2.4.1, no Mongo)

| File | Methods | Classes | Fate |
|---|---|---|---|
| `AccountSessionTests.cs` | 41 | `LoginPageTests`, `LogoutPageTests`, `SessionAuthenticationHandlerTests`, `SessionAccountServiceTests`, `PasswordPageTests`, `LoginThrottleTests`, `CoreSocketTests`, `NoMongoForAccountsTests`, `GrpcSessionAndRoomClientSocketTests` | page tests port to logic classes (6.2); the rest stay |
| `CreatorTests.cs` | 12 | `CreatorPolicyTests`, `RoomFormValidationTests` | stay |
| `LibraryClientTests.cs` | 9 | `LibraryGrpcClientTests`, `FakeLibraryClientTests` | stay |
| `ModulesPageTests.cs` | 19 | `ModulesPageTests` | port |
| `NoDatabaseAccessTests.cs` | 4 | `NoDatabaseAccessTests` | stay, extend (9.4) |
| `PlayerEditTests.cs` | 35 | `PlayerRulesTests`, `PlayerPagesTests` | rules stay; pages port |
| `RoomMapTests.cs` | 34 | `RoomMapLayoutTests`, `CreatorMapPageTests`, `CreatorMapColourTests` | layout stays; page/colour port |
| `RoomPagesTests.cs` | 75 | `RoomCreationServiceTests`, `RoomValidatorParityTests`, `RoomEditPageTests`, `CreatorPageTests` | service/parity stay; page tests port |
| `TerrainPagesTests.cs` | 24 | `TerrainPagesTests` | port |

CI (`.github/workflows/ci.yml`): `ubuntu-latest`, `setup-dotnet 8.0.x`, `dotnet restore/build/test MUD.sln`, no workload.
Deploy: `scripts/deploy.sh` runs `dotnet publish MUD.Web/MUD.Web.csproj -c Release -o <release>/web` and checks `web/MUD.Web.dll`;
unit `planar-realms-web.service` runs `current/web/MUD.Web` on `127.0.0.1:5080`.

### 1.4 Environment

Local `dotnet` is `/usr/local/bin/dotnet` (SDK 8.0.128 under `/usr/share/dotnet`); `/usr/bin/dotnet` is a broken symlink to a missing
`/usr/lib/dotnet` (housekeeping, Open question 14). Blazor Server needs **no workload**: the local `wasm-tools` install is not used
and CI needs no extra step. The NuGet cache has no Fluent UI or bUnit package, so the first restore needs network; not exercised here.

## 2. Hosting model

One project. `MUD.Web` (`Microsoft.NET.Sdk.Web`, net8.0) becomes a Blazor Web App with interactive **server** rendering only:

```csharp
builder.Services.AddRazorComponents().AddInteractiveServerComponents();
builder.Services.AddFluentUIComponents();
builder.Services.AddRazorPages();                       // until the cutover card removes it
app.UseStaticFiles(); app.UseAuthentication(); app.UseAuthorization(); app.UseAntiforgery();
app.MapRazorPages();                                    // until cutover
app.MapRazorComponents<App>().AddInteractiveServerRenderMode();
```

Project changes: add `Microsoft.FluentUI.AspNetCore.Components` (4.x line, pinned exact version **[verify net8.0 support]**). Nothing else is
added to `MUD.Web.csproj`; no new project in `MUD.sln` except the optional component-test project (9.1).

### 2.1 Render modes

- Everything is **InteractiveServer with prerendering off** (`new InteractiveServerRenderMode(prerender: false)`). Reasons: prerender would run
  every component's load twice (once static, once on circuit start) and so call core twice; the first paint is a loading skeleton either way; no SEO need.
- **Login is static SSR** (not interactive): it must set the cookie, which only a normal HTTP response can do. It carries `[ExcludeFromInteractiveRouting]`
  and `App.razor` picks the render mode per page (`HttpContext.AcceptsInteractiveRouting() ? InteractiveServer : null`), so the rest of the app
  navigates inside one circuit without full page loads. **[verify]** this .NET 8 pattern in the spike.
- Logout is a **minimal endpoint** `POST /logout` with antiforgery (`app.MapPost("/logout", ...)`) that calls `ISessionClient.LogoutAsync`, deletes the cookie
  and redirects to `/login`. `GET /logout` redirects to `/` (as today). The nav's Log out is an HTML `<form method="post" action="/logout">`
  with `<AntiforgeryToken />`, a real browser POST rather than a circuit event. **[verify]** that the token component works on an interactive page in .NET 8; fallback:
  a button that first calls `LogoutAsync` in the circuit and then navigates with `forceLoad` to a `/logout/done` endpoint that only deletes the cookie (POST-only property then lost; Open question 8).
- `/` is a static endpoint redirect (as today `Index`). `/access-denied` is a routable component (no status-code change, see 8.3).
- Static assets of Fluent UI are served from the host (`_content/Microsoft.FluentUI.AspNetCore.Components/...`); **no CDN** (keeps the "no external requests" rule).
  The Blazor script `_framework/blazor.web.js` is served by the host too.

### 2.2 Side by side until cutover

During migration the Razor Pages owned the final URLs, so the Blazor components lived under a temporary prefix **`/next`** (`@page "/next/character"`, ...) and all
internal links were built from one constants class (now `WebRoutes`), whose prefix was `"/next"` during migration. After the cutover `WebRoutes.Prefix` is `""` and no `/next` route exists.
Both UIs share the same cookie, the same session client and the same policies, so a user can use either. The cutover card changes the prefix constant and every `@page`
(they use `@page Routes.X` constants where Razor allows, else a find/replace guarded by a route-table test), removes Razor Pages and deletes `_Layout`.
Per-page cutover (delete a Razor page and take its URL in the same PR) is allowed too (Open question 10).

## 3. Authentication and authorisation

### 3.1 Request vs circuit

The initial HTTP request (and the SignalR negotiate request) is authenticated by the existing `SessionAuthenticationHandler` (cookie -> `GetSession`).
A circuit lives longer than a request and has no `HttpContext` after start, so:

- `CircuitSession` (scoped; one per circuit) holds `Token`, `RemoteKey` (caller IP for `LoginThrottle`) and is filled once, at the start of the circuit, from
  `HttpContext` (cascading parameter of `App.razor`, or an `IHttpContextAccessor` read in a circuit handler during connection) **[verify]**. The token never reaches the browser's JS, and is not
  stored in component state that is rendered; components get it only through `CircuitSession`.
- `SessionAuthenticationStateProvider : RevalidatingServerAuthenticationStateProvider` (replaces the default). Initial state is the principal the handler built.
  `RevalidationInterval = 30 s` (**[verify]** choice). `ValidateAuthenticationStateAsync` calls `ISessionClient.GetSessionAsync(token)`:
  - null (logout, retire, demote, core restart): state becomes anonymous; components redirect to `/login` with `forceLoad` (D31, same as a stale cookie today).
  - role differs: state is rebuilt with the CURRENT role, so a lowered role removes creator/admin UI and policies within one interval;
  - `CoreUnavailableException`: keep the last state (do not sign the user out because core is restarting), mark `CoreStatus.Unavailable` for the shell banner.
  The existing request behaviour (core down means anonymous request, cookie kept) is unchanged for plain HTTP requests.
- Every core call that throws `CoreRefusedException` has the same effect as a failed revalidation (`SessionEnded`) or shows the "not allowed" view (role too low), and triggers an immediate revalidation.
- Core still re-checks the caller's current role on every call; the UI checks are for navigation only.

### 3.2 Authorisation per component

`AddCascadingAuthenticationState()`; `Routes.razor` uses `AuthorizeRouteView` with `NotAuthorized` showing the access-denied view (signed in) or redirecting to
`/login?ReturnUrl=...` (anonymous). Policies are the existing ones; `WebPolicies.CreatorOrAdmin` moves out of `Program.cs`'s top-level file so tests can reference it.

| Component | Attribute |
|---|---|
| Character, Password | `[Authorize]` |
| Creator, CreatorMap, RoomEdit, Modules, TerrainList, TerrainEdit, AreaList | `[Authorize(Policy = WebPolicies.CreatorOrAdmin)]` |
| PlayerList, PlayerEdit | `[Authorize(Policy = WebPolicies.AdminOnly)]` |
| Module Start/Stop/Restart buttons | rendered in `<AuthorizeView Roles="Admin">`, and the handler re-checks the role (defence in depth; core is authoritative) |
| Login, access-denied | anonymous |

### 3.3 Login, logout, cookie

**Proxy and redirects.** The site is served on the tailnet by `tailscale serve` (https to http://127.0.0.1:5080). `UseForwardedHeaders` is first in the
pipeline and trusts only loopback peers (`ProxyHeaders`), so `IsHttps` is true behind the proxy and the cookie is `Secure`; plain local http keeps a
non-Secure cookie. `NavigateTo` in static SSR (and `Results.Redirect`) builds an absolute `Location` from the request's scheme and host; behind the proxy that
was `http://persephone.../character` (port 80, nothing listening: "Unable to connect" after every login). `ProxyHeaders.UsePathOnlyRedirects` now rewrites any 3xx
`Location` on the request's own host to path and query, so redirects are path-only; Locations to other hosts are untouched. See DEPLOYMENT.md.

Unchanged mechanism and cookie (`mud.session`, HttpOnly, SameSite=Lax, Secure on HTTPS, browser-session). `Login.razor` is a static page with `<EditForm Model=... FormName="login" method="post">`
(`[SupplyParameterFromForm]`, antiforgery enforced by `UseAntiforgery`); its handler is `LoginModel.OnPostAsync` logic moved verbatim: remote IP from the connection, `WebAuthenticate`,
`AuthOk` appends the cookie and redirects (`NavigationManager.NavigateTo` in static SSR issues a redirect), `AuthRetired`, `AuthTryAgainLater` / core down, generic error after the 500 ms delay. The first interactive
request after login starts the circuit and reads the new cookie. Because the circuit captured the previous identity, a login or logout always ends in a **full page load** (redirect, not enhanced navigation) so no circuit
ever carries the previous user. Enhanced form handling is disabled on these forms (`data-enhance="false"`, default off) **[verify]**.

Plaintext password caveat (WEB.md) is unchanged: passwords exist only in the login and change-password forms, are never put in URLs, logs or component state beyond the submit, inputs carry `autocomplete` hints and never a value. Over plain HTTP they still cross the network
unencrypted, so the localhost bind stays; the password page runs over the SignalR circuit, so its content is subject to the same caveat. Antiforgery covers the plain-HTTP posts (login, logout); circuit events need no antiforgery token (they are not browser form posts and only the page's own scripts can reach the circuit; **no CORS and no cross-origin hub access are added**).

## 4. Component structure and mapping of existing logic

### 4.1 Pattern: logic classes plus thin components

To keep the existing tests useful, each PageModel's logic moves into a plain scoped class with no `HttpContext`, `ModelState`, `TempData` or `IActionResult`, and the component only binds and renders.
Naming: `<Page>Presenter`, in the same folder as its page (see 4.1a). Each takes the client interfaces it uses (4.1b) and the token, exposes the same state the page model had (form fields, `Error`, `Notice`, `Rows`, flags), and returns an `Outcome` enum
(`Ok`, `NoChange`, `Invalid`, `NotFound`, `Denied`, `Unavailable`, `SignedOut`, ...) instead of an `IActionResult`. Message sentences move **verbatim** into `Messages.cs` constants (`LoginModel.GenericError`, `RetiredError`, `UnavailableError`, `RoomEditModel.RegenWarning`, ...).

| PageModel | New components | Notes |
|---|---|---|
| `Login` | `Login.razor` (static SSR) | uses `LoginPresenter`; only page that is not interactive |
| `Character` | `Character.razor` | greeting from `AuthenticationState`, HTML-encoded by Razor as today |
| `Password` | `Password.razor` + `PasswordPresenter` | throttle check, delay, confirmation; fields cleared after each submit |
| `Creator` | `Creator.razor` + `CreatorPresenter` + `ExitRows.razor` | area suggestions via `FluentAutocomplete`; on success `NavigateTo(Routes.RoomEdit(key))` |
| `CreatorMap` | `CreatorMap.razor` + `RoomMap.razor` (SVG + JS interop) + `MapToolbar.razor` | `?area=&z=` as `[SupplyParameterFromQuery]`; layout by unchanged `RoomMapLayout` |
| `RoomEdit` | `RoomEdit.razor` split into `RoomBasics`, `ExitRows` (shared with Creator), `FeatureRows`, `RoomMoveSection`, `RoomGeneratedSection`, `RoomDeleteSection` + `RoomEditPresenter` | add/remove/move rows are local state changes (no write, never leave the circuit) |
| `PlayerList` | `PlayerList.razor` + `ResponsiveList<T>` | filter / sort / page via query parameters |
| `PlayerEdit` | `PlayerEdit.razor` + `PlayerEditPresenter` | `PlayerRules` unchanged |
| `Modules` | `Modules.razor` + `ModulesPresenter` | `TempData["Notice"]` becomes `NoticeService` |
| `TerrainList` | `TerrainList.razor` + `TerrainListPresenter` | kind + id from route/query only |
| `TerrainEdit` | `TerrainEdit.razor` + `TerrainEditPresenter` | the presenter has no settable `Kind` or stored id (replaces the "exact bound-property list" test) |
| `AccessDenied` | `AccessDenied.razor` | same text |
| `_Layout` | `MainLayout.razor`, `NavShell.razor`, `ReconnectBanner.razor`, `NoticeHost.razor` | section 6 |

Shared UI: `ResponsiveList<T>` (grid >= 600px, card list below), `StickyActionBar`, `PageState` (loading / error / not found wrapper), `ConfirmDialog` (replaces the browser `confirm(...)` of Regen with the same text), `NoticeService` (scoped, lives with the circuit, shows once; lost on a full reload, unlike `TempData`, which is acceptable).

### 4.1a Project layout (one convention)

The `MUD.Web/Pages/` folder is gone; namespaces follow folders. Everything lives under `MUD.Web/Components/`:

- **A page and its presenter sit side by side**: `Components/Pages/<Page>.razor` and `Components/Pages/<Page>Presenter.cs` (namespace `MUD.Web.Components.Pages`). The same folder holds the types only that page uses: its outcome enum, `<Page>Next` result records, its draft type (`RoomEditDraft`, `TerrainDraft`, `PlayerEditDraft`) and `RoomEditSections`. There is no folder per page.
- **A concept used by several pages or by the layout lives in a folder named for the concept**: `Components/Layout` (`NavMenu`, used by `NavShell`) and `Components/Shared` (`AreaScope`, `BehaviorEditing`, `TerrainLibrary`, `UpdateProgress`, beside the shared `.razor` parts).
- **Tests mirror the folders**: `MUD.Web.Tests/Components/Pages`, `Components/Shared`, `Components/Layout`. Tests of services, routes and the host stay at the root of `MUD.Web.Tests`.

What the presenter owns and what the page keeps (applies to every page, and was done for RoomEdit, TerrainEdit, PlayerEdit, Update, SeedMapEdit and TerrainList):

- The presenter owns state, validation, the save/redirect decision, the draft and its comparison with the stored form, the open confirmations, and view-model building (labels, texts, row lists). A write method that decides where the page goes returns a small record (`RoomEditNext`, `TerrainEditNext`, `PlayerEditNext`, `SeedMapNext`: Url, Notice) and the page only calls `Notices.Set` and `NavigateTo` on it.
- The page's `@code` keeps rendering glue: parameters and the circuit token, lifecycle calls, event handlers that call the presenter, `Drafts` (browser storage through JS interop), `Notices`, `Navigation`, the busy flag, timers and `StateHasChanged` plumbing.
- Not extracted: the draft handling (`Edit`, `SaveDraftAsync`, the `OnAfterRenderAsync` offer) and the one-write-at-a-time busy flag are kept by each page that has them (RoomEdit, TerrainEdit, PlayerEdit have the draft code; the busy flag is also in TerrainList, SeedMapEdit, each with its own). The repetition suggests a concept ("a page with a draft in the browser and a pinned Save bar") but the pages differ in what a draft is compared with, when it is offered and what a finished write means, so no shared base class was made; a later card can name it once those three have settled.

### 4.1b The web's clients of core: one interface per area

There is no `IAdminClient`. The web's view of core's Admin service is split along the concepts the rpc service and the admin pages already have
(table in `specs/ADMIN_API.md`, "The web's view of the Admin service"): `ISessionClient`, `IRoomClient`, `IPlayerClient`, `IAreaClient`,
`IItemTemplateClient`, `INpcTemplateClient`, `ITerrainLibraryClient`, `ISeedMapClient`, `IBehaviorClient`, `IGenerationClient`, `IModuleClient`,
`IDeploymentClient` (update and deployment status), in `MUD.Web/Services/<Area>Client.cs`. There is no audit interface because no web page uses audit.

- **Who injects what.** A page injects only the interfaces its presenter takes (`@inject IAreaClient AreaClient`, ...) and passes them to the
  presenter's constructor; a presenter or service takes only the interfaces its code calls (`AreaNavService` takes `IAreaClient`, `RoomDirectory`
  `IRoomClient`, `UpdateStatusService` `IDeploymentClient`, `RoomCreationService` `IAreaClient` and `IRoomClient`). Nothing takes the whole service.
- **No composed interface.** The login flow (`LoginPresenter`, `PasswordPresenter`, `CharacterPresenter`) and the circuit's token handling
  (`SessionAuthenticationHandler`, `SessionAuthenticationStateProvider`, `SessionRevalidator`, the logout endpoint) are all session calls, so they take
  `ISessionClient` and need nothing bigger.
- **Implementation.** One gRPC-backed class per area (`GrpcAreaClient`, ...), each deriving from `GrpcCoreClient` (`CoreClient.cs`), which owns the
  10 s call deadline and the one mapping of a failed call to `CoreRefusedException` / `CoreUnavailableException`. The rpc groups are independent, so a
  class per area keeps each file about one concept. `Program.cs` registers one `Admin.AdminClient` (one channel) and each `I<Area>Client` as a singleton.
  Behaviour, deadlines, null/empty handling and exceptions are as they were; the rpc contract did not change.
- **Test doubles.** `MUD.Web.Tests/Support/` holds one `Fake<Area>Client` per interface (it implements only that interface and keeps only that area's
  state and call records). A test builds the fake it needs (`new FakeAreaClient().AddArea("a")`) and passes it to the presenter or service. Tests that
  render a whole page need several; `Support/FakeCore.cs` groups one fake per interface (`core.Area`, `core.Room`, ...), registers each under its interface
  and offers the seeding shortcuts (`AddArea`, `AddRoom`, ...) and the whole-core switches (`Unavailable`, `Crash`, ...). It is a bundle for the page
  harness, not a client: it implements none of the interfaces.
- **Test files.** The page tests that used to share the fake in `AccountSessionTests.cs` no longer depend on it. Files over 1,000 lines were split by concept:
  `AccountSessionTests` (the fake moved out), `ItemTemplateWebTests` into `ItemTemplateClientTests`, `ItemTemplatePresenterTests`, `ItemTemplatePageRenderTests`;
  `MapArrowTests` into `MapArrowTests`, `MapExitWriteTests`, `MapLevelTests`; `BlazorRoomTests` into `BlazorRoomTests` (edit presenter), `BlazorCreatorTests`, `RoomComponentGuardTests`.
- **Repetition left on purpose.** The `Unavailable` / `Refuse*` / token-recording members of the fakes repeat across the 12 fakes. They are the same idea, a
  scripted core, but each area records different calls and refuses on different switches, so they are not shared through a base class (it would couple 12
  fakes to one scripting shape). If a fake base class turns out to be worth having, it is its own card.

### 4.2 Rules that must not regress

- Route/query values are the only source of the room key, name key, kind and id (presenters have no setters for them; a reflection test pins this).
- Blank X/Y/Z is `null`, never 0. `UpdateRoom` still sends the whole form with `features_present`. Delete / Move / Regen / Update still take the route's key only.
- Last write wins (D30); no revision field. Dangling-exit confirmation, 32 exit / 64 feature caps, feature error prefix "Feature N:" unchanged.
- Admin calls still go to core which writes audit rows first; the web adds none.
- No exception text or submitted values are rendered; unhandled exceptions are caught by an `ErrorBoundary` per page (8.2).

## 5. Layout, navigation and responsive design (Fluent UI)

Package components used (confirm each in the pinned version **[verify]**): `FluentLayout`, `FluentHeader`, `FluentBodyContent`, `FluentNavMenu`/`FluentNavLink`, `FluentDialog`, `FluentMessageBar`,
`FluentProgressRing`, `FluentSkeleton`, `FluentCard`, `FluentDataGrid`, `FluentTextField`/`FluentTextArea`/`FluentSelect`/`FluentCheckbox`/`FluentAutocomplete`, `FluentAccordion`, `FluentButton`, `FluentToast`, and the `Fluent*Provider` components in `MainLayout`.

### 5.1 Breakpoints

| Class | Width | Layout |
|---|---|---|
| Every width | all | **one chrome**: a top bar (menu button, title, user name) and a pull-out menu from the left (5.2). No bottom tab bar, no "More" sheet, no left rail. Content max-width 1100px |

Only the page content (tables vs cards, grids) still changes at 600px.

Design baseline 360x640. Breakpoints are decided in CSS (`@media`) wherever possible, so layout never depends on a circuit round trip; where the markup itself must differ (grid vs card list) a `ViewportService`
reads `matchMedia` once through JS interop and subscribes to changes. Alternative that needs no interop: render both and hide one with CSS; chosen only for small lists (Open question 12).

### 5.2 Navigation

Four labelled sections, in this order; a fixed section with no visible items is not rendered (no empty headings): **Player** (signed in): Change password, Character; **Creator** (CreatorOrAdmin): Behaviors (`/creator/behaviors`, the read-only behavior catalogue), Create room (the page at `/creator`; URL unchanged), Modules, World (`/creator/world`, the live room map); **Areas** (CreatorOrAdmin; always rendered): a heading row (the word links to `/creator/areas`, a 44px plus link `aria-label="New area"` at the right edge goes to `/creator/areas/new`) and one plain link per area (`<a class="mud-nav-arealink" href="/creator/areas/edit?id=<prefix>">`: the name, plus the id muted when it differs; no button, no arrow, no `aria-expanded`, no per-area panel, no expanded state anywhere). The area's items (item templates, NPC templates, terrain types, seed maps, rooms) live on the edit-area page, not in the menu. The area list comes from `AreaNavService` (scoped; cached; reloaded when the drawer opens if older than 30 s and on `Invalidate()` from the Areas pages; "Areas unavailable" / "No areas yet" states); the link of the area of the current page (`NavMenu.Locate`: `?area=` on the area-scoped pages, `?id=` on the edit-area page) is marked `active` with `aria-current="page"`. A link click closes the drawer. **Admin** (admins only): Players. In the UI "World" is the live room map and "Seed maps" are the generator map files (code names unchanged). Within each section the links are sorted by label (case-insensitive ordinal) by `NavMenu.Sorted`, called at the end of `SectionsFor`, so a link added later is placed by code, never by hand-ordering. Log out (a POST form, never a link) follows the sections, outside them. The sections are `NavMenu.SectionsFor(creatorOrAdmin, admin)` in `MUD.Web/Pages/NavMenu.cs`; `NavShell.razor` renders each as an `<h2 id="mud-nav-<id>">` heading followed by a `<ul aria-labelledby="mud-nav-<id>">`, all inside the one `<nav aria-label="Main">`, so the dialog focus trap (which looks at all links and buttons in `#mud-menu`) and the 44px targets apply unchanged. The drawer has `overflow-y:auto` and full height, so a list taller than the viewport (360x640) scrolls inside the drawer. Players is admin only on the menu, the pages (`AdminOnly`) and the API.

- **Top bar** (`<header class="mud-topbar">`, sticky, at every width), left to right: a three-line menu button (44x44, `aria-label="Menu"`, `aria-haspopup="dialog"`, `aria-expanded`, `aria-controls="mud-menu"`), the site logo (`img/planar-realms-logo.png`, a luminance-keyed transparent PNG shown at 116x40 with `alt="Planar Realms"`, inside a link to `/` with a 44px minimum hit area; the `<title>` and `<PageTitle>` stay as words), and on the far right the signed-in user's name as a link to `/character`. The name is one line and truncates with an ellipsis (`min-width:0; overflow:hidden; text-overflow:ellipsis; white-space:nowrap`), so there is no horizontal scroll at 360px however long the name. **Anonymous visitors** (login page, access denied before sign-in) get the bar with the logo only: no button, no name, no menu.
- **Pull-out menu**: `#mud-menu`, `role="dialog" aria-modal="true"` around a `<nav aria-label="Main">`, slides in from the left (`transform` transition, 0.25s; no animation under `prefers-reduced-motion`) over a dimmed backdrop. Closed, it is `visibility:hidden` so it is neither focusable nor read. Width `min(280px, 85vw)`.
- **Closes** on: backdrop tap, Escape, the top-bar menu button (it toggles; the drawer layer `.mud-drawer-wrap` starts below the sticky top bar, `inset: var(--mud-bar-h) 0 0 0`, so the button stays visible and clickable while the menu is open), a link click (`CloseForNavigation`) and any navigation (`LocationChanged`; the handler is detached in `Dispose`).
- **Focus** (`window.mudMenu` in `wwwroot/js/app.js`, called from `NavShell.OnAfterRenderAsync`): on open, focus moves to the first control in the menu and Tab / Shift+Tab wrap inside it; on close from the menu (Escape, backdrop, the menu button) focus returns to the menu button. After a link click or navigation the page's `FocusOnNavigate` puts focus on the new heading instead, so focus is not pulled back to the button.
- Active link: weight, underline and a gold left edge (not colour alone; restyle card 2); skip-to-content link; `aria-current` from `NavLink`. `<PageTitle>` per page, `<Title> - Planar Realms`.
- The reconnect banner now sits at the bottom edge (there is no bottom bar); the sticky action bar of forms sticks at `bottom: 0`.

### 5.3 Global phone rules (acceptance)

1. `<meta name="viewport" content="width=device-width, initial-scale=1">` in `App.razor`.
2. Every interactive element has a hit area >= **44 x 44 CSS px** and >= 8px spacing. Fluent's default control height is smaller **[verify]**; a global `mobile.css` raises it through control height tokens / `::part`.
3. **No horizontal page scroll at 360px.** `overflow-x:hidden` on body is not the fix; components must fit. Long tokens (keys, handles) use `overflow-wrap:anywhere`. Only the map canvas pans internally.
4. Body text >= 16px; inputs 16px (no iOS zoom on focus).
5. Edit pages end in the **pinned Save bar** (see "Website UI guidelines" below), full width; destructive actions (Delete, Regen, Move) are in a separate danger section. There are no Cancel buttons on edit forms.
6. Long pages use collapsible sections (`FluentAccordion`).
7. **Latency discipline** (server rendering means each event is a round trip): text inputs bind on `change` (blur), not `input`; filter boxes use `input` through the shared `LiveFilter` (250 ms debounce, latest wins; see "Live filters" below); no per-frame or per-keystroke events; map gestures run in JS (below).
8. WCAG AA contrast; `prefers-reduced-motion` respected; colour scheme is Open question 9.

### 5.4 Patterns per page type

**Form** (login, password, create room, player edit, terrain edit, room sections): labels above inputs, single column on phone, two columns from 600px only for short fields (X/Y/Z, race/class/gender). Field errors under the field and a `FluentMessageBar` summary at the top, focused and `role="alert"` after a failed save. `inputmode="numeric"` for numbers. Password inputs carry `autocomplete` hints and no value.

**Look text.** A feature has one look text: the `Long` textarea of a room feature row and of a feature template is labelled "Look text (shown when
a player looks at it)" with a helper line; there is no Detail field. `RoomEditDraft`, `TerrainDraft` and `FeatureInput` no longer carry `Detail`; a draft
saved in the browser before the merge is read with System.Text.Json, which ignores the unknown `Detail` property (covered by a test).

**Repeating rows** (exits, features): each row is a card with labelled fields; Move up / Move down / Remove are 44px buttons in the card footer; Add buttons after the list; "3 of 32 exits" counters; the "separated by commas or spaces" help text stays.

**List / table** (players, modules, terrain library, unplaced rooms, map mismatches): `FluentDataGrid` from 600px; below that `ResponsiveList<T>` renders one card per row (title, label/value pairs, actions in a footer) from the same view model. Sort and filter collapse into one filter row; paging is Previous / Next with "Page N" (50 per page, unchanged). Terrain tabs become a `FluentSelect` plus count on phone. Status keeps words with the `[+]`/`[-]`/`[!]` prefixes (never colour alone).

**Map**: SVG from unchanged `RoomMapLayout`, rendered by the server. Room squares stay real `<a href>` links so a tap navigates even if JS fails. A small JS module `roommap.js` (imported through `IJSRuntime`, `touch-action:none` container) does pan (one pointer), pinch zoom (two), wheel/trackpad zoom and double-tap zoom by editing the SVG `viewBox`
entirely in the browser; **no event goes to the server during a gesture**. Toolbar (44px): zoom in/out, fit, Area and Level selectors (collapsible to an icon on phone). If a room square is under 44px at the current zoom, a tap selects the nearest room within 22px and shows a bottom sheet with "Open room". Unplaced and mismatch lists below as card lists. Keyboard: arrows pan, +/- zoom. Terrain colour stays in the hover title and the sheet text. Generated-room fill rules (exact `#RRGGBB` only, neutral grey fallback, colours fetched only when the level has a generated room) move unchanged from `CreatorMapModel`.

### 5.5 Per-page layout notes

| Page | Phone | Tablet/desktop |
|---|---|---|
| Login | centred card, stacked, full-width button | card max 420px |
| Character | greeting card | same |
| Password | stacked + Save and Back at the bottom | same |
| Creator | stacked; exits as cards; Save and Back at the bottom | X/Y/Z one row; exits 2-up |
| Map | full-bleed, collapsible toolbar | toolbar on top, unplaced/mismatch side panels |
| Room edit | accordion: Basics, Exits, Features, Generated (if any), Move, Delete; Save and Back at the bottom | two columns: form + summary |
| Players | filter row + cards | grid |
| Player edit | stacked; role/retire only if allowed | two columns |
| Modules | cards, full-width action buttons (admin) | grid with Actions column |
| Terrain list | tab select + filters + cards | tabs + grid |
| Terrain edit | stacked; area and terrain type selects stacked (44px) | two columns |

## 6. Dropped connections and lost circuits

Mobile connections drop (screen lock, network change, tab backgrounded). A Blazor Server circuit holds the component state in server memory: if the same circuit reconnects, state is intact; if it was evicted, everything unsaved is gone.

Decisions:

1. **Retention**: `CircuitOptions.DisconnectedCircuitRetentionPeriod = 20 minutes` (default 3), `DisconnectedCircuitMaxRetained = 50` (default 100); a handful of users makes memory a non-issue. **[verify]** exact option names in .NET 8.
   SignalR: `ClientTimeoutInterval` 60 s (default 30) and `KeepAliveInterval` 15 s so a brief radio stall does not drop the circuit; `HandshakeTimeout` unchanged. WebSockets with long-polling fallback stay enabled (a future reverse proxy must pass WebSockets).
2. **Reconnect UI**: replace the default modal with `ReconnectBanner` using the `components-reconnect-*` states: *retrying* shows a non-blocking bar "Connection lost, reconnecting..." and **disables Save, Delete and the other mutating buttons** (so a click cannot queue; built as one helper, `window.mudReconnectGuard` in `app.js`, which watches the banner's `components-reconnect-*` class and disables every `.mud-save` or `data-mutating` button, then re-enables only those it disabled; any new mutating button must carry one of the two markers); *failed* shows "Could not reconnect." with a 44px Retry button; *rejected* (circuit gone) shows "This page's session was lost. Reload to continue." with a Reload button, plus "Your unsaved edits were kept as a draft on this device" when a draft exists. The banner is styled in `mobile.css`, never hides the sticky bar, and respects safe-area insets. Auto reload on *rejected* is **not** done (it would discard the draft prompt); the user taps Reload.
3. **State in components**: all form state is component/presenter state (never static, never singleton), so reconnect to a retained circuit loses nothing. Row edits (exits, features) are local and cost no round trip, so they are not lost by a drop except when the circuit is gone.
4. **Local draft (for editors only)**: room edit, create room, player edit and terrain edit write their form state as JSON to browser `localStorage` (key `draft:<user>:<route>`, JS interop, debounced 2 s after the last change, plus on `visibilitychange` hidden, which is what fires when the phone is locked). Never stored: any password or login field. On load, if a draft exists and differs from what core returned, the page offers "Restore unsaved changes? / Discard". The draft is removed on successful save, on Discard and on logout; it expires after 24 h; it never overrides core's data without the user's choice. Last write wins (D30) still applies when the restored form is saved; the restore banner says the data may have changed in the meantime. Drafts are device-local plain text of data the user can already see; no secrets are in them.
5. **Session ended while disconnected**: revalidation (3.1) runs on reconnect; an ended session sends the user to `/login` with a `ReturnUrl`.
6. **Server restart (deploy)**: every circuit is lost; clients see *rejected*, and the draft mechanism covers the edit forms. The deploy script's restart is therefore visible to signed-in users; it is acceptable and already true of the Razor site's session loss on core restart.
7. **Concurrency**: one circuit per tab; two tabs are two circuits (each re-validates independently).

## 7. Error and loading states

### 7.1 Loading

- First load: a CSS-only splash in `App.razor` until the circuit connects (no WASM download; size is small, section 10.3).
- Data pages: `PageState` shows `FluentSkeleton` shaped like the content after 150 ms (avoid flicker), with `aria-busy`. Submit buttons show a spinner and are disabled while a call is in flight (prevents double submit; also protects against the round-trip delay). The sticky bar stays visible.
- Map: skeleton first, colours fill in afterwards without moving the map.

### 7.2 Errors and notices (every existing sentence preserved verbatim in `Messages.cs`)

| Situation | Behaviour |
|---|---|
| Core down (`CoreUnavailableException`) | the existing "game is not reachable" sentence; page-level message bar with Retry for reads, inline error with input kept for writes |
| `CoreRefusedException` session ended | revalidate and go to `/login` (forced full load) |
| `CoreRefusedException` role too low / policy fails | the existing "not allowed" view / sentence |
| Entity not found | the existing not-found view with a link back to the list |
| `Invalid` | core's field errors in the form and summary; input kept (as today) |
| `NoChange`, `AlreadyExists`, `Refused`, `AuditFailed`, `Forbidden`, `LastAdmin`, `Failed` | existing fixed sentences |
| Success | existing notices ("Saved.", module notice, generation counts) via `NoticeService`, shown once after the navigation that follows |
| Unhandled exception in a component | `ErrorBoundary` per page: "Something went wrong. Reload the page." with Reload; details only in the server log (detailed circuit errors stay off; no exception text rendered) |
| Browser without JavaScript | the Blazor Server UI cannot work; `<noscript>` says the site needs JavaScript. Login still works (static) |

### 7.3 Behaviour changes to accept (stated, not hidden)

- **HTTP status codes**: today a missing room, a refused role and an unreachable core produce 404 / 403 / 503 pages. In an interactive circuit the page is already streamed or rendered over SignalR, so these become in-page views with HTTP 200 (the access-denied route still shows its page). Behaviour users see is the same; scripted callers would notice. Only static endpoints (login, logout, `/`) keep real redirects/status.
- `TempData` notices do not survive a hard reload.
- Two actions that used to be page round trips are now in-circuit events: a user can see a different "Online"/data state without a navigation; data is still loaded fresh by each page.
- The Regen browser `confirm()` becomes a Fluent dialog with the same text.

## 8. Test strategy

### 8.1 Projects

Existing `MUD.Web.Tests` keeps xunit and the fakes in `Support/`. Add **bUnit** (`bunit`, net8-compatible **[verify]**; it supports xunit 2.x) there rather than a new project if package versions allow;
otherwise a new `MUD.Web.Components.Tests`. Fluent components need `Services.AddFluentUIComponents()` and `JSInterop.Mode = Loose` **[verify]**.

### 8.2 PageModel tests port to presenter tests

Because logic moves into `*Presenter` classes (4.1) that take the per-area client interfaces and the token, the existing PageModel tests port by replacing the page-model construction, `ModelState`, `TempData` and `IActionResult`
assertions with presenter state and `Outcome` assertions; the arrangement over the per-interface fakes and the expectations (messages, calls made, "core not asked when locked out") stay. Each of the 253 tests is ported, kept, moved to bUnit, or deleted with a reason in the PR description. Required additions:

- `SessionAuthenticationStateProvider`: revalidation returns anonymous for a null session, rebuilds the principal on a role change, keeps state when core is unavailable, and calls `GetSession` with the circuit's token;
- `CircuitSession` is filled once and never shared across circuits;
- login (static) handler: cookie attributes, generic message for bad credentials and throttled address, delay path, retired and unavailable messages; logout endpoint POST-only, antiforgery required, GET redirects;
- a route table test: every component route and its authorisation attribute (so a page cannot be added unprotected);
- a `Messages` pin test (every user-visible sentence), replacing the strings that used to sit in page models.

### 8.3 bUnit component tests (fits)

Rendering with a fake auth state: nav items per role (phone and desktop variants), role-conditional controls (admin-only module buttons, `PlayerRules`), grid vs card switch with a fake viewport, add/remove/move exit and feature rows, `PageState` transitions, reconnect banner state texts, confirm dialog on Regen, draft restore prompt (fake JS interop), notice shown once.
bUnit does **not** cover pixel layout, 44px targets, horizontal scroll or touch gestures: those are the manual checklist (Appendix A). Playwright would automate them but adds a browser download to CI (Open question 11).

### 8.4 Guard tests

`NoDatabaseAccessTests` keeps its four checks and **must be extended to scan `*.razor` files** (its current pattern `*.cs*` does not match them) for `MUD_MONGO_URI`, `MongoDB`, `IMongoClient`. The service-unit check stays.

### 8.5 Not run

No Mongo and no browser here: nothing in this design was exercised against a live core or a real phone. The map gesture module and the reconnect behaviour can only be verified on a device.

## 9. CI and deploy impact

- **wasm-tools / workload**: not needed. The earlier WASM idea would have; this design removes the question. CI stays `setup-dotnet 8.0.x` + restore/build/test; no workflow change except bUnit/Fluent packages restoring from NuGet (network at restore, as for existing packages).
- **Publish**: `scripts/deploy.sh` is unchanged: `dotnet publish MUD.Web -o <release>/web`; Fluent's static web assets land in `web/wwwroot/_content/...` via the publish manifest. Add one sanity line to the script
  (check `web/wwwroot/_content/Microsoft.FluentUI.AspNetCore.Components` exists, **[verify]** path) in the cutover or shell card. Unit, port, env files unchanged.
- **Runtime**: the host now holds a SignalR hub (`/_blazor`) and per-circuit memory (a few hundred KB each); with the user count here that is negligible. A future reverse proxy must forward WebSockets (and `Upgrade` headers).
- **Size / first load**: no framework download; first load is the Fluent CSS/JS bundle plus `blazor.web.js` (estimate well under 1 MB compressed **[verify]**). Targets, to be measured in the spike: first load <= 1.5 MB transferred, interactive in <= 3 s on a mid-range phone on 4G, repeat load <= 200 KB. Each interaction costs a round trip; on a phone the budget is therefore latency-bound (aim for <= 150 ms per event at the server, network excluded).
- `MUD.sln` gets no new web project (and one test project only if 8.1 requires).

## 10. Migration order

Each step is its own card/PR with tests; Razor Pages stay default and working until step 7.

0. **Spike**: add the Fluent package and bUnit on a branch; confirm every **[verify]** (net8 versions, per-page render mode with a static login, `AntiforgeryToken` in an interactive layout, circuit token capture, `RevalidatingServerAuthenticationStateProvider`, circuit options names, 44px token overrides, `matchMedia` interop); measure first-load size; record results in this file. Gate for step 1.
1. **Shell**: `App.razor`, `Routes.razor`, `MainLayout`, nav shell (phone/tablet/desktop), `CircuitSession`, auth state provider with revalidation, `ReconnectBanner`, `NoticeService`, `PageState`, `ConfirmDialog`, `Messages.cs`, `Routes` prefix `/next` (migration only; now empty), `mobile.css`, route-table test. Touches `Program.cs` and `MUD.Web.csproj` (collision hotspots: do not run in parallel with other web cards).
2. **Account pages**: Login (static), logout endpoint, Character, Password, AccessDenied.
3. **Read pages**: Modules, PlayerList, CreatorMap with `roommap.js`.
4. **Forms**: Creator, PlayerEdit, TerrainList, TerrainEdit; draft save component (6.4) lands with the first editor.
5. **RoomEdit** (largest: 463-line model, five forms).
6. **Review gate**: manual phone checklist (Appendix A) on a device, soak period decided by the owner.
7. **Cutover**: change the prefix constant / `@page` routes to the real URLs; remove `AddRazorPages`, `MapRazorPages`, `Pages/*.cshtml*`, `_Layout`, and the Razor page tests; update WEB.md and DEPLOYMENT.md; run the checklist again. Razor deletion is its own PR, merged only after the soak.
8. Follow-ups (not in scope): Playwright, HTTPS, offline/PWA.

Steps 2-5 can partly parallelise after step 1 (distinct files); presenter/service extraction happens inside each page's card.

## 11. Rollback plan

- **Before cutover**: Razor Pages are still the default URLs; rolling back meant not using `/next` (historical; the prefix is now removed). A bad shell merge is reverted via `git revert` on `hermes`.
- **At and after cutover**: `scripts/deploy.sh --rollback` switches `current` to the previous release (which has the Razor UI) and restarts the units. Keep at least the last Razor-era release (`MUD_KEEP_RELEASES` >= 3 around cutover). The restart is the operator's action at that time, not this card's.
- **After Razor deletion**: `git revert` of the deletion PR plus a redeploy, or `--rollback`.
- No change to core, the gRPC contract, units, ports or env files, so a web rollback never affects the game or telnet. The cookie name and format do not change, so sessions survive a rollback in either direction (core owns the session).

## 12. Out of scope (separate work)

Password hashing; HTTPS / reverse proxy; the `frontends.sock` token (P7-1); a game-output page; audit log viewer; player self-retire; offline/PWA; sample-room preview in the terrain editor; reverse-exit creation; any change to `admin.proto` or core.

## 13. Open questions

None of these was silently decided beyond the defaults named in the referenced sections.

1. **Phone reachability vs localhost-only.** A phone cannot reach `127.0.0.1` on the server, and plaintext passwords must not cross a LAN over HTTP. What is the access path (VPN, SSH tunnel, LAN bind plus HTTPS reverse proxy that forwards WebSockets)? This spec keeps the bind unchanged and does not solve it.
2. **Fluent UI version and components** (5.): which 4.x version supports net8.0 and has every named component; how to reach 44px targets (tokens vs CSS parts); license/telemetry terms. Resolved by the spike.
3. **Prerender off** (2.1): confirm (avoids double core calls, shows a skeleton on first paint).
4. **Revalidation interval and circuit retention** (3.1, 6.1): 30 s and 20 min / 50 circuits proposed; confirm or adjust.
5. **Core down while a circuit is open**: this spec keeps the last identity and shows a banner rather than signing the user out (differs from the per-request "anonymous but cookie kept" only in that the page does not change). Confirm.
6. **Draft storage** (6.4): `localStorage` for 24 h on the device (survives tab discard, but persists on a shared phone until logout/expiry) vs `sessionStorage`. Which drafts at all: the four editors only. Confirm.
7. **`ReturnUrl` after login**: today ignored (always `/character`). Honour it (new; must be validated as a local path) or keep ignoring?
8. **Logout mechanics** (2.1): POST form with antiforgery token (preferred) vs the fallback; confirm after the spike.
9. **Colour scheme**: light only, system preference, or toggle (the current site has no styling).
10. **Cutover style**: decided and done as the `/next` prefix followed by one cutover card (Appendix E); per-page cutover was not used.
11. **Automated browser tests**: add Playwright to CI or accept the manual phone checklist only?
12. **Grid/card switch**: JS-interop `ViewportService` vs rendering both and hiding one in CSS.
13. **HTTP status codes** (7.3): accept that in-circuit 403/404/503 views are HTTP 200.
14. **Broken `/usr/bin/dotnet` symlink** on the maintainer machine (housekeeping, not part of this work).
15. **Which of the 253 tests may be dropped** as obsolete (page binding mechanics) vs must be ported: each decision to be listed in the porting PRs.
16. **Deploy restarts** drop every circuit (6.6): acceptable for a localhost, few-user site?

## Appendix A. Manual phone checklist (acceptance for layout cards)

At 360x640 (Chrome device emulation and one real phone), every page: no horizontal scroll (also with long keys and names); all controls >= 44px and not touching; text readable without zoom; inputs do not zoom on focus; the menu button and pull-out menu work with one thumb; Save reachable without scrolling to the top; the on-screen keyboard does not hide the focused field or the sticky bar; landscape works; map: one-finger pan, two-finger pinch, double-tap zoom, zoom buttons, tap a room opens it, the page does not scroll while panning;
**connection tests**: lock the phone for 30 s and unlock (the edit form keeps its input), switch Wi-Fi to mobile data mid-edit, stop and start the web unit and confirm the "session was lost" banner and the draft restore prompt; error states (core stopped) show the fixed sentences. Repeat at 768px and 1280px.

## Appendix B. Room pages as built (card t_fd0c7a00)

Components: `/creator` (`Creator.razor`), `/creator/world` (`CreatorMap.razor`, `?area=&z=`), `/creator/rooms/{Key}` (`RoomEdit.razor`). All use `CreatorOrAdmin`.
Logic is in `CreatorPresenter`, `CreatorMapPresenter` and `RoomEditPresenter` (moved from the page models; same calls, same refusal mapping). Sentences are in `Messages.cs`.
Map arrows and line ends (see WEB.md, Room map): `RoomMap.razor` draws `RoomMap.Arrows` as SVG triangles (`<path d=RoomMapLayout.ArrowPath>` rotated by `MapArrow.Angle`, 16 units across like the `#arrow` marker, black/gray, invisible hit circle sized by `roommap.js` via `--map-hit`): `<a>` links for Go/Add/Level, and for a gray Link arrow a `role="button"` `<g>` whose click/Enter/Space calls `OnAct(MapArrow.Action)`. Each `MapLine.Ends` zone is a `role="button"` `<g class="mud-lineend">` with an invisible wide `<polyline>` (`--map-hit-w`, 44 CSS px) whose click/Enter/Space calls `OnAct(MapLineEnd.Action)`. `CreatorMap.ApplyAsync` sets `_busy` (passed as `RoomMap.Busy`, which disables zones and arrows) and calls `CreatorMapPresenter.ApplyAsync` (server event; `GetRoom` + `UpdateRoom`, one exit added or removed), then reloads the map. `CreatorMap` also reads `gx`, `gy` (ghost origin), `center` (centre and outline; `roommap.attach(host, center)`) and `created=1`. `Creator.razor` reads `area`, `x`, `y`, `z` (`CreatorPresenter.Prefill`) and after a create navigates to `CreatorPresenter.MapAfterCreate()`. Tests: `MapArrowTests.cs`. The black x (`MapArrowKind.Wire`, `WireGlyph`) of the earlier arrows card is retired.

Shared: `ExitRows.razor` (exit cards), `RoomMap.razor` + `wwwroot/js/roommap.js` (viewBox pan, pinch, wheel, double-tap, keyboard; a tap on a room smaller than 44px selects the nearest room and shows "Open room"; room squares stay real links), `NoticeService` (replaces TempData), `DraftStore` + `window.mudDraft` in `app.js` (localStorage, 24 h, key `draft:<user>:<route>`, cleared on logout).
Decisions: status codes become in-page views (7.3); Regen's confirm is an in-page confirmation showing `Messages.RegenWarning` (not a browser dialog, so no script string quoting); row edits (add/remove/move exit and feature) are local and call no core method; inputs bind on change, not per keystroke; a draft is offered only when it differs from what core returned. Not verified here: touch gestures, reconnect behaviour and the 360px layout need a real device (Appendix A); there is no bUnit, so components are covered by presenter tests plus source/reflection guards.

**Room edit sections (card t_0ddc4f59).** Each section of `RoomEdit.razor` is `<details class="mud-section mud-collapse">` with the `<h2>` inside the
`<summary>` and the body in a `<section aria-labelledby>`. `open` in the markup is only ever a constant (true for Basics, false otherwise) plus a
per-section `@key` generation, so ordinary re-renders (save ok, notice, reconnect of the same circuit) send no `open` change and the browser keeps the
user's toggle. When a write returns a problem, `RoomEdit` bumps the generation of the sections to open (Basics, the action's own section, and the section
of each field in `RoomEditPresenter.ProblemFields`, mapped by `SectionOfField`), which re-creates those elements with `open`. Messages (Notice, Error,
Problems) stay above the form, outside any section. Moving to another room key resets the forced-open set. Limit: a circuit lost entirely (new
page load) starts from the defaults again; the open state is not persisted. Tests: `RoomEditSectionsTests` (default state, heading in summary,
error opens its section, payload with collapsed sections, rendering twice).

**Room edit Save and Back (card t_ef8d6895).** `RoomEdit.razor` ends with `<div class="mud-bottom-actions">`: Save (`#re-save`, `type=submit`,
`form="re-form"`, `disabled="@_busy"`) and the full-width Back link (`#re-back`, `.mud-btn-block`). The `<form id="re-form">` keeps only Basics, Exits
and Features; the other sections stay outside it. `_backUrl` is set by `RememberStored()` (on load and after every Ok) from the stored area and Z
(`MapFor(area, Z ?? 0, center: Key)`; no area: `WebRoutes.Map`). `RunAsync(..., mapAfterOk: true)` is used only by Save: on Ok it clears the draft, sets
`Notices` to the presenter's notice (`RoomSaved` or `RoomNoChange`) and navigates to `_backUrl`, which `CreatorMap` reads (area, z, center) and whose
`NoticeService.Take()` shows the notice once. `#re-area` is an `<output>`. Tests: `RoomEditSectionsTests` (button order, form attribute, back
target, Ok/NoChange/Problem/Delete navigation, no editable area text input in any component). Not verified: real touch, Mongo.

**Behaviors editor (card t_970c5e48).** `Shared/BehaviorEditor.razor` (rows, catalogue, kind) is used by `RoomEdit` and `ItemTemplateEdit`; it follows the Website UI guidelines (pinned Save carries the rows; Add behavior, Remove and "Add the <hook> entry too" are full-width buttons; no Cancel; the confirmation dialog keeps its Cancel; each row and the section are `<details>`; the add choice is a native select; palette variables only; 44px targets; config fields stack and long names wrap). The catalogue is read by the presenter's load on every page open (`ListBehaviors`), so it is as fresh as the page; no separate cache. Tests: `BehaviorEditorTests` in MUD.Web.Tests (model, presenters, page renders) and `BehaviorEditorTests` in MUD.Tests (validator and the two Admin calls). The `RoomBehaviors.razor` list remains as the read-only fallback and for search entries. The text below describes the original read-only version.

**Room behaviors (card t_031d5843).** `RoomEdit.razor` shows `Shared/RoomBehaviors.razor` in a section after the form (outside it, so nothing is saved
from it). `RoomEditPresenter` exposes `Behaviors` (`BehaviorRow`: hook, module, type, priority, config pretty-printed by `PrettyJson`; text that is not
JSON is shown as it came) and `Searches` (`SearchRow`), both read-only, refilled on every load and empty when core sends none. Layout: one card per entry
at every width (an `<ol>` of `.mud-behavior`, no table), the config in a native `<details>` (collapsed, no script; the `<summary>` is 44px high), the `<pre>`
scrolls inside its own box (`max-height: 40vh`), long type names wrap. CSS in `mobile.css` under "Room behaviors", palette variables only. Tests:
`RoomBehaviorsPageTests` renders the real page with `HtmlRenderer` over `FakeCore` (order, empty state, config, search, older core, save leaves them).

## Appendix C. Player and module pages as built (card t_459edd31)

Components: `/creator/players` (`PlayerList.razor`, `?q=&sort=&page=`), `/creator/players/{NameKey}` (`PlayerEdit.razor`), `/creator/modules` (`Modules.razor`). Modules uses `CreatorOrAdmin`; the two player pages use `AdminOnly`; the shell nav now links to them.
Logic is in `PlayerListPresenter`, `PlayerEditPresenter` (editor role passed in; `PlayerRules` unchanged) and `ModulesPresenter`. Sentences are in `Messages.cs`.
Lists render a table and a stacked-card list from the same rows; CSS shows the table from 600px and the cards below (no round trip, Open question 12 option "render both, hide one").
Decisions: the module notice stays beside the refreshed list (no `NoticeService` hop, there is no navigation); Start goes straight through, Stop and Restart ask first in `ConfirmDialog`; newly retiring a character asks first (new, `Messages.RetirePlayerConfirm`); player edit keeps a local draft like the room editor (restore never takes a role or retired value the editor may not set); HTTP 403/404/503 become in-page views (7.3).
New text (not moved from Razor): `RetirePlayerConfirm`, `StopModuleConfirm`, `RestartModuleConfirm`, `PlayerDraftFound`. Not verified here: layout at 360px, touch targets, reconnect behaviour and a signed-in circuit (no core or browser in the sandbox).

## Appendix D. Terrain library pages as built (card t_9011d43a)

Components: `/creator/terrain` (`TerrainList.razor`, `?tab=&terrain=&tag=`) and `/creator/terrain/edit?kind=&id=` (`TerrainEdit.razor`). Both use `CreatorOrAdmin`; the shell Terrain link now points at them.
Logic is in `TerrainListPresenter` and `TerrainEditPresenter`; `TerrainLibrary.cs` (helpers and the error sentences) is shared with the Razor pages until cutover. Kind and id come from the query string only; the presenter has no setter for either, and an edit writes the original id, never the form's.
Lists render a table and a card list from the same rows (CSS, 600px). The three tabs are links from 600px and one `<select>` below. The terrain is one terrain-type dropdown (all areas); the earlier tick list, the "Unassigned" tab and the empty-terrains warning are gone (TERRAIN_GENERATORS.md section 18).
Decisions: Delete asks first in `ConfirmDialog` (new text `TerrainDeleteConfirm`); the editor keeps a local draft like the room and player editors (`TerrainDraftFound`); a saved new entry navigates to its edit address with the "Saved." notice via `NoticeService`; a saved edit reloads from core. HTTP 403/404/503 become in-page views (7.3).
Not verified here: layout at 360px, touch targets, reconnect behaviour and a signed-in circuit (no core, Mongo or browser in the sandbox).

## Appendix E. Cutover and verification (card t_2375c78f)

Cutover: `Pages/*.cshtml`, their `.cshtml.cs` page models and `Pages/Shared/_Layout.cshtml` are deleted; `AddRazorPages`/`MapRazorPages` are gone; `@page`
routes lost the `/next` prefix and `WebRoutes.Prefix` is `""` (`WebRoutes.Home` is `/`). The presenters sit beside their pages (4.1a; the old `MUD.Web/Pages/` folder is gone);
`FeatureInput` moved from the deleted `RoomEdit.cshtml.cs` into `RoomEditPresenter.cs` unchanged. Same URLs as before: /login, /character, /creator, /creator/map,
/creator/rooms/{key}, /creator/players[/{nameKey}], /creator/modules, /creator/terrain[/edit], /account/password, /access-denied; `POST /logout` is the minimal endpoint
(GET redirects). `scripts/deploy.sh` and the unit are unchanged (publish output contains the Fluent static assets under `wwwroot/_content`). CI needed no change (no workload).

Tests: the Razor page-model test classes (`LoginPageTests`, `LogoutPageTests`, `PasswordPageTests`, `ModulesPageTests`, `PlayerPagesTests`, `RoomEditPageTests`,
`CreatorPageTests`, `CreatorMapPageTests`, `CreatorMapColourTests`, `TerrainPagesTests`) were deleted because each has a presenter/endpoint counterpart ported earlier
(`LoginPresenterTests`, `PasswordPresenterTests`, `LogoutEndpointTests`, `ModulesPresenterTests`, `PlayerEditPresenterTests`, `RoomEditPresenterTests`,
`CreatorPresenterTests`, `CreatorMapPresenterTests`, `TerrainPresenterTests`). Parity assertions against the deleted models now pin the literal sentences. Services, rules,
layout, policy, gRPC and guard tests are untouched. A new test asserts no `.cshtml` remains and the real routes.

Measured with headless Chromium (Playwright) against the published Release build and a stand-in core on a Unix socket (no real core or Mongo; room, player and
module data were canned). Results and screenshots are attached to the PR. Not verified: a real phone, real touch gestures on the map (pinch, one-finger pan), the
core-down banner, a role lowered mid-circuit, throttled networks.

## Appendix F. Site chrome, player page and palette (card t_2e8bcd61)

**Chrome**: see 5.1 and 5.2. Files: `Components/Layout/NavShell.razor` (bar + menu), `MainLayout.razor` (no `FluentLayout`/`FluentHeader` any more), `Components/Layout/NavMenu.cs`, `wwwroot/css/mobile.css`, `wwwroot/js/app.js` (`mudMenu`).

**Player page** (`/character`, `Character.razor` + `CharacterPresenter`): the signed-in player's OWN record. It calls a new read-only Admin rpc, `GetOwnPlayer(TokenRequest) returns (OwnPlayerReply)` (`GetPlayer` is creator-only and takes a name; see ADMIN_API.md). Core picks the player from the token and the request has no name field, so no other player can be asked for. Shown, in a `FluentCard` around a definition list (one column on a phone; label/value columns from 600px): name, role, race, gender, class, current location (room key), short description, long description. Chosen from the real model: these are the fields the player edit page shows plus role and location, and all are safe for the owner. Never in the reply: password, hash, session token, inventory, retired flag (a retired player cannot be signed in), other players. Core down shows `Messages.Unavailable` (the existing core-down sentence); a refused token shows `Messages.CharacterRefused`.

**Palette** (all in `mobile.css`, defined once as custom properties; no hex outside the `:root` block): `--mud-red #931621`, `--mud-teal-dark #28464B`, `--mud-teal #326771`, `--mud-cyan #2C8C99`, `--mud-turquoise #42D9C8`. Fluent design tokens are mapped to them (`--accent-base-color`, `--accent-fill-*`, `--accent-foreground-*`, `--focus-stroke-*`, `--error`). Roles: top bar and menu `--mud-teal-dark` with white text, menu hover `--mud-teal`, focus ring turquoise on the dark bar and menu (dark ring with turquoise halo on light surfaces), destructive buttons, errors and the regen warning `--mud-red`, links and primary buttons the darkened cyan below, page background `#F4F7F8`, body text `#1B2B2E`. Map terrain colours (from the legends) are untouched. Dark mode is out of scope.

**Contrast** (WCAG 2.x, checked by script and pinned in `SiteChromeMarkupTests`). Two palette colours fail on their own, so shades are used:
- Raw cyan `#2C8C99` is 3.95:1 on white, below 4.5:1 for text and for white-on-cyan buttons. Links, primary buttons and the accent use `--mud-cyan-ink #216E79` (5.88:1 on white, 5.46:1 on the page) and `--mud-cyan-deep #1B5C66` for hover (7.04:1). Raw cyan stays defined but is not used for text or fills.
- Raw turquoise `#42D9C8` is 1.75:1 on white, so it is not a focus ring on light surfaces; there the ring is `--mud-teal-dark` (10.16:1) with a turquoise halo. On the dark bar and menu turquoise is 5.80:1 and is used directly.
- The border colour is the shade `#6F878C` (3.53:1 on the page, 3.80:1 on white; UI components need 3:1).

| Pair | Ratio | Needs |
|---|---|---|
| white on `#28464B` (bar, menu) | 10.16 | 4.5 |
| white on `#326771` (menu hover) | 6.34 | 4.5 |
| `#42D9C8` on `#28464B` (name hover, focus) | 5.80 | 4.5 |
| `#216E79` on white / on `#F4F7F8` (links, primary fill) | 5.88 / 5.46 | 4.5 |
| `#1B5C66` on `#F4F7F8` (link hover) | 7.04 | 4.5 |
| white on `#1B5C66` (primary hover) | 7.58 | 4.5 |
| white on `#931621` (danger button) | 8.83 | 4.5 |
| `#931621` on `#F4F7F8` / white (errors) | 8.21 / 8.83 | 4.5 |
| `#1B2B2E` on `#F4F7F8` / white (body) | 13.63 / 14.67 | 4.5 |
| `#4A5A5E` on `#F4F7F8` / white (hints, card labels) | 6.69 / 7.20 | 4.5 |
| `#1B2B2E` on `#FFF4CE` (warning band) | 13.33 | 4.5 |
| `#0E700E` on `#F4F7F8` (ok text) | 5.84 | 4.5 |
| `#28464B` on `#42D9C8` | 5.80 | 4.5 |
| `#28464B` on white (focus ring) | 10.16 | 3 |
| `#6F878C` on `#F4F7F8` / white (control border) | 3.53 / 3.80 | 3 |

### Theme foundation (restyle card 1 of 4; style guide in `specs/STYLE_GUIDE.md`)

The original palette variables above are kept with their names and values (page rules may use the new ones). Added in `:root`, once, in `mobile.css` (still one file): `--mud-parchment-light #F6F8F8`, `--mud-parchment-mid #E8ECEC`, `--mud-parchment-dark #E0E5E6` (cool gray-beige; `--mud-surface` and `--mud-page` and `--mud-hover` now point at them; the old `#FFFFFF` / `#F4F7F8` / `#E6EEF0`), `--mud-stone #2A3238`, `--mud-stone-light #46535B`, `--mud-stone-deep #1D2328`, `--mud-silver #B9C3C8`, `--mud-steel #6E7D86`, `--mud-gold #8A6E2F`, `--mud-gold-light #B79B5A`, `--mud-link #1A3D8F`, `--mud-link-visited #40308A`, `--mud-link-hover #10286A`, the bevel colours, `--mud-rule`, `--mud-serif`, and the two texture assets `--mud-grain` and `--mud-gem` (inline SVG data URIs). `--mud-text-soft` went from `#4A5A5E` to `#415156` so hints keep 6.5:1 on the darkest parchment. A comment block in `:root` maps them to the guide's six palette entries. Links are deep blue and underlined (`:where(a):link/:visited/:hover`, specificity of a pseudo-class, so buttons, drawer and bar keep their own light colours). Primary buttons are a deep teal gradient with a silver edge; secondary buttons stay parchment. Ornament classes `.mud-orn-*` are defined once and unused by pages until cards 2 and 3. `prefers-contrast: more` removes the grain and the page gradient; the textures are static, so reduced motion needs nothing extra. `ThemeContrastTests` reads the variables from the CSS and fails under 4.5:1 (text) or 3:1 (UI), including text on the darkest grain pixel.

| Pair (text on surface) | On `#F6F8F8` / `#E8ECEC` / `#E0E5E6` | Needs |
|---|---|---|
| `#1B2B2E` body | 13.76 / 12.32 / 11.54 | 4.5 |
| `#415156` hints | 7.77 / 6.96 / 6.51 | 4.5 |
| `#1A3D8F` link | 9.35 / 8.37 / 7.84 | 4.5 |
| `#40308A` visited | 9.81 / 8.79 / 8.23 | 4.5 |
| `#10286A` hover | 12.85 / 11.50 / 10.77 | 4.5 |
| `#216E79` cyan-ink (summaries, labels) | 5.52 / 4.94 / 4.63 | 4.5 |
| `#931621` error | 8.29 / 7.42 / 6.95 | 4.5 |
| `#0E700E` ok | 5.89 / 5.28 / 4.94 | 4.5 |
| `#28464B` teal-dark | 9.53 / 8.53 / 7.99 | 4.5 (3 as focus ring) |
| `#8A6E2F` gold trim | 4.53 / 4.05 / - | 3 (UI) |
| `#6F878C` control border | 3.57 / 3.20 / - | 3 (UI) |

| Pair (light on dark) | Ratio | Needs |
|---|---|---|
| white on `#2A3238` / `#46535B` stone | 13.03 / 7.93 | 4.5 |
| white on `#326771` / `#28464B` (primary button ends) | 6.34 / 10.16 | 4.5 |
| `#B9C3C8` silver on `#2A3238` / `#28464B` | 7.26 / 5.66 | 4.5 |
| `#B79B5A` gold-light on `#2A3238` | 4.87 | 4.5 |
| `#42D9C8` focus ring on `#28464B` / `#2A3238` | 5.80 / 7.44 | 3 |

Not part of the series' rules but noted: the warning band keeps its original yellow (`--mud-warn-bg`, a status colour, not a page colour).

**Verified** with headless Chromium (Playwright) at 360x640, 768x1024 and 1280x800 against a stand-in core (canned data, no Mongo): anonymous bar (title only), player and creator menus (links as above), 44x44 button, aria-expanded, focus into the menu and back to the button on Escape and backdrop, Tab and Shift+Tab trapped, link click closes and navigates, log-out form is a POST with a token, no horizontal scroll, a 48-character name truncates with an ellipsis. **Not verified**: a real phone and touch, a screen reader, a real core and Mongo, the visual result of every other page under the new palette beyond the character page and the menu, and the Fluent components' own colours (the pages still use the plain `mud-*` controls; only `FluentCard` is new).

## Static assets: versioned URLs, revalidation, CSS-free map (card t_80e9aaed)

Bug: after a deploy a phone kept its old `css/mobile.css` (the file had no `Cache-Control`, so the browser cached it heuristically from `Last-Modified`) and rendered the new map SVG with no arrow rules: SVG's default fill painted every `<circle class="mud-arrow-hit">` as a solid black disc over the (also black) glyph.
- **Versioned URLs**: `Services/AssetVersions` (singleton, built from `WebRootFileProvider`) returns `css/mobile.css?v=<first 12 hex of SHA-256 of the file>`; each hash is computed once per process, a missing file gets the bare URL. Used for `css/mobile.css` and `js/app.js` (`Components/App.razor`), `img/planar-realms-logo.png` (`NavShell.razor`) and the dynamic `import()` of `js/roommap.js` (`RoomMap.razor`, `RootedUrl`). A deploy that changes a file changes its URL.
- **Revalidation**: `UseStaticFiles(new StaticFileOptions { OnPrepareResponse = AssetVersions.PrepareResponse })` sends `Cache-Control: no-cache` on every static file (the ETag makes the revalidation a 304), except paths under `/_framework` (fingerprinted by Blazor, left as it is). Fluent's `_content/...` files also revalidate; they are small and compressed.
- **Enhanced navigation**: `App.razor` is rendered only on a full page load; Blazor's enhanced navigation merges `<head>` by element, so a link whose `href` (with `?v=`) changed is replaced, an unchanged one is kept. No old stylesheet link survives a changed hash.
- **CSS-free fallbacks** in `RoomMap.razor`: arrow circles carry `fill="transparent" stroke="none"`, ghost link rect `fill="transparent"`, arrow glyph `<text>` has `fill="currentColor" font-weight="700"`, and each arrow group has an inline `style="color:#1B2B2E"` (black) or `#7A8C90` (gray), the values of `--mud-text` and `--mud-muted`. With no stylesheet the glyphs are readable and the hit areas invisible. `mobile.css` still refines them (hit radius from `--map-hit`, hover, focus) and now sets `text-decoration: none` on `.mud-arrow` (the glyphs inherited the underline from `.mud-map a`).
- Tests: `StaticAssetTests.cs` (URL changes with content, stable otherwise, real files hashed; `Cache-Control: no-cache` and 304 on `/css/mobile.css`; rendered attributes with no stylesheet).
- Verified in headless Chromium at 360px with `E2E_PHASES=mapcss scripts/e2e/run.sh` (map zoomed onto one room): styled and empty-stylesheet maps both show the 8 compass glyphs (black where an exit exists, gray otherwise, x where a room can be wired), up arrow top-left and down arrow bottom-right inside the square, no black discs; the old markup (attributes stripped) with an empty stylesheet reproduces the owner's eight black discs.

## Response compression (first-load size)

`MUD.Web/Services/CompressionSetup.cs`: Brotli and gzip (Fastest level), only for `text/css`, `text/javascript`, `application/javascript`, `application/x-javascript` and `image/svg+xml`, so `blazor.web.js`, Fluent's `lib.module.js`/css and `css/mobile.css`/`js/app.js` are compressed. HTML and JSON are deliberately not in the list (the page HTML carries the antiforgery request token, `/_blazor/negotiate` a connection token: BREACH). `EnableForHttps` is false: the site binds plain http on 127.0.0.1; a TLS proxy in front would see plain http from us. The circuit WebSocket is unaffected.
Measured (published, curl, page plus referenced css/js, interactive pages also load Fluent `lib.module.js`, 395 KB raw, about 112 KB gzip-1, not counted below): /login 210,438 B before, 73,479 B after (`curl --compressed`); /creator 211,402 B before, 74,463 B after. The Fluent package ships no fonts or icons (only reboot.css, a 104 KB bundle css, lib.module.js and per-component js), so nothing was trimmed.

## Appendix F. End-to-end verification against a real core and Mongo (card t_a4fd23b9)

Repeatable script: `scripts/e2e/run.sh` (with `core.sh`, `gen_rooms.py`, `driver.mjs`). It touches nothing live: `mongod` on spare port 27391 with a temp dbpath and
a random database name (`e2e_<hex>`), `MUD.Main` with `MUD_RUN_DIRECTORY` and `MUD_FRONTEND_TOKEN_FILE` in a temp directory, the website on 5391, a telnet host on 7691 (only to run
`genmap`/`import` once), and a TCP proxy on 5392 that the driver severs. It refuses 27017, 5080 and 7680. Two creator accounts are seeded with `scripts/seed-admin.sh` and random passwords
that live only in the environment of the run (never printed, never written to the report or the repo). The output (`scripts/e2e/out/report.md` plus PNGs at 1280x800 and 360x640) is git-ignored.
Needs the .NET 8 SDK, `mongod` and a mongo shell, `python3`, and node with the `playwright` package and a Chromium (`E2E_NODE_MODULES`). Run: `bash scripts/e2e/run.sh` (about 4 minutes; `E2E_KEEP=1 E2E_SKIP_BUILD=1` to reuse a build).

Steps (each at desktop and, where it applies, 360px, with a screenshot, and a 360px horizontal-overflow check): login; character page; create room; room edit save (checked after reload); update and regen
on a generated room; map view (48 room links); player list; player edit save; modules page; terrain create, edit (checked after reload) and delete; password change and back; logout (`/character` then redirects
to `/login`). Then: a severed circuit on the create-room form (banner shows, Save disabled, same circuit resumes with all three typed fields intact, Save works afterwards); a role lowered mid-circuit by an admin; core stopped
mid-session.

First run on `hermes` at 480d55b: 44 PASS, 1 GAP, 0 FAIL (the first draft of the script had five failing steps; all were wrong selectors or wrong expectations in the script, none was a site bug).
Results worth knowing:

- Role lowered mid-circuit is honoured: a stale circuit that tries to open another player's editor gets "You are not allowed to make that change to this player." (core re-checks), and within the 30 s revalidation the user is signed out to the login page.
  The user ended on the login page rather than on a page with reduced navigation. Whether core ends the session on a role change or revalidation signs the user out was not isolated. A fresh login as the plain player is refused the creator pages.
- Forced disconnect keeps the circuit: the retained circuit resumes (retention is 20 minutes), input is intact, mutating buttons are disabled while the banner shows. The *rejected* path (circuit evicted) and the local draft restore were not exercised.
- **GAP: no shared core-down banner.** 3.1 and 7.2 say a shell banner is shown while core is unavailable. None exists: with core stopped, the idle signed-in page shows nothing; only an action that calls core shows "The game is not reachable right now. Please try again later."
  The user is correctly not signed out while core is away, and after core restarts the outcome varied between runs (one run found the page still on `/character`, a re-run found it on `/login`); whether the old session is ended after a core restart was not established (the step now waits 40 s and records what it sees). Backlog card filed.
- Modules page: no module executables were published in the run, so it showed "No modules found"; start/stop/restart were not exercised.

Not verified: a real phone and touch gestures, throttled networks, HTTPS or a reverse proxy, module start/stop/restart, the rejected-circuit banner and draft restore, concurrent users, the `[!]` Gen "needs update" path with a changed library template.

## Appendix F. Areas page and area dropdowns as built (card t_85cba74a)

Components: `/creator/areas` (`AreaList.razor`, `AreaListPresenter`), a new page with no Razor Pages original. Policy `CreatorOrAdmin`; the shell's Creator section gets an Areas link after Terrain. Backend and rules: `specs/ADMIN_API.md` "Areas"; page behaviour: `specs/WEB.md` "Areas page".
The list renders a table and a card list from the same rows (CSS, 600px, as the terrain list). New and Edit share one inline form (`#ar-id`, `#ar-name`, `#ar-desc`); the edit form's id is read-only and the presenter writes the original id. Delete asks first in `ConfirmDialog`; core's refusal (rooms still use the area, with the count) is shown as the error and the row stays. Buttons carry `data-mutating` like the other list pages, so the reconnect guard disables them.
Every area text box is now a real `<select>` fed by `ListAreas`: Create room `#cr-area` (placed before the local key `#cr-key`), Move room `#re-newarea` (preselected to the room's current area), and the map's `#map-area` (area records plus any room area without a record, so empty areas appear). Option text is "prefix - Name". Choosing an area shows its prefix as fixed text before the local key input (`#cr-prefix`, `#re-newprefix`; `aria-hidden` on the text, the input points at it with `aria-describedby`), so "key prefix = area" holds by construction; it is empty until an area is chosen or when the room's own area has no record (placeholder option "(choose an area)"). `#re-area` is read-only plain text (an `<output>`). `.mud-keyrow` / `.mud-keyprefix` in `mobile.css` lay the prefix and input out in one row (palette variables only; the prefix wraps rather than scrolling at 360px).
`IRoomCreationService.ListAreasAsync` and `RoomEditPresenter.GetAreasAsync` now return `AreaRecord`s (they returned prefixes derived from `ListRooms`); they answer empty when core cannot, so the dropdown is then just the placeholder.
Not verified here: layout at 360px and touch targets in a real browser, and the screen-reader reading order of the prefix and input (no browser in the run); the rendered HTML is asserted in `AreaWebTests`.

### Area dropdown defaults (card t_c6f167bd)

The area `default` always exists (`specs/ROOM_FILES.md` 4.1). Where a page needs an area and no link or query string supplied one, that
dropdown starts on `default`: Create room (`#cr-area`, `CreatorPresenter.Prefill`), New item template (`#it-area`,
`ItemTemplateEditPresenter.LoadAsync`), the terrain library page (`#tl-area`, `TerrainListPresenter.LoadAsync`) and a new terrain entry
(`#te-area`, `TerrainEditPresenter`), which also drives the new terrain type form. A prefilled link (the World page's arrows, `?area=`)
still wins; an explicit but unknown `?area=` does not fall back to `default`. When the record does not exist (core predates it) nothing is
preselected, as before. The dropdowns are otherwise unchanged. Tests: `DefaultAreaPreselectTests` in `MUD.Web.Tests/AreaWebTests.cs`.

## Appendix G. Item template pages as built (card t_ae0cd319)

Components: `/creator/items` (`ItemTemplateList.razor`, `ItemTemplateListPresenter`) and `/creator/items/edit` (`ItemTemplateEdit.razor`,
`ItemTemplateEditPresenter`), new pages with no Razor Pages original. Policy `CreatorOrAdmin`; the shell's Creator section gets an Items link after Areas
(`WebRoutes.ItemTemplates`, `ItemTemplateEdit(id, area)`). Backend: `specs/ADMIN_API.md` "Item templates"; page behaviour: `specs/WEB.md` "Item templates
pages"; the entity: `specs/ITEM_TEMPLATES.md`.

The list groups the templates by area in native `<details>` elements (no script; the `.mud-collapse` 44px summary holds the area name, prefix and a
count). The filter is a `LiveFilter` (no form, no button) that sets `ItemTemplateListPresenter.Filter` once the typed value settles; there is no round trip to core for it. The edit page's id and area
come from the query string only; a new template composes its id from the `#it-area` dropdown and the local key (`.mud-keyrow`, as Create room does), an
existing one writes its original id and area (neither has a setter the form can reach). The presenter checks only that JSON text parses as an object
(`ItemTemplateWords.CheckJsonObject`); core validates everything else. Component data and behavior configs are shown indented and sent as typed (core
re-serialises them compactly). No draft storage (the terrain editor's `DraftStore`) is used here.

**Coins (card t_8d248a2b): the kind select ends with Coins, which shows a `#it-coins-section` with a number input `#it-count` (min 1, sent as `count`; no denomination: there is one kind of coin).**

**Kind (card t_76ede07d, specs/ITEM_KINDS.md; revised 2026-12-15 by card t_df22b3a7: the list is Plain item / Food / Wand / Weapon / Shield / Torch / Armor / Clothing / Pouch / Knapsack, "Holdable item" is gone, and Pouch and Knapsack show a required capacity).** The edit page has an always open `<details id="it-kind-section" class="mud-section mud-collapse">` "Kind"
(arrow at the left) before Equipment: `#it-kind` (native select: Plain item / Food / Wand / Weapon / Shield / Torch / Armor / Clothing / Pouch / Knapsack, every row a concrete class and no checklist of capabilities; the one list is
`ItemKindChoice.All`, which also says which fields each kind owns) and, for Food and Wand only, `#it-uses` and `#it-maxuses` (number inputs, min 0, step 1,
`inputmode="numeric"`, full width) with a hint that an effect is added as a behavior on the `item.used` hook (`item.used` is also in
`ItemTemplateEditPresenter.KnownHooks`). The page shows only the sections of the chosen kind and the presenter sends only what the kind owns (the rest is not
sent, so core stores none of it): Equipment always has `#it-weight`; `#it-hands` (native select: One-handed / Two-handed) for Weapon and Wand (choosing
one of them gives One-handed; a Shield and a Torch are always one hand and show none); `#it-slots` for Armor, Clothing and Knapsack; `#it-capacity` (number
input, min 1, step 1, required, full width, units of 0.1 oz, with the live hint `#it-capacity-calc` in pounds and ounces like the weight) for Pouch and Knapsack,
sent as `capacity` and shown in Equipment right after the weight; the Armor section for Armor; the Weapon wounds
section (with the `#it-polearm` checkbox "Polearm (needs two hands)" and `#it-damage`, a native select of the stored skill keys with "Not set") for Weapon. There is no Wearable checkbox: Armor,
Clothing and Knapsack are worn; a Pouch is carried, not worn. **Changing the kind of a stored template** keeps the shared fields (descriptions, weight, behaviors) and, when the form still holds fields the
new kind does not own, shows a plain sentence `p#it-kind-note` ("Saving this template as clothing keeps its weight and descriptions and drops the fields that kind
does not own: armor value and covered body parts.") before saving; there is no confirmation dialog. Before sending, the presenter applies core's rules and shows
`Kind: ...`, `Uses: ...`, `Maximum uses: ...`, `Damage: ...`, `Hands: ...`, `Capacity: ...` (a container with no capacity or 0 is refused with "a pouch or knapsack needs a capacity above 0 (units of 0.1 oz); a capacity of 0 holds nothing."; the Equipment section opens to show it) next to the fields (a field the kind does not own is not judged);
core's `FieldError`s for the same fields are shown the same way. The list shows the kind as plain text in the card's facts (`Kind`, no badge;
`ItemTemplateListPresenter.KindText`). Asserted in `ItemTemplateKindTests`, `ItemTemplateEquipmentTests` and `ItemTemplatePageRenderTests`.

**Equipment (card t_960a360e).** The edit page has one `<details id="it-equipment" class="mud-section mud-collapse">` section "Equipment" (arrow at the left,
closed unless weight, a held kind's hands or worn slots are set or one of its problems is listed): `#it-weight` (number, min 0, max 32767, step 1) with a live hint
`#it-weight-calc` (`= 4 oz`, `= 2 lb 3 oz` above 16 oz, `= 0 oz` for none; `ItemWeight`, a value type holding the 0.1 oz unit), `#it-hands` (see Kind) and, for a
worn kind, `#it-slots` (textarea, one slot per line) with
the slot names other wearable templates use listed under it (`#it-slots-known`, read from the `ListItemTemplates` call the page makes anyway; a failure means
no suggestions; there is no `<datalist>` because a textarea cannot take one). Before sending, the presenter applies the same rules as core and shows the
problem as `Weight: ...`, `Hands: ...` or `Slots: ...`; core's `FieldError`s for the same fields are shown the same way.
The list shows `ItemTemplateListPresenter.EquipmentLine` ("Weight 4 oz; one-handed; worn on torso armor, arms") in a muted `p.mud-equipline` when any is set.
Not verified here: the layout at 360px and touch targets in a real browser.

**Armor and weapon wounds (card t_417f0a4b).** `ItemTemplateEdit` also injects `IWoundTypeClient` (the presenter reads the wound library with `ListWoundTypes`; a
failure leaves the type selects with only the types already on bands). After Equipment: for the Armor kind, a collapsible
`<details id="it-armor-section">` "Armor" (open when an armor value or a cover is set or a problem is listed) with `#it-armor` (number, min 0, step 1) and a
`fieldset#it-covers` of eight `.mud-check` checkboxes `#it-covers-<part>` (spaces become `-`, so `#it-covers-left-arm`). Then, for the Weapon kind only,
`<details id="it-wounds-section">` "Weapon wounds (N)" (open when it has bands or a problem is listed; it holds `#it-polearm` and `#it-damage` above the rows): one `.mud-row-card` per band, fields stacked one per
line (`.mud-field`: `#it-wound-<n>-part` native select `any` plus the eight parts, `#it-wound-<n>-first` and `-last` number inputs 0..100, `#it-wound-<n>-wound`
native select of the library), a full width danger button `#it-wound-<n>-remove` and, under the rows, a full width `#it-wound-add`. A row with a problem has
`.mud-bh-bad` and `p.mud-error#it-wound-<n>-problem`. Before sending, the presenter applies the rules of core (armor whole number 0 or more; each cover one of
the eight names, no repeats; band part is `any` or one of the eight, rolls whole numbers 0..100, first not above last) and shows `Armor: ...`, `Covers: ...`,
`Wound band N: ...` (also in the list at the top); core's `Armor`, `Covers` and `WoundBands` field errors are shown the same way. No new CSS: the rows reuse
`.mud-row-card`, `.mud-field`, `.mud-check`, `.mud-btn-block` and the shared 44px control rule. Asserted in `ItemTemplateWoundsTests` (presenter) and
`ItemTemplatePageRenderTests` (markup, and the stylesheet rules that give 44px targets and stacked full width fields). Not verified here: the layout at 360px
and touch targets in a real browser (the phone rules are asserted on the markup and the CSS rules, not measured).

The item template page keeps no browser draft, so there is no draft format to extend.

Not verified here: layout at 360px and touch targets in a real browser (none in the run); the rendered HTML is asserted in `ItemTemplateWebTests`.

## Appendix H. Room key autocomplete as built (card t_6241b5a2)

One shared component, `Components/Shared/RoomKeyInput.razor`, is used for every FULL room key input: the exit target in `ExitRows.razor` (Create and Room edit, `Existing` mode) and the Create room key `#cr-key` (`New` mode, after the fixed area prefix). Grep of all components, query strings and filter boxes found no other place that takes a room key: `?area=`/`?z=` on the map, `?id=`/`?kind=`/`?terrain=`/`?tag=`/`?q=` are not room keys, the room route `{Key}` is only ever reached from links, and the Move room `#re-newlocal` is the local part of a NEW key, so it stays a plain input with the chosen area prefix beside it (`#re-newprefix`). Add the component to any future room key field.
- **Matching** (`Services/RoomKeyMatcher`, plain class): case-insensitive contains on the key or on the short description; rank 0 key starts with the text, 1 key contains it, 2 short description only; ties by shorter key then ordinal; at most 8 results; blank text matches nothing (the list opens from the first typed character). `Scope` (New mode) limits to rooms under the chosen area and matches the typed local part.
- **Behaviour** (`Services/RoomKeyCombo`, plain class, no markup): ArrowDown/ArrowUp move the highlight (wrap; ArrowDown reopens a closed list), Enter picks the highlighted row, Escape closes, a tap picks a row. Enter with no highlighted row keeps the typed key and the form's own Enter handling runs as before. `Existing` mode shows "No room has this key." on blur and on Enter without a choice (not while typing, not before the room list is known, not for an empty field); core still validates on save, and the "Save exits to rooms that do not exist" checkbox stays the explicit override. `New` mode never forces a choice: rows are only a duplicate warning and "A room with this key already exists." shows when the typed key is taken.
- **Markup**: `input role=combobox` with `aria-expanded`, `aria-controls`, `aria-activedescendant`, `aria-autocomplete=list`, `aria-haspopup=listbox`; `ul role=listbox` of `li role=option` rows (key, short description, area); a polite live region says "N matching rooms". No `<datalist>`. The list is in the page flow (not a floating layer), rows are 44px, key/short/area stack so nothing scrolls sideways at 360px, and the on-screen keyboard pushes the form instead of covering the list. `mousedown` on a row is default-prevented so a tap does not blur the input before the click lands.
- **Data**: `Services/RoomDirectory` (scoped per circuit) calls `ListRooms` once and every key input on the page shares it; Creator and RoomEdit call `Invalidate()` when they load so the list is fresh per page visit. Typing never calls core; filtering runs on the server in the circuit (one Blazor event per key, no debounce). A failed load is not cached and gives "unknown" (no unknown-key message). Weight: `ListRooms` returns full `RoomDetail` messages (descriptions, exits, features), so the cost grows with the world; the live world has a handful of rooms, and no paging was added. If a world grows to thousands of rooms, a slim key/short/area rpc is the next step (admin.proto change, out of this card).
- **Draft saves** for the exit target and the create key happen when a row is picked or the field is left, not per keystroke.
- **Tests**: `MUD.Web.Tests/RoomKeyCompleteTests.cs` (matcher, combo, directory, rendered ARIA, exit rows, source guards). Not verified here: touch behaviour, the on-screen keyboard and the 360px layout on a real phone (Appendix A).

- **Link Adjacent Rooms (card t_4b8a797c).** `Services/AdjacentRoomLinker.Plan` is the pure rule (8 compass directions at the same Z; **up and down are intentionally excluded**); `RoomEditPresenter.LinkAdjacent` appends the result to `Exits` (the list `ExitRows` edits) and `RoomEdit.LinkAdjacentAsync` marks the rows through `ExitRows.Marked` ("New, not saved yet") and fills an `aria-live` status line. **The click writes nothing**: no confirm, no new rpc, no `UpdateRoom`; Save sends the previous exits plus the added ones through the normal path. Rooms come from `RoomDirectory`. The draft store applies as for any exit edit (draft saved on click, removed on a successful Save). The button is local-only, so it carries no `mud-save` marker (listed in `ReconnectGuardTests.LocalOnly`). Tests: `LinkAdjacentTests` (rule, presenter, page with a fake client that records zero writes on click, Save sends exactly previous plus added, second click adds nothing). Not verified: a real browser or the 360px layout.

### Map lines card: line ends, no duplicate arrows, linking gray arrows

Revises the arrows card (behaviour in WEB.md, Room map). Verified in headless Chromium with the real `mobile.css` and `roommap.js` on the server-rendered map (`RoomMap` component output): at 360px and 1280px no JavaScript error and no horizontal overflow beyond 2px (the page's own margin, as before); a pointer press on a line end zone followed by a 12px drag fires NO click, a plain press and release fires exactly that zone's action; a zone measures 44 CSS px across the line. Not verified: real touch hardware (only synthetic mouse pointers), and anything against a real core or Mongo (the write path is tested with the fake client).

### Live filters (card t_ee37d8a6)

Every filter box on the site applies as you type. Grep of all components (`type="search"`, `filter`, `name_filter`, `@bind` and `@oninput` on list-narrowing fields) found three: `PlayerList` (`#pl-q`), `ItemTemplateList` (`#it-filter`) and `TerrainList` (`#tl-terrain`, `#tl-tag`). `AreaList`, `Modules` and the map have no text filter; the room key autocomplete (`RoomKeyInput`) was already live. The form and the Filter button are gone from all three; Enter in the box does nothing (there is no form to submit).

- **Component**: `Components/Shared/LiveFilter.razor` (parameters `Id`, `Label`, `Value`, `Apply`, `ResultText`, `Hint`, `MaxLength`, `ListId`). Rules are in the plain class `Services/LiveFilterRunner.cs` (tested with a fake clock): `Input(text)` restarts a 250 ms quiet period; when it settles `Apply(text, token)` runs once. `Apply` returns the action that publishes the result; the runner runs it only if no newer input arrived (a late reply is dropped, and the older request's `CancellationToken` is cancelled the moment a newer input starts), so requests never pile up. `Busy` shows a small "Searching..." text; `Immediate` (the clear button) skips the delay.
- **Focus and keyboard**: the `<input>` is never re-rendered with a different `value` while the user types (the attribute changes only when the page or Clear sets the box from outside, through `mudLive.set` in `app.js`), no navigation recreates it, so focus, caret and the phone keyboard stay. A change of `Value` from outside (link, back button) replaces the box unless a keystroke is pending. The text is trimmed and cut to `MaxLength` (64 for players, `PlayerListPresenter.MaxFilterLength`; 100 elsewhere, as before). The input keeps the shared 44px control height and 16px text; the clear button (`&times;`, 44px) sits beside it and the row is `min-width:0`, so no sideways scroll at 360px.
- **Result count**: `<span role="status" aria-live="polite">` under the box: "12 players", "3 item templates", "5 entries" (`LiveFilterRunner.Count`).
- **URL**: the address stays the state of the page. After a settled value the page calls `NavigateTo(url, new NavigationOptions { ReplaceHistoryEntry = true })`, so there is no history entry per keystroke; `LiveUrlEchoes` remembers that address so the navigation coming back into `OnParametersSetAsync` does not load a second time (any other navigation, e.g. a link or Back, loads as before). Deep links are unchanged: players `?q=&sort=&page=` (`sort=asc|desc`), terrain `?area=&terrain=&tab=&q=&tag=` (reworked by card t_982e2ecd); reloading with the values in the address pre-fills the box and applies it. Items takes only `?area=` (the areas hub link), not the filter text.
- **Players** (server side): the settled value calls `ListPlayers` once with page 1 and the current sort (a text change resets paging; Previous / Next and the sort link keep the text through `UrlFor`). On a core error the old list stays and the fixed message (from `PlayerListPresenter`) is shown; the address is not rewritten; the next good value clears it.
- **Item templates and terrain lists** (client side): the data is already loaded, so a settled value only narrows it (`ItemTemplateListPresenter.Filter`, `TerrainListPresenter.ApplyFilters`); no rpc. The terrain page is otherwise unchanged (later work reuses `LiveFilter` there).
- **Tests**: `MUD.Web.Tests/LiveFilterTests.cs`: runner (debounce, one call for many keystrokes, late reply dropped, older request cancelled, immediate clear, failure, cancel), per-page behaviour (applies without a submit, paging reset, sort kept, error keeps the list, URL echo, deep link pre-fill), and markup checks that no component has a form-submit filter, a `type="search"` box or a Filter button outside `LiveFilter`. **Not verified**: a real browser and phone (focus and caret through re-render, the keyboard, 44px, 360px width), the `mudLive.set` JS call, and a real core. These follow from the markup and CSS but were not run in a browser here.

### Terrain pages by area and terrain type; areas as a hub (card t_982e2ecd)

Behaviour is in `specs/WEB.md` "Terrain library pages" and "Areas page"; this is how it is built.

- `/creator/terrain` (`TerrainList.razor`, `TerrainListPresenter`): query `?area=&terrain=&tab=&q=&tag=` is the only state. Two native selects stacked in `.mud-scope` (`#tl-area`, then `#tl-terrain`; `min-height: var(--mud-hit)`). The presenter keeps the invariant "terrain belongs to area": an unknown area is no area, a terrain outside the area becomes the first terrain type of the area. Choosing an area navigates to `AreaUrl` (no terrain), choosing a terrain or a tab navigates to `ListUrl`. Loads per page view: `ListAreas`, `ListTerrainTypes(area)`, and `ListFragments`/`ListFeatureTemplates`/`ListNeighborPhrases` with the terrain filter (so each tab count is exact); text and tag filters narrow the loaded lists in the browser through the shared `LiveFilter` (`ApplyFilters`; replace-history URL write; `LiveUrlEchoes`; no rpc).
- Terrain types are managed on the same page: `TerrainTypeForm.razor` (shared component, state in the presenter), `CreateTerrainType` (`<area>.<local>`), `UpdateTerrainType` (name and description; writes the chosen id), `DeleteTerrainType` behind `ConfirmDialog`; core's refusal message is shown as the error unchanged. Optional suggestions come from `ListTerrainColors` (legend names of the map whose name is the area prefix) in a `<datalist>`; a failure of that call means no suggestions.
- `/creator/terrain/edit` (`TerrainEdit.razor`, `TerrainEditPresenter`): `#te-area` then `#te-terrain`; a phrase's `#te-neighbor` is a select of the same area's terrain types. `?area=&terrain=` only pre-fill a new entry (`PrefillArea`/`PrefillTerrain`); the draft (`TerrainDraft`) now also stores the area. A stored terrain or neighbour that is not among the choices renders as an extra option "(missing: <id>)" and `SaveAsync` returns `Invalid` with a fixed sentence without calling core. The `terrains` multi-select, `mud-terrain-list` CSS, `KnownTerrains`, the empty-list warning and the free-text terrain filter are removed (a test greps for them).
- `/creator/areas` (`AreaList.razor`, `AreaListPresenter`): the hub row/card adds a "Contains" cell: links with counts for rooms, terrain types and item templates (`.mud-arealinks`, stacked on a phone). Counts come from `AreaRecord.RoomCount`, `ListTerrainTypes` and `ListItemTemplates`, grouped by area in the presenter; a failing list shows "?". `/creator/items` gains `?area=` (`ItemTemplateListPresenter.AreaFilter`).
- NPC templates: `/creator/npcs` (`NpcTemplateList.razor`, `NpcTemplateListPresenter`), `WebRoutes.NpcTemplates`; Edit and New links to `/creator/npcs/edit` (`NpcTemplateEdit.razor`, `NpcTemplateEditPresenter`, `WebRoutes.NpcTemplateEdit`), no `LiveFilter`, no delete. The areas hub gets a fourth link and count (`AreaListPresenter.NpcTemplatesIn`, from `ListNpcTemplates`; "?" when the list fails) that goes to `/creator/npcs`. Menu item "NPC templates". Not verified here: layout at 360px in a real browser; the rendered HTML is asserted in `NpcTemplateWebTests`.
- Tests: `BlazorTerrainTests.cs`, `TerrainHierarchyPageTests.cs`, `LiveFilterTests.cs` (terrain cases updated to the new ids and addresses).

## Appendix G. World rename, Areas menu section and area pages as built (card t_84870f86)

Files: `NavMenu.cs` (`SectionsFor`, `AreaEntries` (one `Href` per area, the edit-area page), `Locate`), `AreaNavService` (no expanded state), `AreaContentsPresenter` (the groups of the edit-area page), `NavShell.razor` (Areas section), `AreaNew.razor`, `AreaEdit.razor`, `AreaFormPresenter`, `AreaScope` + `AreaScopeLine.razor` (the "Area: <name>" line / "Unknown area"), `TerrainTypeList.razor` + presenter, `SeedMapList.razor`, `SeedMapEdit.razor` and their presenters (`SeedMapListPresenter`, `SeedMapEditPresenter`; the stub is replaced), `LegacyRedirects`, `WebRoutes` (`World`, `WorldExport`, `LegacyMap`, `AreaNew`, `AreaEdit()`, `TerrainTypes`, `SeedMaps`, `NpcTemplatesFor`, `TerrainNewTypeFor`). `WebRoutes.Map*` became `World*`. CSS: the "Areas section of the pull-out menu" block of `mobile.css` (palette variables only).

Not verified by a real device: touch and screen readers. The focus trap and the menu behaviour are covered by markup and unit tests; see the PR for what was checked in a browser.

### Area links and the edit-area page (card t_de7ab2eb; replaces the per-area disclosures)

- The side menu has no disclosure: each area is one link to `/creator/areas/edit?id=`. `AreaNavLink`, `NavMenu.AreaLinks`, `NavMenu.IsCurrent`, `AreaNavService.IsExpanded/Toggle/Expand` and the `.mud-nav-areabtn/-arrow/-arealinks` CSS were removed.
- Edit-area page (`AreaEdit.razor`, `AreaContentsPresenter`): under the name and description form, five collapsed `<details class="mud-section mud-collapse mud-itemgroup" id="ar-g-<id>">` groups (arrow at the left, count at the right of the summary): Item templates, NPC templates, Terrain types, Seed maps, Rooms. Each lists its entries as links (item template edit, the NPC template edit page, the terrain page of the type, the seed map edit, the room edit), then full-width buttons: "All item templates / NPC templates / terrain types / seed maps" (the area's list page; Rooms: "Rooms in the world", `/creator/world?area=`) and "New item template / NPC template / terrain type / seed map / room" (prefilled with the area). Rooms list at most 100 keys, then "and N more". "Behaviors used" is not included.
- Loaded once with the page (the counts are in the summaries, so lazy loading would show none) with existing admin calls only: `ListItemTemplates(area)`, `ListNpcTemplates(area)`, `ListTerrainTypes(area)`, `ListSeedMaps(area)` and `ListRooms` (it has no area filter: all rooms are fetched and filtered here by area; a candidate for an `area` field on `ListRoomsRequest` if worlds get large). Each call is made on its own: a failure shows "This list could not be loaded right now. Try again later." in that group (count "?"), the list buttons stay, the other groups and the form work.
- Save returns to the PARENT LIST (owner rule): item template create or edit -> `/creator/items?area=<area>`, terrain entry create or edit -> `/creator/terrain-types?area=<area>` (the list now shows the pending notice, `#tt-notice`), player edit -> `/creator/players` (the list shows `#pl-notice`; a NoChange save stays), area edit/new -> `/creator/areas`, seed map -> its list, room edit -> the world at the room's area and level. The notice goes through `NoticeService`. A failed save stays on the page. Deletes and cancel flows are unchanged.

## Website UI guidelines (card t_974d3ec1)

Standing rules for every page under `MUD.Web/Components`. `UiGuidelinesTests` fails when a page drifts from them.

1. **Page parts are collapsible sections**: native `<details>` with the heading inside the `<summary>` (`.mud-collapse`), no script, the browser owns the open state. The first or most important part may start open; `?tab=` style parameters only say which one to open on load. Counts in a summary show "shown of total" while a filter is active; sections are never auto-opened by a filter.
2. **Edit pages have a pinned Save bar**: one `<PinnedSave FormId="..." />` (`Components/Shared/PinnedSave.razor`, `.mud-pinbar`) as the LAST element of the page. It is `position: fixed; bottom: 0; left: 0; right: 0; margin: 0 auto` (no transform: a transformed fixed element is the thing to avoid on a phone), as wide as the content column (`min(100%, 1100px)`, centred), one full-width primary 44px button, `type=submit form="<form id>"` so it sits outside the form, disabled while `_busy`, with `padding-bottom: env(safe-area-inset-bottom)`. The in-flow spacer `.mud-pinbar-space` (and `html { scroll-padding-bottom }`) keeps the end of the page, and a focused field, clear of it. Stacking: pinbar `z-index: 20` < confirm dialogs (`.mud-confirm`, 25) < top bar (30) < pull-out menu (40) < reconnect banner (60). Pages: RoomEdit (`re-form`), TerrainEdit (`te-form`), ItemTemplateEdit (`it-form`), PlayerEdit (`pe-form`), Creator (`cr-form`), terrain type section of TerrainList (`tl-type-form`), SeedMapEdit (`sm-form`). Short one-field-group forms (Password, the area form) keep a full-width Save in the page flow instead. The old `.mud-sticky-actions` is removed.
3. **A button alone on its line is full width** (`.mud-btn-block`, or alone in a `.mud-actions` row, where `.mud-actions > .mud-btn { flex: 1 1 0 }` makes it span the row); buttons grouped on one line share it evenly (Edit/Delete in a row or card, Restore/Discard in a draft banner). Left as they are on purpose: the map zoom +/-/Fit buttons and the "Open room" sheet button (map overlay controls), the pull-out menu controls, the live filter's clear button, the confirm dialog's two buttons, the 44px-square count links of the areas hub.
4. **No Cancel buttons on edit forms**: leaving the page aborts. A form that lives inline on a list page (the area form) closes when the button that opened it (New area, or the row's Edit) is pressed again. **Exceptions**: confirmation dialogs (`ConfirmDialog`, the room Regen confirmation) keep Cancel because they confirm a destructive action; the draft banner's "Restore unsaved changes" and "Discard" manage a browser-stored draft and are not an abort button.
5. **Choosing an existing record is a native `<select>`**, stacked, 44px.
6. **Palette CSS variables only** (no hard-coded colour in new rules); **44px targets**; no horizontal scroll at 360px.
7. **Vertical rhythm: 20px between the top-level blocks of a page** (card t_fd4edc42). A section (`.mud-section`) has 20px below it; whatever sits above a section (a block button, a notice, a hint, a filter, a list, a definition list) is 20px away from it; a block button or action row at the top level, an area/terrain dropdown group (`.mud-scope`) and a filter (`.mud-filter`) have 20px below them. Headings keep their own margin. The rules are in one place in `mobile.css` (next to `.mud-section`): sibling selectors, no per-page class and no inline style. Margins collapse only between block siblings, so `.mud-main` and a `<form>` must stay block containers (never flex or grid). Exceptions, on purpose: the groups of one list (`.mud-itemgroup`) are 8px apart, like the cards of a list; fields inside a form keep their 16px; a small hint under the element it explains (count line, coordinates help, export help) stays 4px; the pinned Save bar is fixed and the end-of-page space above it (`.mud-pinbar-space`) is unchanged. A new page that puts a block above a section needs no extra CSS. `VerticalRhythmTests` pins the rules; the e2e `spacing` phase (`E2E_PHASES=spacing E2E_SPACING_PAGES='[[name,url],...]'`, optional `E2E_CSS_FILE` to compare a stylesheet) measures the real gaps with `getBoundingClientRect` at 360x640 and 1280x800 and fails when a block above or below a section is not 20px away.
8. **A confirmation renders directly below the control that asked for it**, inside the same section, not at the top of the page. On the Modules page each entry holds its own Stop/Restart confirmation (`#mod-confirm-<name>`, below the button row) and Update confirmation (`#mod-confirm-update-<name>`, below its button); Update all modules keeps its confirmation (`#mod-confirm-update-all`) under its own button. One confirmation is open at a time: opening another replaces the first. Dialog text, buttons and wiring are unchanged.

Terrain page as built: see `specs/WEB.md` "Terrain library pages". `TerrainTypeForm.razor` is removed (its fields are inline in `TerrainList.razor`); `TerrainListPresenter` keeps `Tab` (the section to open, or null), `RowsOf(kind)`, `CountLabel(kind)`, `TypeName`/`TypeDescription` (current type form, `SaveCurrentTypeAsync`) and `FormLocal`/`FormName`/`FormDescription` (new type, `SaveTypeAsync`). **Not verified**: a real touch device, the on-screen keyboard, a real core and Mongo (see the card's PR for the headless-browser checks).

## Appendix F. Update page as built (cards t_140934dd, t_d6956169)

`/admin/update` (`Update.razor`, `UpdatePresenter`, `UpdateProgress`, `AdminOnly`); menu item Update in Admin. Sections Progress, Update Core, Update Website, Branch and Log as
`<details class="mud-section mud-collapse">` (arrow at the left by the shared `.mud-collapse > summary::before`); Update Core / Update Website open by default only when out of date. Each button is
`mud-btn mud-btn-danger mud-btn-block` with `data-mutating` (Change branch is `mud-btn-primary`), and opens `ConfirmDialog` (its Cancel is the only Cancel; **Abort restart** is an action button, not a form Cancel).
The branch is a native text input plus an optional native `<select>` of the remote's branches. The log is a `<pre class="mud-updatelog">` that scrolls inside its own box; the phase list is `.mud-phases` (an `<ol>`;
the current phase has `aria-current="step"`); all palette variables, 44px targets, no horizontal scroll of the page at 360px. Polling: a 3 s `PeriodicTimer` while an operation runs and a 60 s one for the head
while idle, both owned by the component and cancelled on dispose; the circuit is expected to drop while the game and website restart, so the presenter treats an unreachable core as "Restarting" once an operation
was running or started, and a new circuit starts from `GetUpdateStatus`.

**Update banner.** `Components/Shared/UpdateBanner.razor` is rendered by `MainLayout` right after `NavShell` (so under the sticky top bar): an `AuthorizeView Policy=AdminOnly` around a `.mud-updatebanner`
(`role="status" aria-live="polite"`, the text, and a link to the Update page). The scoped `UpdateStatusService` is started only for an admin's circuit; it polls 3 s / 30 s, redraws the banner every read, and a 1 s timer in
the banner counts the countdown down between reads. Core refusing the token (a role change, or the session lost in a core restart) stops the loop.

Behaviour spec: specs/WEB.md "Update page". Not verified here: layout at 360px, touch targets, reconnect in a real browser (no browser in the sandbox).

## Appendix G. Modules page driven by the repo, as built (card t_3205f6a5, deploy series card D)

`/creator/modules` (`Modules.razor`, `ModulesPresenter`, `UpdateProgress`; `CreatorOrAdmin`). The old table is gone: a `<ul class="mud-modlist">` of `<details class="mud-section mud-collapse mud-module">` entries,
so the same markup serves 360px and desktop (arrow at the left from the shared `.mud-collapse > summary::before`; the summary is a flex row with `.mud-module-name` and a `.mud-badge` that wraps only for a name too long
for the line). Badge kinds: `.mud-badge-ok|warn|bad` (words carry the meaning, colour is only styling; `.mud-badge-bad` is new). **Update module** and **Update all modules** are `mud-btn mud-btn-danger mud-btn-block` with
`data-mutating`, open `ConfirmDialog` first (its Cancel is the only Cancel). The phase list reuses `.mud-phases`; the log is the Update page's `<pre class="mud-updatelog">`, inside a collapsible section the entry links to
(`#mod-log-sec`). Polling and circuit loss are the Update page's pattern (a 3 s `PeriodicTimer` while something runs, a 60 s one for the head, both cancelled on dispose; an unreachable core keeps the last good data and
keeps polling; `UpdateProgress` holds the shared phase/banner functions). `UpdateBanner` links to the Modules page for a module operation. Creators' circuits never call `GetUpdateStatus`.

Measured with the real `mobile.css` in headless Chromium (rendered HTML of the page for idle, running, partial and creator states): no horizontal scroll at 360px or 1280px, every button and summary at least 44px high,
the block buttons span their container. Not run through `scripts/e2e` (that rig needs a throwaway Mongo and a Playwright build matching the cached browser; the cached Chromium here is build 1228 while the installed
Playwright wants 1255), so the page was not driven against a real core: see DEPLOYMENT.md "Module updates / Not verified".

## Appendix H. Module log on the Modules page (card t_595d243b)

Each module entry of `/creator/modules` has a collapsible `Log` section (`#mod-modlog-<name>`, `mud-modlog`, arrow at the left from the shared `.mud-collapse > summary::before`), closed and unloaded until opened; the update run's log keeps its place and is
now `Update log`. `ModuleLogView` (one per module, from `ModulesPresenter.LogOf`) holds the lines (at most 1000), `HasOlder`, a notice and `Open`; `SetOpenAsync` loads the newest 200 on the first open only, `ReloadAsync` (Refresh) and `MoreAsync`
(Show more: the newest 200 more, replacing the list) ask from scratch, `PollAsync` asks only for `since_id` = the last id and only while open. `Modules.razor` owns one `PeriodicTimer` (3 s, `ModuleLogView.PollInterval`) that runs while any log is open,
skips a tick while `window.mudPage.isVisible()` is false and ends when the last log closes or the component is disposed; the open state is read from the `<details>` element on `@ontoggle` (`window.mudPage.isOpen`). The box is `.mud-modlog-lines` (monospace,
`overflow-y: auto; overflow-x: hidden`, `.mud-logline` is `pre-wrap` with `overflow-wrap: anywhere`); a line is `<span class="mud-logsrc">` + time + text, error lines add `.mud-error`. `Show more` is read-only and is listed with `Refresh` in the reconnect guard test.
Core down: the section shows `ModuleLogView.UnavailableText` and keeps the old lines; the rest of the page is unchanged. Tests: `ModuleLogViewTests`, `ModuleLogPageMarkupTests` (presenter over `FakeModuleClient`, page rendered over `FakeCore`).
Not verified: the section in a real browser (no scripts/e2e run), the 3 s timer and the tab-visibility pause in a real circuit, 360px with long real output, and real module output (the next deploy shows it).

## Behaviors page grouping, source file, filter re-render and the arrow rule (card t_30857e54)

- **Filter fix (all live filters).** `LiveFilter` has a new `EventCallback Applied` (`EditorRequired`), raised after the publish action ran; every page binds it (`Applied="@(() => { })"`) so the page re-renders. Without it the page's own state changed but only the filter was redrawn: Behaviors and the item template list did nothing visible (measured in a headless Chromium against the real circuit, desktop and 360px, before and after); the players and terrain filters already worked because their publish calls `NavigateTo`. `LiveFilterRerenderTests` (component level, fails without the binding, also a grep test that no `<LiveFilter` lacks `Applied`) and the `filters` phase of `scripts/e2e/driver.mjs` (types with real key events and reads the live count and the visible entries; run it with `E2E_PHASES=filters scripts/e2e/run.sh`). The rooms and seed map pages have no live filter box (grep: only the four pages above use `<LiveFilter`); the NPC template list has none.
- **Behaviors page**: module grouping (core as one group sorted by module then type, then modules by name, dormant last; entries by title), collapsible groups with state badge and count, the file path (expanded `File:` line; the muted summary line only when it has at most 34 characters). Details: `specs/BEHAVIOR_CATALOGUE.md`.
- **Arrow rule (owner)**: the expand/collapse arrow is always at the left, on the label line, left aligned. `.mud-collapse > summary` and `.mud-config > summary` are flex rows whose `::before` chevron is the first item; counts stay at the right end (`.mud-itemgroup`: the title grows, the count is last). The behavior summary used to be a column (the arrow on its own line, centred): it is now a row of the arrow and one `.mud-bh-main` column (title line, path, summary, chips), so the chips align under the title. `.mud-config` (room behaviors, the behavior editor) lost the native marker (`list-style: none`) and gets the same chevron. `DisclosureArrowTests` reads the markup and `mobile.css`: every `<details>` is a `mud-collapse` or `mud-config`, no summary rule may be a column, centred or `row-reverse`, `space-between` only on the count row, the nav disclosure (`.mud-nav-areabtn`) has its arrow first. Swept: RoomEdit, TerrainList, SeedMapEdit, SeedMapList, ItemTemplateEdit/List, NpcTemplateList, Update, BehaviorEditor, RoomBehaviors, NavShell.
- Not verified: a real phone and screen readers; the Behaviors page with a module group (only core was running in the browser run); the summary path line at exactly 360px for a 34 character path is by computation (the line is clipped as a guard), no core path fits the summary row today, so the summary path line was not seen in the browser (the limit is by computation, and a module with a short path is covered by a markup test).

## Appendix I. Usage page as built (card t_65d91276)

`/admin/usage` (`Usage.razor`, `UsagePresenter`, `UsageChart`; `AdminOnly`); menu item Usage in Admin. Behaviour spec: specs/WEB.md "Usage page". Pattern: the presenter holds the logic over `IUsageClient`
(`Services/UsageClient.cs`, `GrpcUsageClient`, fake `FakeUsageClient` registered as `FakeCore.Usage`); `UsageChart` turns one series into SVG numbers and strings so the page only prints them.
Sections Now, History and About are `<details class="mud-section mud-collapse">` (arrow at the left by the shared rule); Refresh is a full-width `mud-btn-block` button; the range buttons are a `.mud-actions` row of
three 44px buttons. The charts are inline SVG in a 360 x 200 viewBox with `width: 100%; height: auto` (no JavaScript, no chart library); axis text is wrapped in `<g>` because Razor forbids attributes on a bare `<text>` tag.
Card t_0e453b88 added, in the Now section: `UsageRow.Reset` (a `<div class="mud-hint mud-usage-reset">` between the bar and the age line, drawn only when set), and one `<p class="mud-usage-queue" id="us-queue">` after the rows (bold, same palette, wraps; no new colours, widths or controls, so the 44px and 360px rules of the page are unchanged). `UsagePresenter` takes an optional `TimeProvider` and `TimeZoneInfo` (defaults: the system clock and `TimeZoneInfo.Local`) so the text is testable; `ResetText`, `ZoneAbbreviation` and `QueueText` hold the logic. Because the text is computed in the presenter on every load, the existing 60 second refresh updates it; no new timer. The weekly reset line is the same row code, so it shows under the weekly bar too.
The 60 second refresh is a `PeriodicTimer` that skips hidden tabs (`mudPage.isVisible`) and is cancelled on dispose. Not verified: a real browser, the 360px layout, the live page.

### Site chrome restyle (restyle card 2 of 4; see `specs/STYLE_GUIDE.md`)

Same markup and behaviour; only classes, one decorative `<hr>` per section and CSS changed (all in `mobile.css`).
- **Carved stone**: `.mud-orn-stone` (an ornament primitive, defined once): `--mud-stone` to `--mud-stone-deep` gradient, the card 1 grain, three hairline cracks (a dark line with a faint light chisel edge, drawn as gradients). Used by the top bar (`mud-topbar mud-orn-stone mud-orn-bevel`) and the drawer (`mud-drawer mud-orn-stone`). `prefers-contrast: more` makes it flat `--mud-stone`.
- **Top bar**: silver trim line along the bottom edge (a 2px border inside the 56px bar), bevel on top, menu button 44px with a silver edge on a stone gradient (hover: teal), user name white and underlined (hover turquoise). Focus ring on the bar and drawer stays the plain turquoise ring (3:1 on the stone).
- **Logo**: the owner's `planar-realms-logo.png`, unedited, same 116x40 and alt text "Planar Realms", centred as before; CSS adds a dark under-shadow and a soft silver glow (`filter: drop-shadow`, `--mud-glow`).
- **Drawer**: silver right edge; section headings silver (the Areas heading link too, white on hover); an `<hr class="mud-orn-divider" aria-hidden="true">` before every section but the first; links white with a `--mud-stone-light` hover; the current page (`.active`, `aria-current`) has a gold-light left bar, bold, underline and a darker row; the Areas plus button is a 44px teal-gradient button with a silver edge and bevel; the area list still scrolls inside the drawer; the backdrop is unchanged.
- **Small parts**: the skip link is a stone chip with a silver edge and a turquoise ring; the update banner is a teal strip (white text 6.3:1 on the light end) with a gold-light bottom edge and a silver top line; its link is white and underlined. The reconnect banner keeps its yellow warning colour (a status colour). There is no footer.
- **New variables** (`:root`): `--mud-crack-dark`, `--mud-crack-light`, `--mud-glow`. Everything else is a card 1 token.
- **Contrast** (`ChromeContrastTests`, read from the variables; "lightest stone" is `#394046`, the stone with the chisel highlight on top):

| Pair | Ratio | Needs |
|---|---|---|
| white on lightest stone (bar, drawer links) | 10.52 | 4.5 |
| silver `#B9C3C8` on lightest stone (headings) | 5.86 | 4.5 |
| turquoise `#42D9C8` on lightest stone (name hover, focus ring) | 6.01 | 4.5 / 3 |
| `#C9D6D9` on lightest stone (area id) | 7.07 | 4.5 |
| white on `#46535B` (hover rows) | 7.93 | 4.5 |
| `#C9D6D9` on `#46535B` (area id, hovered) | 5.32 | 4.5 |
| white on `#326771` / `#28464B` (banner, plus button) | 6.34 / 10.16 | 4.5 |
| silver on lightest stone (trim, button edges) | 5.86 | 3 |
| gold-light `#B79B5A` on lightest stone (current bar) | 3.93 | 3 |
| gold-light on `#28464B` (banner edge) | 3.80 | 3 |
| silver on `#326771` (plus button edge) | 3.53 | 3 |
| turquoise on `#46535B` (focus ring on a hovered row) | 4.53 | 3 |

**Verified** with the e2e driver (headless Chromium, real CSS, worldnav phase, 40 steps pass at 360x640 and 1024x768, including the Tab trap and the area scroll). Not verified: a real phone, a real screen reader, the update banner inside a live update (it is shown from the real markup and CSS in a static page; the fixtures cannot start an update).

### Restyle sweep (restyle card 4 of 4; see `specs/STYLE_GUIDE.md`, "Final state and sweep")

Final state of the theme: parchment page, carved-stone bar / drawer / pinned bar, teal gem-cornered section bars, serif type, deep blue underlined links. CSS only; no markup, id, text or behaviour changed.
- **Sweep phase of the e2e driver**: `E2E_PHASES=sweep` (`scripts/e2e/driver.mjs`, `sweepPhase`) signs in and walks Login, Character, Password, Players list and edit, Areas list / new / edit, Item templates list / edit, NPC templates, Terrain types, Terrain list and edit, Seed maps list / edit, World, Create room, Room edit, Modules, Behaviors, Update, Usage, the not-found page, Access denied, the drawer and the two banners, at 360x640 and at `E2E_DESKTOP_W` x `E2E_DESKTOP_H` (1024x768 for this series), in `normal` and `forced` mode (`prefers-contrast: more` and `prefers-reduced-motion: reduce` emulated; `E2E_SWEEP_MODES`, `E2E_SWEEP_ONLY` narrow it). Each page is shot closed and with every section open, then checked: no horizontal scroll, nothing leaving its panel, loud bars at most 60px, no gem over a label or count, the last control not under the pinned bar, 44px controls, a focus ring on one control of every type (link, button, input, select, textarea, summary, checkbox), the computed contrast of every text node against its first opaque background. Findings fail the step. `E2E_SKIP_GEN=1` (`run.sh`) skips the generated-land step for phases that need only the imported sample rooms.
- **Contrast**: `SweepContrastTests` (MUD.Web.Tests) reads the whole stylesheet: every rule with a `color` and a background (gradient ends included), the full ink-on-surface and light-on-dark matrices, the grain and stone worst pixels, focus rings and meaningful edges. It found and the card fixed: `--mud-border` below 3:1 on the darkest parchment (now `#6A8287`), ok-green and cyan-ink text under 4.5:1 on the grain (grain alpha 7% -> 5%), a deep-blue link on the teal table head (now light).
- **Consistency**: bare `p` / headings were sans-serif through Fluent's reboot (`font-family: inherit` rule); the drawer's Areas heading size; the unused `.mud-orn-hairline*`, `.mud-orn-bevel-in`, `.mud-orn-gems` and `.mud-card-actions` rules were removed. Remaining inline styles are data, not theme: the map's SVG colours, the seed-map legend swatches and grid preview colours (terrain data colours) and the usage bar width.
- **Performance**: `mobile.css` is 58.1 KB raw, 14.7 KB gzipped (before the restyle series: 33.7 KB / 7.9 KB; the series added about 24 KB raw, 6.8 KB gzipped). Two inline SVG textures (351 and 146 characters) are inside it; no image asset was added, no webfont, no CDN, no script. The stylesheet link is in `<head>` as before (one render-blocking CSS file, same as before), the only image above the fold is the logo, and `Assets.Url("css/mobile.css")` appends a content hash (`?v=`), so a changed file is a new URL.
- **Not verified**: a real phone, a real screen reader, forced-colors (Windows high contrast) mode, the Usage page with real data (the fixtures have no Claude usage; only the empty state was swept), the Update page during a real update (the banner was injected into a static page), Modules with 30 entries, long Unicode ids beyond what the fixtures hold.

**Pinned bar and the phone address bar (card t_6dff3192).** The owner saw extra dark space under the Save button on Android Chrome with the address bar shown. Measured with the e2e `pinbar` phase (`E2E_PHASES=pinbar`, mobile emulation 360 wide, visible height 560 then 640 then 560, scrolled to the top and the end of `/creator/areas/edit` and `/creator/items/edit`): the button's bottom edge is 8px above the bottom in both states; `100vh` equals the visible height in the emulation, so the address-bar gap itself does NOT reproduce there; the only measured fault was that the bar is 62px tall (8 + 44 + 8 + the 2px top border) while `--mud-pinbar-h` and the spacer were 61px. Changes: `--mud-pinbar-h` is 62px (measured); `.mud-page` has `min-height: 100vh; min-height: 100dvh` (the dynamic viewport follows the visible area, `vh` stays as the fallback); the bar is centred with `left: 0; right: 0; margin: 0 auto` instead of `left: 50%` plus `transform: translateX(-50%)`. No JavaScript. The viewport meta has no `viewport-fit`, so `env(safe-area-inset-bottom)` is 0 and the only bottom padding is the 8px. Not verified: a real phone (real address-bar collapse, the navigation bar, a non-zero safe-area inset). `PinnedBar_SpacerMatchesTheBarsRealHeight_...` pins the rules.

### Restyle correction 3, round 2: frame, header and lobe are raster slices
(Removed by card t_d6414b83: the page frame, its images and tokens no longer exist.) The frame (`--mud-frame` now 14px on a phone, 24px from 600px), the header (`--mud-bar-h` 76px / 96px, a nine-slice `border-image` of `img/header.webp`) and the lobe are WebP slices of the mockup (`img/frame.webp`, `frame-corner.webp`, `header.webp`, `lobe.webp`; recipe in `MUD.Web/assets-src`, see STYLE_GUIDE.md). Only the two bottom frame corners are drawn (`.mud-frame-nw/-ne` are hidden: the header carries the top corners). The section bar's chevron sits in `img/holder.webp`, a 36px diamond at the left of the row. Markup, ids, text and order are unchanged. The `--mud-corner` variable became `--mud-corner-w` / `--mud-corner-h`. The pinned Save bar still sits at `bottom: var(--mud-frame)`; re-measured by the e2e pinbar phase (button 22px above the viewport bottom = 8px padding + the 14px frame, bar 70, spacer 84). The text below describes correction 1; where it names the SVG files or the old sizes, this section is current.

### Restyle correction 1: frame, header, logo, background (cards t_5d5c5205)
Layout and chrome gained decoration; behaviour, ids, text and content order are unchanged. `MainLayout.razor` renders a `div.mud-frame[aria-hidden]` (four corner spans) before `NavShell`: a fixed, click-through carved frame (`--mud-frame` thick: 8px on a phone, 20px from 600px; z 35, under the drawer at 40, over the pinned bar at 20 and the confirm dialogs at 25). `.mud-main` pads by the frame and the lobe; the pinned Save bar is fixed to the frame's inner bottom edge. `NavShell.razor` shows the logo crop `img/planar-realms-sword.webp` (centred) and a decorative `span.mud-lobe` under the band; the header is 68px on a phone and 88px from 600px (`--mud-bar-h`, which still positions the drawer). The update banner is carved stone. New assets (`frame.svg`, `frame-corner.svg`, `header-lobe.svg`, `stone.svg`, `parchment.svg`, the logo crop; 31.9 KB) and variables are listed in `specs/STYLE_GUIDE.md` ("Restyle correction 1"). Tests: `FrameAndHeaderTests` (frame, header, assets, contrast on the stone texture, `prefers-contrast`), plus updated expectations in `SiteChromeTests`, `UiGuidelinesTests` and `ThemeContrastTests`.

### Restyle correction 2: bars, Save bar, buttons, fields (card t_5cef8c24; see `specs/STYLE_GUIDE.md`)
Applied through the shared classes only (`mobile.css`, `img/*.svg`); no markup, id, text, behaviour or order changed. Section bars are 56px with three border layers and a gem bracket at each corner (`img/bar.svg`, one corner drawing mirrored four times, used as a `border-image`), the chevron in a diamond holder at the left, the count a metal plate; quiet entries keep one layer and small brackets; the pinned Save button has pointed finials (`img/save.svg`, 52px, so `--mud-pinbar-h` is 70px); secondary buttons are chamfered warm-gray; inputs, selects and textareas are cream with a chamfered inset edge. No `clip-path` on controls, so focus rings stay visible (screenshots for every type). `prefers-contrast: more` turns every edge image off (plain borders, flat teal). Tests: `ShapesTests` (shape tokens, mirrored corners, no clip-path, fallbacks, contrast on the new fills, asset budget); `ControlContrastTests`, `ThemeContrastTests`, `UiGuidelinesTests` and `VerticalRhythmTests` were updated for the changed facts (gem now in the SVG, bar 56px, pinned bar 70px, groups 20px apart). The e2e driver's gem-overlap check measures the gems at their new position (they stand 8px out of the bar). Verified: `dotnet test MUD.Web.Tests` (1683 passed), e2e `sweep` in normal and forced modes at 360x640 and 1024x768 (112 steps, 0 findings), screenshots in `~/.hermes/kanban/assets/restylefix2`. Not verified: a real phone, Safari / Firefox.

### Sliced artwork (card t_55acdd7c; see `specs/STYLE_GUIDE.md`, "Sliced artwork")
The owner's UI sheet is applied through the shared classes only (`mobile.css`, `img/*.webp`, recipe `MUD.Web/art/slice-ui.py`, sources `MUD.Web/art/ui-slices/`). It REPLACES restyle correction 3's bars, buttons, Save bar, panel, header, lobe and chevron holder (fields, frame, textures and the danger bar stay). `NavShell.razor` lost the `.mud-lobe` span (the Stone header has its spikes inside). Section arrow rotates by CSS (down open, right closed, 0.15s, none under reduced motion).

### Restyle correction 3: raster slices of the mockup (card t_698c4e7e; see `specs/STYLE_GUIDE.md`)
The section bars, the pinned Save bar, secondary buttons, fields and the open-section panel edge are now WebP nine-slices cut from the owner's mockup (`MUD.Web/assets-src/`: the mockup, `slices.json`, `slice.py`; regenerate with `python3 MUD.Web/assets-src/slice.py`), with three tileable texture overlays (teal, parchment, stone) painted over the theme colours. `assets-src/` is excluded from publish (`MUD.Web.csproj`). No markup, id, text, order or behaviour changed; `prefers-contrast: more` turns every image off. Tests: `ShapesTests` (slice numbers vs WebP headers, no clip-path, contrast at the textures' lightest/darkest pixel from `measured.json`, fallbacks, asset budget).

Round 3 (review; details in `specs/STYLE_GUIDE.md`): the bar slice is 136x79 and shown at 0.72 css px per source px (rails 12 px, brackets 46 px wide, `--mud-bar-edge: 28px 46px`); the Save bar is 64 px high (`--mud-pinbar-h` 80 px), as wide as the content column, on the page ground with no dark band; the page is `--mud-page` `#D8DDDE` under `tex-ground.webp`, the open panel `--mud-panel` `#DADFE0`; `--mud-text-soft` and `--mud-ok` were darkened one step for AA on the grey. The pinned-bar measurement of PR 176 re-ran clean (button 22 px above the viewport bottom, bar 80, spacer 94).

## Appendix J. Style guide page as built (card t_b9ccdf98)

`/admin/style-guide` (`StyleGuide.razor`; `AdminOnly`); menu item Style guide in Admin. Behaviour spec: specs/WEB.md "Style guide page"; the names: specs/STYLE_GUIDE.md "Names" (this page is where a name is added). Pattern: a static page with no presenter, no client and no state: each entry is `StyleGuideEntry` (name, one-line use, the sample as child content) and the four button states are `StyleGuideButtonStates`. The samples use the site's own classes; `.mud-sg-*` (end of `mobile.css`) only lays them out, makes the sticky / fixed pieces (Stone header, Pinned Save bar, Drawer menu) static, holds hover and pressed on with `.mud-sg-hover` / `.mud-sg-pressed`, and cuts Panel corner and Panel edge out of `panel-border.webp` with `background-position`. The groups are `<details class="mud-section mud-collapse">` (arrow left by the shared rule). Because `StyleGuidePageTests` compares the page's names with the STYLE_GUIDE.md table, the two cannot drift.

## Appendix K. Known commands on the player edit page (card t_d1c97979)

`PlayerEdit.razor` has a collapsible section `<details class="mud-section mud-collapse" id="pe-commands">` "Known commands" (arrow at the left, closed
unless the player knows something or core reported a bad word) holding one `<textarea id="pe-known">` of command words, one per line, inside the
form so the pinned Save sends it. The page is admin only, as before. The presenter (`PlayerEditPresenter.KnownCommands`) splits the text on line
breaks, trims, drops blanks and sends the words in `UpdatePlayerRequest.known_commands`; core validates them against the learned commands and
a bad word comes back as a field message (`There is no learned command called <word>.`) while the typed text stays in the box. The draft keeps
the text. No new control, colour or CSS: the section and field use `.mud-collapse` (52px summary) and `.mud-field` (full-width textarea), so the
44px and 360px rules hold by the shared classes. Tests: `PlayerKnownCommandsTests` (presenter, rendered section, source guards). Not verified
here: the layout at 360px and the touch targets in a real browser (none in the run).

## Appendix L. Skills on the player edit page (card t_230cc764)

`PlayerEdit.razor` has a second collapsible section `<details class="mud-section mud-collapse" id="pe-skills">` "Skills" after Known commands (arrow at the
left by the shared rule; closed unless a held skill is not 0 or a problem names a skill), inside the form so the pinned Save sends it; no Cancel. First the
skills the player HAS (`PlayerEditPresenter.Skills`, a `PlayerSkillEntry` each: key and level as typed): a `.mud-field` with the skill's name as label above a
`type=number inputmode=numeric min=0 step=1` box (`#pe-skill-<key>-level`) and the band word as plain text (`#pe-skill-<key>-band`, from `SkillBand.ForLevel`
through `PlayerSkillEntry.BandWord`; the web copies no band edge; empty while the text is not a level). Then the heading "Skills not yet known" and, for each
absent skill in `Skill.All` order, its name and a full-width `.mud-btn.mud-btn-block` Add button (`#pe-skill-<key>-add`, label Add, `aria-label` "Add <name>"). Add
(`PlayerEditPresenter.AddSkill`) moves the skill into the held list at 0, in `Skill.All` order, in the form only. Removal is not built. A problem is core's sentence
`The level of <Skill> ...` shown in `.mud-error` under its row. The save sends the whole held list as `SkillSetting`s; the draft keeps it (`PlayerEditDraft.Skills`).
"Add" is a local-only button in `ReconnectGuardTests`. `Skill` and `SkillBand` moved to `MUD.Data` (same namespace `MUD.Core.Skills`) because the web project
references only `MUD.Data`. Tests: `PlayerSkillsTests`. Not verified here: the layout at 360px and the touch targets in a real browser (none in the run); a
submitted Invalid page rendered through the real component (the string renderer cannot submit), which is guarded in the source and in the presenter.

## Appendix M. World clock fields on the room edit page (card t_d74a4942)

`RoomEdit.razor`, in the open *Basics* section (inside the form, so the pinned Save sends them; no Cancel), after the long description: a
`Night description (optional)` textarea (`#re-night`, 4000, hint "Shown instead of the long description at night. Leave empty to use the long
description."), the checkbox `#re-outside` labelled `Outside` with the hint `Open to the sky: affected by day and night.` (the shared `.mud-check`,
44px line, hint linked by `aria-describedby`), and the text fields `Sunset message (optional)` (`#re-sunset`) and `Sunrise message (optional)`
(`#re-sunrise`) with one hint saying the default text is used when empty and that they apply to Outside rooms. Each feature row has a
`Night look text (optional)` textarea (`#re-f<i>-night`) after its look text. No new class or colour: `.mud-field`, `.mud-check` and `.mud-hint`
already give full width, 44px targets and no horizontal scroll at 360px.

**Light level (card t_d61afc00).** After the Outside checkbox: a number field `#re-light` labelled `Light level` (`type=number`, `min=0 max=255 step=1`,
the shared `.mud-field`, 44px), hint `Dark below 30, average 120, too bright above 210.` Inside the form, so the pinned Save sends it; no Cancel.
`RoomEditPresenter.Light` (int?, 120 by default) is always sent; an emptied field blocks the save with `Messages.RoomLightInvalid` ("Light level must
be a whole number from 0 to 255.") and core judges the range. `RoomEditDraft.LightSet`/`Light`: a draft saved before the field existed leaves the
stored level alone. `Light` was added to the public-setter list in `ThePresenter_HasNoSetterForTheKey_AndNoRevisionOrPasswordState`.

`RoomEditPresenter` has `NightDescription`, `Outside`, `SunsetMessage`, `SunriseMessage` (and `FeatureInput.NightDescription`); the save sends all four
every time (trimmed; empty clears) and core judges them. The draft (`RoomEditDraft`) keeps them as nullable: a draft saved before these fields
existed restores without touching them. The public-setter list in `ThePresenter_HasNoSetterForTheKey_AndNoRevisionOrPasswordState` gained the four
names. Tests: `RoomEditPresenterTests` (load, save, clear, drafts) and `RoomEdit_Renders*`/`RoomEdit_Saving*` in `WorldAndAreasMenuTests`. Not verified:
the layout at 360px and the touch targets in a real browser (none in the run).

## Appendix I. Wound type damage type as built (card t_46fa41ca)

`WoundTypeEdit` has a **Damage type** text field (`#wt-damagetype`, a `.mud-field` input in the open *Wound type* section, `maxlength` 30, required, no autocapitalize, with a hint) between the name and the duration; it is a plain string and not a select, because the owner said to keep the damage type a string for now. The presenter (`WoundTypeEditPresenter.DamageType`) loads it from `GetWoundType`, trims it and sends it as `damage_type`; core lowercases and validates it and its field message (`The damage type is required.`, `... at most 30 characters.`, `... may only use letters, digits and underscores.`) is listed above the form like the other field messages. `WoundTypeList` shows `Damage type` on each card (`-` when a stored type has none) and the live filter (`#wt-filter`, hint "(matches the id, the name and the damage type)") matches it too. No new control, colour or CSS: the field uses `.mud-field` and the shared input rule, so the 44px targets (`--mud-hit`) and the 360px rule (`.mud-field` is full width and a column) hold by the shared classes. Tests: `WoundTypeWebTests` (`DamageType_*`: list card and live filter, edit field and value, save trimmed, core's sentence shown, phone-rule source guards). Not verified here: the layout at 360px and the touch targets in a real browser (none in the run).

## Appendix J. Room type on the room editor and the rooms list (card t_4a306a01)

A room has one kind, a concrete class (specs/ROOM_FILES.md section 4a). `RoomEdit` has **one native select** `#re-kind`, labelled **Room type**, as the first field of the open *Basics* section; its options come from `RoomKindChoice.All` (`Plain room`, `Shop`, `Bank`). The presenter's `Kind` (the word) is loaded from `RoomDetail.kind` and sent as `RoomEditRequest.kind`; an unknown word is a problem naming the field `Kind` and nothing is sent. The page keeps the stored type (`_storedKind`) to know a change.

- **Changing the type of an existing room** keeps the shared fields and drops what the new type does not own. Before saving, a plain sentence appears under the select (`#re-kind-note`, `role="status"`, `.mud-hint`; same pattern as the item kind change note): *Saving this room as a plain room keeps its descriptions, exits, features and behaviors and drops the fields that type does not own: the shop's prices, starting stock and the stock in the shop (N in stock now).* It shows only when the stored type is a shop and the chosen one is not. Changing a plain room to a shop drops nothing, so it says nothing.
- **The Shop section** (collapsed `<details>`, the same fields as before: the two percents and the starting stock lines) now appears **only for the shop type** (`IsShop` is `Kind == shop`). The old checkbox "This room is a shop" is gone; choosing the type is what makes a room a shop. A shop type sends `shop_set` with the section's values; any other type sends `kind` and no shop (core drops the shop's fields with the type change).
- **The Bank section** (card t_0217a307, specs/BANKS.md; a collapsed `<details>` like the others, arrow at the left) appears **only for the bank type** (`IsBank`). It is read-only: a hint and the sentence `The vault holds N gold in M accounts.` (`#re-bank-vault`, `1 account` for one) from `RoomDetail.bank`; no input, no button, and the pinned Save bar saves the form (which sends `kind` `bank` and no shop). When the stored type is a bank that holds money and another type is chosen, `#re-kind-note` says `This bank cannot become a shop: the vault holds 30 gold in 2 accounts.` (core refuses the save with a field error on `Kind` anyway). Tests: `MUD.Web.Tests/BankWebTests.cs`. Not verified: the page in a real browser, the layout at 360px.
- **The draft** (`RoomEditDraft.Kind`): a draft saved before the room type existed has `Kind` null and leaves the stored type alone.
- **The rooms list.** The edit-area page's Rooms group (`AreaContentsPresenter`) shows each room as `<key> - <type>` in plain text (`a.hall - plain room`, `a.store - shop`), the type from `RoomDetail.kind` through `RoomKindChoice`. The world map and the Creator page are not changed.
- Tests: `ShopWebTests` (the select on a plain room and on a shop, the Shop section only for the shop type, the type change sentence, the save sending `kind` and no shop for a plain room, an unknown type), `RoomEditSectionsTests` (the section list for a plain room and for a shop, the sentence rendered under the select), `AreaEditGroupsAndSaveRedirectTests` (the list text). Not verified here: the page in a real browser (no browser in the run), the layout at 360px and the touch targets.
