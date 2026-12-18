# Testing

Cite.Api has an automated test suite in the `Cite.Api.Tests` project. This document says how the suite is built, how to run it, and what is specific to this API. The harness the Crucible APIs share is the `Crucible.Common.Testing` package, described by its README; how tests are written is described once, in the Crucible API test standard (`agent-docs/api-testing/` in the workspace: `CONVENTIONS.md`, and `README.md` for the recorder rule and the isolation model).

The suite is built on xUnit v3 and NSubstitute and runs against a real PostgreSQL instance started in a container. The app-neutral half of the harness is the `Crucible.Common.Testing` package from cmu-sei/crucible-common-dotnet, which the Crucible APIs reference instead of keeping copies. Most tests send an HTTP request to the application hosted in process, through the real routes, MVC filters, claims transformer, authorization handlers, mappings and a real database migrated by the real migrations, then assert on the response, on what changed in the database (read back through a fresh context) and on what was broadcast to the SignalR hub. Only collaborators that leave the process are replaced.

Defects the tests found are characterized by ordinary passing tests and described in `agent-docs/api-test-bugs/cite.api.md` in the workspace, never in test comments.

Every authorization call site needs, for each permission value it reads, an allowed test whose caller holds exactly that value (never `Root`), and a near-miss denied test for each tier it reads (the system permission, and the evaluation, team or scoring model permission); the standard's `check-repo.js gates`, run by `verify.sh`, fails any gate without an allowed case and a near miss. Gates the harness cannot meet are listed with their reasons in `agent-docs/api-test-gaps/cite.api.txt` in the workspace, never in a file in this repository.

The standard also runs `check-repo.js scan`, with an instrumented test run that proves each claimed production defect site is reached. Every blocking site has a `Site:` key in `agent-docs/api-test-bugs/cite.api.md` naming its characterization test, or a reason in `agent-docs/api-test-gaps/cite.api.txt` showing why it cannot fail. Production files are restored byte-for-byte after the probe run.

# Running the tests

```bash
dotnet test Cite.Api.Tests
```

Docker must be running. The suite starts and disposes its own PostgreSQL container (`postgres:16-alpine`) through Testcontainers, so there is nothing to install. The container starts when the first test asks for a database, so tests that take none (the requirement handler and mapping tests) still run without Docker.

```bash
dotnet test Cite.Api.Tests --filter-class "*.EvaluationControllerTests"
dotnet run --project Cite.Api.Tests -- --xunit-diagnostics on   # prints the provider banner
```

The suite runs on Microsoft.Testing.Platform (`"test": { "runner": "Microsoft.Testing.Platform" }` in `global.json`), which xunit.v3 4 requires on the .NET 10 SDK, so test options are xUnit's own (`--filter-class`, `--filter-method`, `--xunit-diagnostics`; see `dotnet test Cite.Api.Tests --help`) rather than VSTest's `--filter` and `-- xUnit.…` settings. The banner is printed with `dotnet run` because `dotnet test` does not forward the test app's diagnostic messages.

# Coverage

```bash
dotnet test Cite.Api.Tests --results-directory TestResults/coverage \
  --coverlet --coverlet-output-format cobertura \
  --coverlet-include "[Cite.Api]*" --coverlet-include "[Cite.Api.Data]*" \
  --coverlet-exclude "[*.Migrations.PostgreSQL]*" --coverlet-exclude "[*.Tests]*" \
  --coverlet-exclude-by-file "**/.nuget/packages/**/*.cs" --coverlet-exclude-by-file "**/Migrations/**/*.cs" \
  --coverlet-exclude-by-attribute GeneratedCodeAttribute --coverlet-exclude-by-attribute CompilerGeneratedAttribute \
  --coverlet-exclude-by-attribute ExcludeFromCodeCoverageAttribute --coverlet-exclude-by-attribute Obsolete \
  --coverlet-skip-auto-props
```

Coverage comes from `coverlet.MTP`, the Microsoft.Testing.Platform form of coverlet, and is opt-in through `--coverlet`. The include filters keep the figure to `Cite.Api` and `Cite.Api.Data` (without them coverlet also instruments third-party assemblies that ship sources), and the rest exclude `Cite.Api.Migrations.PostgreSQL`, the test assembly, the `Crucible.Common.EntityEvents` content files and generated code. On the same code this reports the same figure as the VSTest run did (6,336 of 7,334 lines). cobertura lists every class twice: read `lines-covered`/`lines-valid` on the root element rather than summing classes. Coverage is a local diagnostic; CI does not collect it.

# Build settings

- `Cite.Api.Tests/Directory.Build.props` (shared) turns warnings into errors for the test project, which makes the xUnit analyzers (xUnit1051 for a missing cancellation token, xUnit2000, xUnit2012, ...) fail the build. NuGet audit and restore codes (NU1901-NU1904, NU1510) stay warnings. The repository has no root `Directory.Build.props`, so the application projects are unaffected.
- The root `.editorconfig` raises xUnit1004, so `[Fact(Skip = ...)]` fails the build.
- The repository has no central package management, so the test packages carry their versions as `Version=` attributes in `Cite.Api.Tests.csproj`. `Microsoft.AspNetCore.Mvc.Testing`, `Microsoft.AspNetCore.SignalR.Client` (for `MainHub`'s real-connection test) and `Testcontainers.PostgreSql` are not referenced here: they come through `Crucible.Common.Testing`, at the versions its release was built and tested with, which can be a later 10.0 patch than `Cite.Api`'s own ASP.NET Core packages. A new ASP.NET Core major version arrives with a new release of the package. Its EF Core and Npgsql dependencies are floors, so the test project resolves the versions `Cite.Api` references.
- The application projects build with compiler warnings today (CS1573 and CS0169 in `Cite.Api`, CS8981 in `Cite.Api.Migrations.PostgreSQL`); `verify.sh` lists them as a note and counts only the test project's own warnings, of which there are none.
- The suite runs on Microsoft.Testing.Platform: `global.json` selects it for `dotnet test`, and `UseMicrosoftTestingPlatformRunner` in the project file builds the test app for it. Coverage comes from `coverlet.MTP`; `xunit.runner.visualstudio` and `Microsoft.NET.Test.Sdk` are not referenced (both VSTest only).

# How the harness works

The app-neutral parts are the `Crucible.Common.Testing` package (namespace `Crucible.Common.Testing`, imported by the project file): `CrucibleApiFactory`, the base classes, `PostgresTestDatabase`, `TestSessions` and `AddTestDatabase`, `TestAuthHandler` and `AddTestAuthentication`, `HubRecorder`, `HubHarness`, `RecordingLogger` and `StubHttpMessageHandler`. Its README describes them, and the standard's README the recorder rule and the isolation model. What cite.api adds, in `Cite.Api.Tests/Support/`:

- **Fixtures** (`AssemblyFixtures.cs`): `DatabaseFixture` over `PostgresTestDatabase<CiteContext>` with the migrations in `Cite.Api.Migrations.PostgreSQL`, and the run-wide `CiteAppFactory`. Every test gets its own database cloned from the migrated template.
- **`CiteContextFactory`** builds test contexts the way `DatabaseExtensions.UseConfiguredDatabase` does: Npgsql with split queries and the entity event interceptor.
- **`CiteAppFactory`** (run-wide, step 1B of the standard's factory template). `Program.Main` runs `InitializeDatabase` with no switch to skip it, so the host is given a throwaway database cloned from the template (`DatabaseFixture.HostSession()`, the package's `PostgresTestDatabase.HostSession`), passed as the `Database:Provider` and `ConnectionStrings:PostgreSQL` host settings. `AddTestDatabase<CiteContext>` routes a request to the database of the test that sent it, by its `X-Test-Session` header. `InitializeDatabase` resolves `CiteContext` outside any request, so its argument is `() => HasStarted ? null : DatabaseFixture.HostSession()`: until the host has started such a resolution gets the host database over that session's own services (so the seed's entity events never reach the real handlers or the hub recorder), and afterwards it throws. The factory derives from `CrucibleApiFactory<Program>`, whose `CreateHost` builds the one host under a lock, because `WebApplicationFactory.StartServer` takes none. It hosts in Production, so `JsonExceptionFilter` answers a 500 with "A server error occurred." and the exception message as the detail.
- **`TestConfiguration`** overrides the shipped `Database:Provider` (Sqlite) and `Database:DevModeRecreate` (true, which would drop the host database), and turns off claims caching. The identity-provider roles and groups switches stay as shipped: `TestAuthHandler` mints no role or group claims, so they have nothing to read; `UserClaimsServiceTests` drives those paths directly.
- **What is replaced**: token validation (the package's `TestAuthHandler`, with the `cite` scope the global `AuthorizeFilter` requires; `AddTestAuthentication` registers it under its own scheme name, the default, and under `Bearer`, because `MainHub` names that scheme, replacing the handler of Startup's JWT bearer scheme rather than adding a second one. It reads `X-Test-User` and `X-Test-Name`, and `X-Test-Scope` in `ScopePolicyTests` and `MainHubConnectionTests`; its claim headers stay off, since no test sends one); the context registration (`AddTestDatabase`); `IHubContext<MainHub>` (`HubRecorder<MainHub>`, registered with `AddHubRecorder` and read with `Factory.Hub<MainHub>().ToGroup(id)`, or `ToGroups(...)` for a `Clients.Groups(...)` send); `IHttpClientFactory` (`StubHttpClientFactory` over `Factory.OutboundHttp`, which the `CrucibleApiFactory` base registers, and which answers the identity provider and Gallery for `GalleryService`); and the hosted `XApiBackgroundService`, removed by the base with the other hosted services.
- **Logs**: the host's log lines go to the output of the test whose request wrote them (the base's per-test log routing); a line no test owns, such as host startup, goes to the run's diagnostics.
- **`ApiTestBase`** adds `AssertApiError(status, response)`, the shared `AssertJsonError<ApiError>` plus the assertion on `ApiError.Status`: cite.api's `JsonExceptionFilter` answers a thrown exception with its `ApiError` as `application/json`. A characterized 500 asserts the returned `Detail`, the exception message that names the throw. A body or route value MVC cannot bind is answered first by `[ApiController]`'s automatic 400, a ProblemDetails, so `AssertProblem` applies there and `ValidateModelStateFilter` never runs (`Infrastructure/Filters/MalformedRequestTests`).
- **`TestActor`** mirrors `UserClaimsService.GetPermissionClaims`: `WithAllSystemPermissions` (the seeded Administrator role), `WithSystemPermissions(...)` (a minted system role), `OnEvaluation`, `OnScoringModel` and `OnTeam` (a seeded role id or exact permissions; `OnTeam` with neither gives the seeded Member role, as a membership created without a role gets), `InGroup(groupId)` (a group membership, through which the group's evaluation and scoring model memberships reach the actor), and `OnNewEvaluation`, `OnNewTeam(evaluationId, ...)` and `OnNewScoringModel` for near misses, which mint a resource of their own whose id is on `TestActor.NewEvaluationIds`/`NewTeamIds`/`NewScoringModelIds`. Several services treat any membership on a team of an evaluation as participation, so a near miss that must not participate uses `OnNewTeam` under another evaluation. `TestActorTests` pins every shape.
- **`TestData`** holds the mothers and the seeded role ids (`SystemRoleEntityDefaults`, `EvaluationRoleDefaults`, `ScoringModelRoleEntityDefaults`, `TeamRoleDefaults`; seeded by `HasData`, so they are in the template). **`TestScenario`** (an app extra) seeds the shape most tests start from: an evaluation with its own scoring model copy (one category, one option), move 0 and a team, and `SeedSubmissionAsync` adds a submission tree for it. Seeding goes through the test's own context, whose mediator is a substitute, so it creates no submissions and broadcasts nothing.
- **`ClaimsPrincipalBuilder`** and **`AuthorizationHarness`** are for the requirement handler tests, the `MainHub` tests on `HubHarness` (which run the real `AuthorizationService` over a principal shaped like the transformer's output) and the service tests' callers. HTTP tests never write claims. The hub's own `[Authorize]` is tested over a real SignalR connection (`MainHubConnectionTests`), built by the package's `HubConnectionFor` (a `TestServer` WebSocket client carrying the actor's and the session's headers, disposed at teardown); it uses the WebSocket transport, because over long polling a hub invocation has no request to route `CiteContext` by.
- **Self-tests**: `DatabaseHarnessTests` (isolation probes on the uniquely indexed `system_roles.name`), `HttpHarnessTests` (`api/users` and `api/system-roles`) and `TestActorTests`.

# Adding a test

Follow `CONVENTIONS.md` section 2 of the standard. Put the file where the code under test lives (`Controllers/`, `Hubs/`, `Services/`, `Infrastructure/<Area>/`), derive from `ApiTestBase` for a request, seed with `TestScenario`, `TestData` and `Actor()`, assert on the response and on a `NewContext()` read, and pass `Ct`. Denied cases are near misses (`<Operation>_is_forbidden_for_a_caller_holding_only_<Permission>`, or the right permission `_only_on_another_evaluation`/`_only_on_a_sibling_team`). Allowed tests that differ only in the permission value held are one `[Theory]` with an `[InlineData]` row per value (`..._to_a_caller_holding_a_system_permission(SystemPermission permission)`). A behaviour that looks wrong is characterized by a passing test and an entry in `agent-docs/api-test-bugs/cite.api.md`.

# Layout

```
Cite.Api.Tests/
  AssemblyFixtures.cs
  Controllers/        one <Controller>Tests.cs per controller; UnknownIdResponseTests,
                      ClientIdCreateTests, ParentIdUpdateTests, EnumRangeTests
  Hubs/               MainHubTests (HubHarness), MainHubConnectionTests (a real connection)
  Infrastructure/     Authorization/ (requirement handlers), Extensions/ (ScopePolicyTests,
                      DatabaseExtensionsTests: startup seed data), EventHandlers/ (membership broadcasts, on a test-owned HubRecorder),
                      Filters/ (MalformedRequestTests), MappingConfigurationTests
  Services/           services driven directly: UserClaimsService, GalleryService (its own
                      StubHttpMessageHandler), ActionService and DutyService (xAPI, with a test-owned
                      IXApiService substitute)
  Support/            template-derived harness, TestScenario, the three self-tests; the rest is
                      the Crucible.Common.Testing package
```

# Continuous integration

`.github/workflows/build-and-test.yml` calls the shared `dotnet-test.yaml` workflow in cmu-sei/Crucible-Github-Actions, which reads the runner from `global.json`. It restores, builds, runs `Cite.Api.Tests` with the provider banner on, greps `[Cite.Api.Tests] database provider: PostgreSQL` from the log, and uploads the TRX as `test-results`. There is no `services: postgres:` block; Testcontainers starts the database.
