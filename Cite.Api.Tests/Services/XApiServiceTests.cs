// Copyright 2026 Carnegie Mellon University. All Rights Reserved.
// Released under a MIT (SEI)-style license. See LICENSE.md in the project root for license information.

using Cite.Api.Data.Models;
using Cite.Api.Infrastructure.Options;
using Cite.Api.Services;
using Cite.Api.Tests.Support;
using Microsoft.Extensions.Logging.Abstractions;

namespace Cite.Api.Tests.Services;

/// <summary>
/// The team on <see cref="XApiService"/>'s "viewed" statements, which the hosted application never builds
/// because xAPI is off in appsettings.json. The queue is a substitute, and the statement is read off the call.
/// </summary>
public class XApiServiceTests(DatabaseFixture fixture) : DatabaseTestBase(fixture)
{
    private readonly IXApiQueueService _queue = Substitute.For<IXApiQueueService>();

    /// <summary>The viewer's team in the viewed evaluation is named, not their team in another one.</summary>
    [Theory]
    [InlineData("Dashboard")]
    [InlineData("Scoresheet")]
    public async Task Viewed_names_the_viewers_team_in_the_evaluation(string page)
    {
        var other = await TestScenario.SeedEvaluationAsync(Db, Ct, "Other");
        var graph = await TestScenario.SeedEvaluationAsync(Db, Ct);
        var user = TestData.User();
        await Seed(user, TestData.TeamMembership(other.Team.Id, user.Id), TestData.TeamMembership(graph.Team.Id, user.Id));

        var statement = await View(page, graph, user);

        Assert.Equal(graph.Team.Id, statement.TeamId);
        Assert.Contains(graph.Team.Id.ToString(), statement.StatementJson);
    }

    /// <summary>A viewer on none of the evaluation's teams is still logged, with no team.</summary>
    [Theory]
    [InlineData("Dashboard")]
    [InlineData("Scoresheet")]
    public async Task Viewed_by_a_user_without_a_team_names_no_team(string page)
    {
        var graph = await TestScenario.SeedEvaluationAsync(Db, Ct);
        var user = TestData.User();
        await Seed(user);

        Assert.Null((await View(page, graph, user)).TeamId);
    }

    private async Task<XApiQueuedStatementEntity> View(string page, EvaluationGraph graph, UserEntity user)
    {
        XApiQueuedStatementEntity queued = null;
        await _queue.EnqueueAsync(Arg.Do<XApiQueuedStatementEntity>(x => queued = x), Arg.Any<CancellationToken>());
        var options = new XApiOptions
        {
            Enabled = true,
            Username = "user",
            IssuerUrl = "https://issuer.test",
            ApiUrl = "https://api.test/",
            UiUrl = "https://ui.test",
            EmailDomain = "",
            Platform = "CITE",
        };
        var principal = new ClaimsPrincipalBuilder().WithUserId(user.Id).WithClaim("iss", "https://issuer.test").Build();

        await using var context = NewContext();
        var service = new XApiService(context, principal, AuthorizationHarness.FrameworkAuthorizationService, options,
            _queue, NullLogger<XApiService>.Instance);
        Assert.True(page == "Dashboard"
            ? await service.EvaluationDashboardViewedAsync(graph.Evaluation.Id, Ct)
            : await service.EvaluationScoresheetViewedAsync(graph.Evaluation.Id, Ct));

        return queued;
    }
}
