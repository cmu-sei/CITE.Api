// Copyright 2026 Carnegie Mellon University. All Rights Reserved.
// Released under a MIT (SEI)-style license. See LICENSE.md in the project root for license information.

using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit.Sdk;
using Cite.Api.Data;
using Cite.Api.Hubs;

namespace Cite.Api.Tests.Support;

/// <summary>
/// Hosts <c>Cite.Api</c> in process over <c>TestServer</c>, so that tests drive the real application: the
/// real <c>Startup</c>, the real MVC pipeline (<c>[ApiController]</c>'s automatic 400,
/// <c>JsonExceptionFilter</c>, the scope-requiring <c>AuthorizeFilter</c>), the real authorization stack and
/// the real claims transformer.
/// </summary>
/// <remarks>
/// <para>
/// One instance serves the whole run, declared in <c>AssemblyFixtures.cs</c>. Everything the application
/// registers as a singleton is therefore shared by every test, which is what
/// <see cref="TestConfiguration"/>'s claims-caching entry and the per-test database routing
/// (<c>AddTestDatabase</c>) exist to deal with.
/// </para>
/// <para>
/// <c>Program.CreateWebHostBuilder</c> matches neither convention <c>HostFactoryResolver</c> looks for, so
/// <c>WebApplicationFactory</c> invokes <c>Program.Main</c>, which runs <c>InitializeDatabase</c> with no
/// switch to skip it (step 1B). The host is therefore given a throwaway PostgreSQL database cloned from the
/// migrated template, so <c>Migrate()</c> is a no-op and the seeding runs against a database no test reads.
/// <c>Database:DevModeRecreate</c> is turned off in <see cref="TestConfiguration"/>, or the shipped
/// <c>true</c> would drop that database first.
/// </para>
/// <para>
/// Only three things are not the application's own: token validation (<see cref="TestAuthHandler"/>, the
/// default scheme, which also replaces the handler of <c>Startup</c>'s Bearer scheme that the hub names),
/// the context registration (<c>AddTestDatabase</c>),
/// and the collaborators that leave the process: the <see cref="MainHub"/> context (<c>Hub&lt;MainHub&gt;()</c>),
/// the Gallery and identity-provider calls (<c>OutboundHttp</c>, which answers the Gallery client and the
/// resource-owner token requests in front of it), and the xAPI background sender. The base factory removes
/// the hosted services (the xAPI sender among them), answers every outbound request from
/// <c>OutboundHttp</c>, builds the host once, and routes the host's log lines to the output of the test
/// whose request wrote them.
/// </para>
/// </remarks>
public sealed class CiteAppFactory(IMessageSink diagnostics) : CrucibleApiFactory<Program>(diagnostics)
{
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);

        // Production, so the developer exception page stays off and JsonExceptionFilter answers a 500 as it
        // does in a deployment: "A server error occurred." with the exception message as the detail.
        builder.UseEnvironment("Production");

        // 1B. No switch skips InitializeDatabase in Program.Main, so the host migrates and seeds a throwaway
        // database cloned from the template. Host settings reach Main as --key=value, ahead of the shipped
        // appsettings.json default of Sqlite.
        builder.UseSetting("Database:Provider", "PostgreSQL");
        builder.UseSetting("ConnectionStrings:PostgreSQL", DatabaseFixture.HostSession().ConnectionString);

        builder.ConfigureAppConfiguration(configuration =>
            configuration.AddInMemoryCollection(TestConfiguration.Values));

        builder.ConfigureTestServices(services =>
        {
            // MainHub names the Bearer scheme ([Authorize(AuthenticationSchemes = "Bearer")]), so Startup's
            // Bearer scheme gets the test handler as well as the test scheme of its own, which is the default.
            services.AddTestAuthentication(options => options.Schemes.Add(JwtBearerDefaults.AuthenticationScheme));

            // InitializeDatabase resolves the context from a scope of its own, outside any request, where
            // there is no X-Test-Session header to route by. Until the host has started, such a resolution
            // gets the host's own database, over that session's own services, so the seed's entity events
            // never reach the real handlers or the hub recorder; afterwards it throws, so a stray
            // resolution outside a request still fails loudly.
            services.AddTestDatabase<CiteContext>(() => HasStarted ? null : DatabaseFixture.HostSession());

            services.AddHubRecorder(Hub<MainHub>());
        });
    }
}
